# DataLoader Batching — Design

Date: 2026-12-23

## Goal

Group lookups of different keys into one `WHERE Id IN (...)`, and compare two answers to "within
which timeframe?": a time window with a maximum size, and batching while a fetch is running.

## Decisions

- **One mechanism, two strategies.** `BatchLoader` sends a batch when it is full, when its oldest key
  has waited long enough, or, for `WhileBusyBatchLoader` only, when nothing is running. One method,
  `SendWhatIsDue`, decides, whatever event made it worth asking.
- **"While busy" has a maximum wait** (20 ms). Without it, one slow query delays every key that comes
  after it, for as long as it lasts.
- **A hard limit on running fetches** (8). A maximum wait alone would be dangerous: with a database
  that hangs, a new query would leave every 20 ms until the connection pool is empty.
- **Two counts of running fetches.** Fetches somebody waits for decide whether the loader is busy;
  all fetches that have not ended count towards the limit. So an abandoned fetch delays nobody, yet
  the limit is real even when a fetch ignores its token.
- **A bounded queue** (10,000 keys). Failing at once beats accepting work that will time out.
- **The time limit belongs to the caller**, and includes the queue. It needs no second mechanism for
  the fetch: once its callers have timed out nobody waits for it, and that cancels it.
- **No joining of a batch that has left**, even for a key it contains. Concept 04 joins running work
  and needs `ForgetInFlight()` after a write; here a load always reads data at least as recent as
  the call. The cost is one more fetch of a hot key, not one per caller.
- **Cancellation is counted twice**: callers per key, wanted keys per batch. A key with no caller left
  is dropped from the queue; a batch with no wanted key left is cancelled.
- **A fetch that cancels itself is reported as a failure.** ASP.NET Core would take an
  `OperationCanceledException` for a client that left, and hide the error.
- **The fetch runs on the thread pool without the caller's `ExecutionContext`.** A provider whose
  async methods block (SQLite) would otherwise block the first caller, and `Task.WhenAll` over loads
  would run them one by one. An ambient user must not flow into work done for several users.
- **Results are indexed again with the loader's comparer**, since a case-insensitive database may
  return "ABC" for "abc". Otherwise the value would silently look missing.
- **Missing keys give null**, hence `TValue : class`: `default(int)` could not be told from a value.
- **One reusable timer, never disposed.** It references the loader only while armed, at most for
  the maximum wait, so the loader needs no `IDisposable`.

### Non-goals (YAGNI)

- `LoadManyAsync`, priming, memoization. JavaScript's DataLoader caches per request; in a loader
  shared by the application, that would serve stale data.
- Adaptive waits, retries, circuit breaking, or splitting a failed batch to isolate a bad key:
  on a struggling database, each of them sends more queries.
- Batches keyed by tenant: use one loader per tenant.

## Testing

- A gated fetch holds batches in flight and `FakeTimeProvider` drives waits and time limits.
- A chaos test runs in real time: slow, failing and stubborn fetches, callers leaving at any moment.
  Every load must end, and the size and parallelism limits must hold.
- Shared guarantees are tested against both strategies.
- `HttpTests` calls a real API (Kestrel, local port): requests of different clients sharing a query,
  clients disconnecting, and the 404, 500, 503 and 504 answers.
- The demo measures latency, through HTTP in one scenario. Its numbers depend on the machine and on the simulated query, whose
  duration does not grow with the number of ids.
