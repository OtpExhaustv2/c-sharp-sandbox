# SQL Request Coalescing (Single-Flight) — Design

**Date:** 2026-06-20
**Status:** Approved (pending spec review)

> **Amended 2026-12-23** — see [Abandonment and forgetting](#amendment-2026-12-23-abandonment-and-forgetting).
> The shared work is no longer uncancellable, and the store is a locked `Dictionary`.

## Problem

When several callers issue the *same* read query concurrently, the system runs it
once per caller — N identical round-trips to SQL Server for one answer. This is the
classic cache-stampede / thundering-herd shape. We want **single-flight**: while an
identical request is in flight, additional callers attach to the same execution and
share its result instead of launching their own.

This is deliberately **not** time-based result caching. Once the shared execution
settles, its entry is evicted immediately — a request arriving *after* completion
re-executes. We coalesce concurrent duplicates only; we never serve a stale result
from a completed-and-gone request.

## Goals

- A reusable, SQL-agnostic single-flight primitive in `Sandbox.Core`.
- A thin SQL adapter that coalesces duplicate buffered query executions, keyed on the
  translated SQL + parameters.
- Correct, deterministic behavior under concurrency, with tests that prove it without
  touching a real database.

## Non-Goals (YAGNI)

- No TTL / time-based caching of completed results (that is the separate *result-cache*
  track, explicitly declined).
- No size-bounded eviction (LRU etc.).
- No write/mutation invalidation — there is nothing cached past settle to invalidate.
- No negative caching — a failed execution is not retained; the next caller retries.
- No API-layer wiring — the sandbox-api repositories are out of scope for this change.
- No coalescing of streaming results — a stream is single-consumer (see below).

## Design

### 1. `SingleFlight<TKey, TResult>` — generic primitive

Location: `Sandbox.Core/Concurrency/SingleFlight.cs`

Public surface:

```csharp
public sealed class SingleFlight<TKey, TResult> where TKey : notnull
{
    public SingleFlight(IEqualityComparer<TKey>? comparer = null);

    public Task<TResult> RunAsync(
        TKey key,
        Func<CancellationToken, Task<TResult>> factory,
        CancellationToken callerToken = default);

    // Observability for tests/demos.
    public long Executed  { get; }   // # of times factory actually ran
    public long Coalesced { get; }   // # of callers that attached to an in-flight run
}
```

Internals:

- Dedup store: `ConcurrentDictionary<TKey, Lazy<Task<TResult>>>` (uses `comparer`).
- `RunAsync`:
  1. `GetOrAdd(key, _ => new Lazy<Task<TResult>>(() => Start(key, factory)))`.
     `GetOrAdd`'s factory delegate can race and run more than once, but only the
     winning `Lazy` is ever materialized via `.Value`, so `Start` (and thus `factory`)
     runs **exactly once** per key generation.
  2. Determine leader vs follower by whether this call materialized the entry — track
     `Executed`/`Coalesced` accordingly (leader increments `Executed`, followers
     increment `Coalesced`).
  3. Return `entry.Value.WaitAsync(callerToken)` so each caller's cancellation cancels
     only *its own* await; the shared task is unaffected.
- `Start`:
  - Invokes `factory(CancellationToken.None)` — the shared work is **uncancellable**
    by any single caller (per-caller cancellation semantics).
  - Guards against a synchronously-throwing factory by capturing the exception into a
    faulted task rather than letting it escape into `GetOrAdd`.
  - On settle (success *or* fault), evicts the entry with
    `TryRemove(new KeyValuePair<TKey, Lazy<Task<TResult>>>(key, entry))` — the
    pair-overload guarantees a *newer* entry for the same key is never removed.

Behavior summary:

| Situation                                   | Outcome                                              |
|---------------------------------------------|------------------------------------------------------|
| N concurrent calls, same key                | `factory` runs once; all N share the one result      |
| Call after the shared run settled           | entry gone → `factory` runs again                    |
| Distinct keys                               | independent runs                                     |
| One caller cancels mid-flight               | that await throws `OperationCanceledException`; shared run continues; others unaffected |
| `factory` faults                            | all current waiters observe the same exception; entry evicted; next caller retries |

### 2. SQL key derivation

Location: a `static string KeyFor(CompiledSql query)` helper (in the SQL adapter file).

`CompiledSql` exposes `Sql` and `Parameters` (`IReadOnlyDictionary<string, object?>`).
Dictionary enumeration order is not guaranteed, so the key sorts parameters by name.

The key must be **injective**: a `KeyFor` collision would coalesce two *different*
queries and silently hand the wrong result set to a caller. Naive `name=value`
concatenation with a separator is not collision-safe, because parameter *values* are
user-controllable strings that could embed the separator or the null sentinel. So each
text segment is length-prefixed (netstring style) and null is tagged distinctly from any
string value:

```
segment(text) = $"{text.Length}:{text};"          // self-delimiting, injective
KeyFor        = segment(Sql)
                + for each param ordered by name:
                    segment(name)
                    + (value is null ? "N;" : "V" + segment(format(value)))
```

`format(value)` uses invariant formatting: `byte[]` → `Convert.ToHexString`, otherwise
`IFormattable.ToString(null, InvariantCulture)` (covers int/long/decimal/DateTime/Guid),
falling back to `value.ToString()`. Two `CompiledSql` with identical SQL and identical
parameter name/value pairs (any enumeration order) produce the same key, and no value
content can forge another query's key. (Regression-tested by
`NullValue_AndSentinelString_DoNotCoalesce` and `SeparatorInValue_DoesNotForgeAnotherKey`.)

### 3. `ISqlExecutor` seam + `CoalescingExecutor` decorator

`SqlServerExecutor` is `sealed`. Extract an interface so the decorator can wrap it and
tests can substitute a fake:

```csharp
public interface ISqlExecutor
{
    Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
        CompiledSql query, CancellationToken cancellationToken = default);

    IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
        CompiledSql query, CancellationToken cancellationToken = default);

    Task<object?> ExecuteScalarAsync(
        CompiledSql query, CancellationToken cancellationToken = default);
}
```

`SqlServerExecutor` implements `ISqlExecutor` (signatures already match).

`CoalescingExecutor : ISqlExecutor` wraps an inner `ISqlExecutor` plus:
- `SingleFlight<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>>` for rows.
- `SingleFlight<string, object?>` for scalars.

Method behavior:
- `ExecuteAsync` → `_rows.RunAsync(KeyFor(query), ct => _inner.ExecuteAsync(query, ct), ct)`.
  The buffered list and its rows are read-only, so sharing one instance across waiters
  is safe **provided callers treat the result as immutable** (documented invariant).
- `ExecuteScalarAsync` → coalesced the same way (`object?` is shareable).
- `ExecuteStreamAsync` → **pass-through, no coalescing.** A `DbDataReader`-backed
  `IAsyncEnumerable` is single-consumer; it cannot be replayed to multiple awaiters.
  Out of scope by design.

## Error Handling

- A faulted shared execution propagates the *same* exception to every current waiter,
  then evicts the entry. There is no negative caching: the next call after the fault
  re-runs `factory`.
- A synchronously-throwing `factory` is captured into a faulted task inside `Start` so
  the exception surfaces through the awaited task, not through `GetOrAdd`.
- Cancellation of a caller is surfaced as `OperationCanceledException` from that
  caller's `RunAsync` await only.

## Testing

All tests are deterministic and use a fake `ISqlExecutor` — no SQL Server, no
`Thread.Sleep`. The fake gates execution on a `TaskCompletionSource` and counts how
many times it actually ran.

`SingleFlight<TKey,TResult>` tests:
1. **Coalesce concurrent** — start N `RunAsync` for one key while the gate is closed;
   release; assert execution count == 1 and all N results are the same instance/value.
2. **Evict on settle** — after (1) completes, a fresh `RunAsync` for the same key runs
   the factory again (count == 2).
3. **Independent keys** — two different keys run independently (count == 2).
4. **Per-caller cancellation** — among concurrent callers, cancel one before the gate
   opens; that call throws `OperationCanceledException`; the rest still complete; the
   factory ran exactly once.
5. **Fault propagation + retry** — factory faults; all current waiters observe the same
   exception; a subsequent call re-runs (no negative caching).
6. **Counters** — `Executed`/`Coalesced` reflect the leader/follower split.

`CoalescingExecutor` tests:
7. **Same query coalesces** — two concurrent `ExecuteAsync` with equal `CompiledSql`
   (parameters supplied in different dictionary order) run the inner executor once.
8. **Different params don't coalesce** — distinct parameter values → two inner runs.
9. **Stream pass-through** — `ExecuteStreamAsync` is not coalesced (each call hits the
   inner executor).

## Files

- `Sandbox.Core/Concurrency/SingleFlight.cs` — primitive.
- `Sandbox.Core/Sql/ISqlExecutor.cs` — new interface.
- `Sandbox.Core/Sql/SqlServerExecutor.cs` — implement `ISqlExecutor` (signature-only change).
- `Sandbox.Core/Sql/CoalescingExecutor.cs` — decorator + `KeyFor` helper.
- `Sandbox.Tests/Concurrency/SingleFlightTests.cs` — primitive tests.
- `Sandbox.Tests/Sql/CoalescingExecutorTests.cs` — adapter tests.
- `Sandbox/examples/` — a small runnable example demonstrating coalescing
  (optional, in keeping with the project's example-per-pattern habit).

## Amendment (2026-12-23): abandonment and forgetting

The first version handed `CancellationToken.None` to the factory. In an app where callers cancel when
the user leaves the page, that keeps queries running for nobody.

- **Each flight counts its waiters.** A cancelled caller leaves; when the count reaches zero, the token
  given to the factory is cancelled.
- **Joining and leaving share one lock.** The last waiter removes the entry and drops the count in the
  same critical section, before cancelling, so a new caller either joins a live flight (and keeps it
  alive) or starts a fresh one. `ConcurrentDictionary` cannot make "decrement, then remove if zero"
  atomic with "find, then increment". The factory never runs under the lock.
- **A settled flight is never joined**, even if its last waiter has not resumed yet.
- **`ForgetInFlight()`** detaches everything in flight from future callers. A reader that arrives after
  a write must not be served by a read that began before it.
- **`maxDuration`** (optional, none by default) bounds one shared execution, counted from its start.
  Per-caller timeouts are not enough: under steady traffic a hung run always has a waiter, so it is
  never abandoned and every new caller joins it. Past the limit the token is cancelled and callers get
  a `TimeoutException`, even if the work ignores its token.
