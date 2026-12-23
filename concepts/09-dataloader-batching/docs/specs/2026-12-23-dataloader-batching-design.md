# DataLoader Batching — Design

Date: 2026-12-23

## Goal

Group lookups of different keys into one `WHERE Id IN (...)`, and compare two answers to "within
which timeframe?": a time window with a maximum size, and batching while a fetch is running.

## Decisions

- **One base class, two strategies.** `BatchLoader` owns the queue, deduplication, cancellation and
  result hand-out. A strategy only reacts to three events (key queued, queue abandoned, batch
  finished) by sending a batch or not. Constructors are `private protected`: the hooks run under the
  lock, which is not a contract to offer outside the library.
- **No joining of a batch that has left**, even for a key it contains. Concept 04 joins running work
  and needs `ForgetInFlight()` after a write; here a load always reads data at least as recent as
  the call. The cost is one more fetch of a hot key, not one per caller.
- **No cache.** JavaScript's DataLoader memoizes per request; that is a separate concern, and a
  dangerous one for a loader shared by the application.
- **Cancellation is counted twice**: callers per key, wanted keys per batch. A key with no caller left
  is dropped from the queue; a batch with no wanted key left is cancelled.
- **An abandoned or late batch frees its slot at once**, even if the fetch ignores its token. The
  number of running fetches can then briefly exceed the limit; the alternative is a queue blocked by
  work nobody wants.
- **A maximum duration by default** (30 s). In 04 a hung call hurts those who join it; here it would
  hurt everyone queued behind it.
- **The fetch runs on the thread pool without the caller's `ExecutionContext`.** A provider whose
  async methods block (SQLite) would otherwise block the first caller, and `Task.WhenAll` over loads
  would run them one by one. An ambient user must not flow into work done for several users.
- **Missing keys give null**, hence `TValue : class`: `default(int)` could not be told from a value.
- **The window is counted from the first key** and is not extended by later ones, so the wait is bounded.

### Non-goals (YAGNI)

- `LoadManyAsync`, priming, memoization.
- Adaptive windows, or a hybrid of both strategies.
- Batches keyed by tenant: use one loader per tenant.

## Testing

- A gated fetch holds batches in flight and `FakeTimeProvider` drives windows and time limits, so
  only the join/leave stress test relies on real time.
- Shared guarantees are tested against both strategies.
- The demo measures latency. Its numbers depend on the machine and on the simulated query, whose
  duration does not grow with the number of ids.
