# HTTP Coalescing — Design

Date: 2026-12-23

## Goal

Apply concept 04's single flight to HTTP calls: simulate many concurrent requests, including
searches sent as a POST whose body is analysed into a SQL `WHERE` clause, and callers that cancel
because the user left the page.

## Decisions

- **A separate concept**, not an extension of 04: 04 stays a small primitive, while this one needs
  HTTP, JSON and filter translation. `SingleFlight` itself changed (see the amendment in its spec):
  shared work is cancelled when its last waiter leaves, and `ForgetInFlight()` was added.
- **Two layers.** `CoalescingHandler` merges calls made through one `HttpClient`;
  `CoalescingExecutor` (concept 04, reused) merges SQL across all clients.
- **Safe, not idempotent, is the criterion.** GET, HEAD and QUERY are merged by default. Other
  methods need `WithCoalescing()`, a promise made by the caller. An opted-in request is not
  treated as a write.
- **The key fails towards "different".** All headers are part of it except a short list of tracing
  headers. JSON bodies are canonicalised (whitespace, property order, escapes); array order and
  number spelling are kept because HTTP does not know what they mean. Any other body is compared
  byte for byte. Segments are length-prefixed, as in `CoalescingExecutor`.
- **Nothing is borrowed from the first caller.** The shared call sends a clone of the request, under
  the flight's own token, and stores a buffered response from which each caller gets its own message.
- **Shared calls have a maximum duration**, 100 s by default like `HttpClient.Timeout`, which only
  detaches one caller and so cannot stop a hung call that others keep joining. Exceeding it surfaces
  as `HttpClient` timeouts do: `TaskCanceledException` with an inner `TimeoutException`.
- **Writes forget in-flight reads when they complete**, successfully or not. A read that began before
  completion may have seen old data. Forgetting everything is coarse, but never wrong.
- **Filters are a closed language**: `and`, `or`, `not`, `{ field, op, value }`. Unknown fields,
  operators, properties and mismatched types are errors, never ignored.
- **Normalisation before translation** makes equivalent filters produce identical SQL: flatten, sort
  and deduplicate groups, sort `in` lists, drop decimal trailing zeros, remove double negation.
- **The translator writes SQL directly** rather than building an expression tree for concept 03's
  `PredicateTranslator`. That one escapes `LIKE` with T-SQL brackets, which SQLite would match
  literally, and has no `IN`. `ESCAPE '\'` works on both engines. `CompiledSql` is reused.

### Non-goals (YAGNI)

- Caching completed responses, or coalescing across processes.
- Sorting, paging and projection in the filter body.
- Proving deeper logical equivalences (`a OR b` against `IN (a, b)`, De Morgan).

## Testing

- Handler: a gated fake `HttpMessageHandler` holds calls in flight, so nothing depends on timing.
- Filters: shape of the SQL, equivalence and non-equivalence, rejections, and rows returned by a
  real SQLite database.
- `SingleFlight`: last caller leaving, a caller arriving right after, a join/leave stress test.
- End to end (Kestrel, closed connections, SQL cancellation): the demo.
