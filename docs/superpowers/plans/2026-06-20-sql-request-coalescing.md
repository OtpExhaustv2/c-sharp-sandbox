# SQL Request Coalescing (Single-Flight) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make concurrent identical read queries execute once and share the result, then evict on settle — pure in-flight coalescing, no time-based caching.

**Architecture:** A SQL-agnostic `SingleFlight<TKey,TResult>` primitive in `Sandbox.Core` dedups in-flight work via a `ConcurrentDictionary<TKey, Lazy<Task<TResult>>>`, evicting each entry when its shared task settles. A `CoalescingExecutor` decorator over an extracted `ISqlExecutor` seam applies it to buffered query executions, keyed on `CompiledSql` (SQL + sorted parameters). Per-caller cancellation: the shared work runs uncancellable; each caller awaits via `Task.WaitAsync(callerToken)`.

**Tech Stack:** C# / net10.0, MSTest 4.0.2, `System.Collections.Concurrent`, `Task.WaitAsync`.

Spec: `docs/superpowers/specs/2026-06-20-sql-request-coalescing-design.md`

---

## File Structure

- Create `Sandbox.Core/Concurrency/SingleFlight.cs` — the generic single-flight primitive.
- Create `Sandbox.Core/Sql/ISqlExecutor.cs` — interface seam over the executor.
- Modify `Sandbox.Core/Sql/SqlServerExecutor.cs` — declare `: ISqlExecutor` (signatures already match).
- Create `Sandbox.Core/Sql/CoalescingExecutor.cs` — decorator + `KeyFor` helper.
- Create `Sandbox.Tests/Concurrency/SingleFlightTests.cs` — primitive tests.
- Create `Sandbox.Tests/Sql/CoalescingExecutorTests.cs` — adapter tests.
- Create `Sandbox/examples/CoalescingExamples.cs` — optional runnable demo (Task 5).

---

## Task 1: `ISqlExecutor` seam

**Files:**
- Create: `Sandbox.Core/Sql/ISqlExecutor.cs`
- Modify: `Sandbox.Core/Sql/SqlServerExecutor.cs:10`
- Test: `Sandbox.Tests/Sql/CoalescingExecutorTests.cs` (first test only; file grows in Task 4)

- [ ] **Step 1: Write the failing test**

Create `Sandbox.Tests/Sql/CoalescingExecutorTests.cs`:

```csharp
using Sandbox.Core.Sql;

namespace Sandbox.Tests.Sql
{
    [TestClass]
    public class CoalescingExecutorTests
    {
        [TestMethod]
        public void SqlServerExecutor_IsAnISqlExecutor()
        {
            // Constructing does not open a connection, so this is safe with no DB.
            ISqlExecutor executor = new SqlServerExecutor("Server=.;Database=x;Trusted_Connection=True;");

            Assert.IsNotNull(executor);
        }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~SqlServerExecutor_IsAnISqlExecutor"`
Expected: BUILD FAIL — `ISqlExecutor` does not exist / cannot convert `SqlServerExecutor` to `ISqlExecutor`.

- [ ] **Step 3: Create the interface**

Create `Sandbox.Core/Sql/ISqlExecutor.cs`:

```csharp
namespace Sandbox.Core.Sql
{
    /// <summary>
    /// Executes a <see cref="CompiledSql"/> query. Seam that lets the executor be
    /// decorated (e.g. by <see cref="CoalescingExecutor"/>) and faked in tests.
    /// </summary>
    public interface ISqlExecutor
    {
        /// <summary>Executes the query and buffers all rows into a list.</summary>
        Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
            CompiledSql query, CancellationToken cancellationToken = default);

        /// <summary>Executes the query and streams rows one at a time.</summary>
        IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
            CompiledSql query, CancellationToken cancellationToken = default);

        /// <summary>Executes the query and returns the first column of the first row.</summary>
        Task<object?> ExecuteScalarAsync(
            CompiledSql query, CancellationToken cancellationToken = default);
    }
}
```

- [ ] **Step 4: Make `SqlServerExecutor` implement it**

Modify `Sandbox.Core/Sql/SqlServerExecutor.cs` line 10. Change:

```csharp
    public sealed class SqlServerExecutor
```

to:

```csharp
    public sealed class SqlServerExecutor : ISqlExecutor
```

No other change — the three method signatures already match the interface exactly.

- [ ] **Step 5: Run test to verify it passes**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~SqlServerExecutor_IsAnISqlExecutor"`
Expected: PASS (1 test).

- [ ] **Step 6: Commit**

```bash
git add Sandbox.Core/Sql/ISqlExecutor.cs Sandbox.Core/Sql/SqlServerExecutor.cs Sandbox.Tests/Sql/CoalescingExecutorTests.cs
git commit -m "feat(sql): extract ISqlExecutor seam for decoration"
```

---

## Task 2: `SingleFlight` — coalesce + evict-on-settle

**Files:**
- Create: `Sandbox.Core/Concurrency/SingleFlight.cs`
- Test: `Sandbox.Tests/Concurrency/SingleFlightTests.cs`

- [ ] **Step 1: Write the failing tests**

Create `Sandbox.Tests/Concurrency/SingleFlightTests.cs`:

```csharp
using Sandbox.Core.Concurrency;

namespace Sandbox.Tests.Concurrency
{
    [TestClass]
    public class SingleFlightTests
    {
        [TestMethod]
        public async Task ConcurrentCallsWithSameKey_RunFactoryOnce()
        {
            var sf = new SingleFlight<string, int>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runs = 0;

            Task<int> Factory(CancellationToken _) => RunGated();
            async Task<int> RunGated()
            {
                Interlocked.Increment(ref runs);
                await gate.Task;
                return 42;
            }

            // Issue five concurrent calls; the factory parks on the gate after running once.
            var calls = Enumerable.Range(0, 5)
                .Select(_ => sf.RunAsync("k", Factory))
                .ToArray();

            gate.TrySetResult();
            var results = await Task.WhenAll(calls);

            Assert.AreEqual(1, runs);
            Assert.IsTrue(results.All(r => r == 42));
        }

        [TestMethod]
        public async Task CallAfterSettle_RunsFactoryAgain()
        {
            var sf = new SingleFlight<string, int>();
            var runs = 0;
            Task<int> Factory(CancellationToken _)
            {
                Interlocked.Increment(ref runs);
                return Task.FromResult(1);
            }

            await sf.RunAsync("k", Factory);
            await sf.RunAsync("k", Factory); // entry evicted on settle → factory runs again

            Assert.AreEqual(2, runs);
        }

        [TestMethod]
        public async Task DifferentKeys_RunIndependently()
        {
            var sf = new SingleFlight<string, int>();
            var runs = 0;
            Task<int> Factory(CancellationToken _)
            {
                Interlocked.Increment(ref runs);
                return Task.FromResult(1);
            }

            await Task.WhenAll(sf.RunAsync("a", Factory), sf.RunAsync("b", Factory));

            Assert.AreEqual(2, runs);
        }
    }
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~SingleFlightTests"`
Expected: BUILD FAIL — `SingleFlight<,>` does not exist.

- [ ] **Step 3: Write the implementation**

Create `Sandbox.Core/Concurrency/SingleFlight.cs`:

```csharp
using System.Collections.Concurrent;

namespace Sandbox.Core.Concurrency
{
    /// <summary>
    /// Single-flight / request coalescing. While a call keyed on <typeparamref name="TKey"/>
    /// is in flight, additional callers with the same key attach to the same execution and
    /// share its result instead of launching their own. The entry is evicted as soon as the
    /// shared task settles (success or fault), so this coalesces concurrent duplicates only —
    /// it is not a time-based cache.
    /// </summary>
    public sealed class SingleFlight<TKey, TResult> where TKey : notnull
    {
        private readonly ConcurrentDictionary<TKey, Lazy<Task<TResult>>> _inFlight;
        private long _executed;
        private long _coalesced;

        public SingleFlight(IEqualityComparer<TKey>? comparer = null)
            => _inFlight = new ConcurrentDictionary<TKey, Lazy<Task<TResult>>>(
                comparer ?? EqualityComparer<TKey>.Default);

        /// <summary>Number of times the factory actually ran.</summary>
        public long Executed => Interlocked.Read(ref _executed);

        /// <summary>Number of callers that attached to an already in-flight execution.</summary>
        public long Coalesced => Interlocked.Read(ref _coalesced);

        /// <summary>
        /// Runs <paramref name="factory"/> for <paramref name="key"/>, or attaches to an
        /// in-flight run with the same key. The shared work runs uncancellable; cancelling
        /// <paramref name="callerToken"/> cancels only this caller's await.
        /// </summary>
        public Task<TResult> RunAsync(
            TKey key,
            Func<CancellationToken, Task<TResult>> factory,
            CancellationToken callerToken = default)
        {
            var iAmLeader = false;

            // GetOrAdd's delegate can race and run more than once, but only the stored
            // Lazy is ever materialized via .Value, so the factory runs at most once.
            var entry = _inFlight.GetOrAdd(key, _ => new Lazy<Task<TResult>>(() =>
            {
                iAmLeader = true;
                try
                {
                    // Shared work is uncancellable by any single caller.
                    return factory(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    // A synchronously-throwing factory becomes a faulted task rather than
                    // escaping into GetOrAdd and leaking a dangling entry.
                    return Task.FromException<TResult>(ex);
                }
            }));

            var shared = entry.Value;

            if (iAmLeader)
            {
                Interlocked.Increment(ref _executed);
                // Evict when the shared task settles. The pair-overload removal guards
                // against evicting a newer entry for the same key.
                shared.ContinueWith(
                    _ => _inFlight.TryRemove(
                        new KeyValuePair<TKey, Lazy<Task<TResult>>>(key, entry)),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
            else
            {
                Interlocked.Increment(ref _coalesced);
            }

            return shared.WaitAsync(callerToken);
        }
    }
}
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~SingleFlightTests"`
Expected: PASS (3 tests).

- [ ] **Step 5: Commit**

```bash
git add Sandbox.Core/Concurrency/SingleFlight.cs Sandbox.Tests/Concurrency/SingleFlightTests.cs
git commit -m "feat(concurrency): add SingleFlight coalescing primitive"
```

---

## Task 3: `SingleFlight` — cancellation, fault, counters

**Files:**
- Modify: `Sandbox.Tests/Concurrency/SingleFlightTests.cs`

These behaviors are already implemented in Task 2. This task adds the tests that pin them.

- [ ] **Step 1: Add the tests**

Add these methods inside the `SingleFlightTests` class in `Sandbox.Tests/Concurrency/SingleFlightTests.cs`:

```csharp
        [TestMethod]
        public async Task CallerCancellation_DoesNotCancelSharedWork()
        {
            var sf = new SingleFlight<string, int>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runs = 0;

            async Task<int> Factory(CancellationToken _)
            {
                Interlocked.Increment(ref runs);
                await gate.Task;
                return 7;
            }

            using var cts = new CancellationTokenSource();
            var cancelled = sf.RunAsync("k", Factory, cts.Token);
            var survivor = sf.RunAsync("k", Factory); // attaches to the same in-flight run

            cts.Cancel();

            OperationCanceledException? caught = null;
            try { await cancelled; }
            catch (OperationCanceledException ex) { caught = ex; }
            Assert.IsNotNull(caught);

            gate.TrySetResult();
            Assert.AreEqual(7, await survivor); // shared work completed despite the cancel
            Assert.AreEqual(1, runs);
        }

        [TestMethod]
        public async Task FaultedFactory_PropagatesAndDoesNotNegativeCache()
        {
            var sf = new SingleFlight<string, int>();
            var runs = 0;

            Task<int> Boom(CancellationToken _)
            {
                Interlocked.Increment(ref runs);
                return Task.FromException<int>(new InvalidOperationException("boom"));
            }

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => sf.RunAsync("k", Boom));
            // Failure is not retained; the next caller re-runs the factory.
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => sf.RunAsync("k", Boom));

            Assert.AreEqual(2, runs);
        }

        [TestMethod]
        public async Task Counters_SplitLeaderAndFollowers()
        {
            var sf = new SingleFlight<string, int>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<int> Factory(CancellationToken _)
            {
                await gate.Task;
                return 1;
            }

            var calls = Enumerable.Range(0, 5).Select(_ => sf.RunAsync("k", Factory)).ToArray();
            gate.TrySetResult();
            await Task.WhenAll(calls);

            Assert.AreEqual(1, sf.Executed);
            Assert.AreEqual(4, sf.Coalesced);
        }
```

- [ ] **Step 2: Run tests to verify they pass**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~SingleFlightTests"`
Expected: PASS (6 tests total).

- [ ] **Step 3: Commit**

```bash
git add Sandbox.Tests/Concurrency/SingleFlightTests.cs
git commit -m "test(concurrency): cover SingleFlight cancellation, fault, counters"
```

---

## Task 4: `CoalescingExecutor` + `KeyFor`

**Files:**
- Create: `Sandbox.Core/Sql/CoalescingExecutor.cs`
- Modify: `Sandbox.Tests/Sql/CoalescingExecutorTests.cs`

- [ ] **Step 1: Add the failing tests**

Replace the contents of `Sandbox.Tests/Sql/CoalescingExecutorTests.cs` with:

```csharp
using System.Runtime.CompilerServices;
using Sandbox.Core.Sql;

namespace Sandbox.Tests.Sql
{
    [TestClass]
    public class CoalescingExecutorTests
    {
        [TestMethod]
        public void SqlServerExecutor_IsAnISqlExecutor()
        {
            ISqlExecutor executor = new SqlServerExecutor("Server=.;Database=x;Trusted_Connection=True;");

            Assert.IsNotNull(executor);
        }

        [TestMethod]
        public async Task SameQuery_DifferentParamOrder_CoalescesToOneInnerCall()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            // Identical SQL + identical name/value pairs, supplied in different order.
            var q1 = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0 AND [B]=@p1",
                new Dictionary<string, object?> { ["@p0"] = 1, ["@p1"] = 2 });
            var q2 = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0 AND [B]=@p1",
                new Dictionary<string, object?> { ["@p1"] = 2, ["@p0"] = 1 });

            var c1 = coalescing.ExecuteAsync(q1);
            var c2 = coalescing.ExecuteAsync(q2);
            gate.TrySetResult();
            await Task.WhenAll(c1, c2);

            Assert.AreEqual(1, fake.ExecuteCalls);
        }

        [TestMethod]
        public async Task DifferentParams_DoNotCoalesce()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            var q1 = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0",
                new Dictionary<string, object?> { ["@p0"] = 1 });
            var q2 = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0",
                new Dictionary<string, object?> { ["@p0"] = 2 });

            var c1 = coalescing.ExecuteAsync(q1);
            var c2 = coalescing.ExecuteAsync(q2);
            gate.TrySetResult();
            await Task.WhenAll(c1, c2);

            Assert.AreEqual(2, fake.ExecuteCalls);
        }

        [TestMethod]
        public async Task Streaming_IsNotCoalesced()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gate.TrySetResult(); // streaming fake does not gate
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            var q = new CompiledSql("SELECT * FROM [P]", new Dictionary<string, object?>());

            await foreach (var _ in coalescing.ExecuteStreamAsync(q)) { }
            await foreach (var _ in coalescing.ExecuteStreamAsync(q)) { }

            Assert.AreEqual(2, fake.StreamCalls);
        }

        private sealed class FakeExecutor : ISqlExecutor
        {
            private readonly TaskCompletionSource _gate;
            public int ExecuteCalls;
            public int StreamCalls;

            public FakeExecutor(TaskCompletionSource gate) => _gate = gate;

            public async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
                CompiledSql query, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref ExecuteCalls);
                await _gate.Task;
                return Array.Empty<IReadOnlyDictionary<string, object?>>();
            }

            public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
                CompiledSql query, [EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref StreamCalls);
                await Task.Yield();
                yield break;
            }

            public Task<object?> ExecuteScalarAsync(
                CompiledSql query, CancellationToken cancellationToken = default)
                => throw new NotImplementedException();
        }
    }
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~CoalescingExecutorTests"`
Expected: BUILD FAIL — `CoalescingExecutor` does not exist.

- [ ] **Step 3: Write the implementation**

Create `Sandbox.Core/Sql/CoalescingExecutor.cs`:

```csharp
using System.Globalization;
using System.Text;
using Sandbox.Core.Concurrency;

namespace Sandbox.Core.Sql
{
    /// <summary>
    /// Decorates an <see cref="ISqlExecutor"/> so concurrent identical buffered queries
    /// (same SQL + same parameters) execute once and share the result. Streaming is
    /// single-consumer and is passed through without coalescing.
    /// </summary>
    public sealed class CoalescingExecutor : ISqlExecutor
    {
        private readonly ISqlExecutor _inner;
        private readonly SingleFlight<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> _rows
            = new(StringComparer.Ordinal);
        private readonly SingleFlight<string, object?> _scalars
            = new(StringComparer.Ordinal);

        public CoalescingExecutor(ISqlExecutor inner) => _inner = inner;

        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
            => _rows.RunAsync(KeyFor(query), ct => _inner.ExecuteAsync(query, ct), cancellationToken);

        public Task<object?> ExecuteScalarAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
            => _scalars.RunAsync(KeyFor(query), ct => _inner.ExecuteScalarAsync(query, ct), cancellationToken);

        // A DbDataReader-backed stream is single-consumer; it cannot be shared. Pass through.
        public IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
            => _inner.ExecuteStreamAsync(query, cancellationToken);

        /// <summary>
        /// Stable cache key from a query: the SQL plus its parameters ordered by name.
        /// Parameter enumeration order is not guaranteed, so ordering is required for two
        /// otherwise-identical queries to share a key.
        /// </summary>
        internal static string KeyFor(CompiledSql query)
        {
            var sb = new StringBuilder(query.Sql);
            foreach (var p in query.Parameters.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                sb.Append('␟').Append(p.Key).Append('=');
                sb.Append(p.Value is null
                    ? "␀"
                    : Convert.ToString(p.Value, CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
```

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj --filter "FullyQualifiedName~CoalescingExecutorTests"`
Expected: PASS (4 tests).

- [ ] **Step 5: Run the full suite**

Run: `dotnet test Sandbox.Tests/Sandbox.Tests.csproj`
Expected: PASS — all tests, including the pre-existing ones, green.

- [ ] **Step 6: Commit**

```bash
git add Sandbox.Core/Sql/CoalescingExecutor.cs Sandbox.Tests/Sql/CoalescingExecutorTests.cs
git commit -m "feat(sql): add CoalescingExecutor decorator over ISqlExecutor"
```

---

## Task 5 (optional): runnable example

**Files:**
- Create: `Sandbox/examples/CoalescingExamples.cs`

A small demo in keeping with the project's example-per-pattern habit. Not wired into `Program.cs` (the entry point keeps running `SqlServerExamples.Main`); run it by temporarily pointing `Program.cs` at `CoalescingExamples.Main()`.

- [ ] **Step 1: Create the example**

Create `Sandbox/examples/CoalescingExamples.cs`:

```csharp
using Sandbox.Core.Concurrency;

namespace Sandbox.examples
{
    /// <summary>
    /// Demonstrates that ten concurrent calls with the same key run the underlying
    /// work once, while a later call (after the first settled) runs it again.
    /// </summary>
    public static class CoalescingExamples
    {
        public static async Task Main()
        {
            var sf = new SingleFlight<string, int>();
            var runs = 0;

            async Task<int> SlowWork(CancellationToken ct)
            {
                Interlocked.Increment(ref runs);
                await Task.Delay(200, ct);
                return 99;
            }

            var concurrent = Enumerable.Range(0, 10)
                .Select(_ => sf.RunAsync("same-key", SlowWork))
                .ToArray();
            await Task.WhenAll(concurrent);

            Console.WriteLine($"10 concurrent calls -> work ran {runs} time(s); " +
                              $"executed={sf.Executed}, coalesced={sf.Coalesced}");

            await sf.RunAsync("same-key", SlowWork); // after settle -> runs again
            Console.WriteLine($"1 later call -> work ran {runs} time(s) total");
        }
    }
}
```

- [ ] **Step 2: Build to verify it compiles**

Run: `dotnet build Sandbox/Sandbox.csproj`
Expected: BUILD SUCCEEDED.

- [ ] **Step 3: Commit**

```bash
git add Sandbox/examples/CoalescingExamples.cs
git commit -m "docs(example): demonstrate SingleFlight coalescing"
```

---

## Done-when

- `SingleFlight<TKey,TResult>` coalesces concurrent same-key work, evicts on settle, propagates faults without negative caching, and supports per-caller cancellation over uncancellable shared work.
- `CoalescingExecutor` coalesces buffered `ExecuteAsync`/`ExecuteScalarAsync` by `CompiledSql`, passes streaming through.
- `dotnet test Sandbox.Tests/Sandbox.Tests.csproj` is fully green (10 new tests + pre-existing).
