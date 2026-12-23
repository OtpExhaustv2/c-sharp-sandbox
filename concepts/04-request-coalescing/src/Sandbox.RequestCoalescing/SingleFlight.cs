namespace Sandbox.RequestCoalescing
{
    /// <summary>
    /// Single-flight / request coalescing. While a call keyed on <typeparamref name="TKey"/>
    /// is in flight, additional callers with the same key attach to the same execution and
    /// share its result instead of launching their own. A settled execution is never joined,
    /// so this coalesces concurrent duplicates only — it is not a time-based cache.
    /// </summary>
    public sealed class SingleFlight<TKey, TResult> where TKey : notnull
    {
        // Guards _inFlight and every Flight.Waiters. Joining and leaving must be atomic with
        // respect to each other: otherwise a caller could join a flight that the last waiter
        // is about to cancel. No user code runs while it is held.
        private readonly Lock _lock = new();
        private readonly Dictionary<TKey, Flight> _inFlight;
        private readonly TimeSpan _maxDuration;
        private long _executed;
        private long _coalesced;

        /// <param name="comparer">Compares keys; the default comparer when null.</param>
        /// <param name="maxDuration">
        /// How long one shared execution may last, counted from its start; no limit when null.
        /// Past it, the work is cancelled, every attached caller gets a
        /// <see cref="TimeoutException"/>, and the next caller starts afresh. Without a limit,
        /// a hung execution keeps being joined for as long as someone is waiting for it.
        /// </param>
        public SingleFlight(IEqualityComparer<TKey>? comparer = null, TimeSpan? maxDuration = null)
        {
            if (maxDuration is { } limit && limit != Timeout.InfiniteTimeSpan)
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, TimeSpan.Zero, nameof(maxDuration));

            _inFlight = new Dictionary<TKey, Flight>(comparer);
            _maxDuration = maxDuration ?? Timeout.InfiniteTimeSpan;
        }

        /// <summary>Number of times the factory actually ran.</summary>
        public long Executed => Interlocked.Read(ref _executed);

        /// <summary>Number of callers that attached to an already in-flight execution.</summary>
        public long Coalesced => Interlocked.Read(ref _coalesced);

        /// <summary>
        /// Runs <paramref name="factory"/> for <paramref name="key"/>, or attaches to an
        /// in-flight run with the same key. Cancelling <paramref name="callerToken"/> only
        /// detaches this caller. The token handed to <paramref name="factory"/> belongs to the
        /// shared work: it is cancelled once every attached caller has left, or when the work
        /// exceeds the maximum duration.
        /// </summary>
        public async Task<TResult> RunAsync(
            TKey key,
            Func<CancellationToken, Task<TResult>> factory,
            CancellationToken callerToken = default)
        {
            callerToken.ThrowIfCancellationRequested();

            var flight = Join(key, factory);
            try
            {
                return await flight.Result.WaitAsync(callerToken).ConfigureAwait(false);
            }
            finally
            {
                Leave(key, flight);
            }
        }

        /// <summary>
        /// Stops new callers from joining anything currently in flight. Callers already
        /// attached still get their result. Call it after a write, so that a read issued
        /// after the write cannot be served by a read that started before it.
        /// </summary>
        public void ForgetInFlight()
        {
            lock (_lock)
                _inFlight.Clear();
        }

        private Flight Join(TKey key, Func<CancellationToken, Task<TResult>> factory)
        {
            lock (_lock)
            {
                if (_inFlight.TryGetValue(key, out var existing) && !existing.IsSettled)
                {
                    existing.Waiters++;
                    Interlocked.Increment(ref _coalesced);
                    return existing;
                }

                var flight = new Flight(factory, _maxDuration) { Waiters = 1 };
                _inFlight[key] = flight;
                Interlocked.Increment(ref _executed);
                return flight;
            }
        }

        private void Leave(TKey key, Flight flight)
        {
            lock (_lock)
            {
                if (--flight.Waiters > 0)
                    return;

                // Last one out. Remove the entry before cancelling, so that the next caller
                // starts a fresh flight. It may already hold a newer flight: leave that alone.
                if (_inFlight.TryGetValue(key, out var current) && ReferenceEquals(current, flight))
                    _inFlight.Remove(key);
            }

            flight.Abandon();
        }

        /// <summary>One shared execution and the number of callers still waiting for it.</summary>
        private sealed class Flight
        {
            private readonly CancellationTokenSource _stop = new();
            private readonly Lazy<Task<TResult>> _work;

            public Flight(Func<CancellationToken, Task<TResult>> factory, TimeSpan maxDuration)
                => _work = new Lazy<Task<TResult>>(() => RunAsync(factory, maxDuration));

            public int Waiters { get; set; }

            /// <summary>The shared task. The first access starts the work, outside the lock.</summary>
            public Task<TResult> Result => _work.Value;

            public bool IsSettled => _work.IsValueCreated && _work.Value.IsCompleted;

            // Being async, it also turns a synchronously-throwing factory into a faulted task, so
            // every waiter observes the exception the same way.
            private async Task<TResult> RunAsync(
                Func<CancellationToken, Task<TResult>> factory, TimeSpan maxDuration)
            {
                var work = factory(_stop.Token);
                try
                {
                    // Waiting rather than only cancelling: work that ignores its token must not
                    // hold the callers past the limit either.
                    return await work.WaitAsync(maxDuration).ConfigureAwait(false);
                }
                catch (TimeoutException) when (!work.IsCompleted)
                {
                    Stop(work);
                    throw new TimeoutException($"The shared work did not complete within {maxDuration}.");
                }
            }

            /// <summary>Cancels the work if it is still running; nobody is waiting for it.</summary>
            public void Abandon()
            {
                if (IsSettled)
                {
                    _ = Result.Exception; // a caller that left just before may not have seen it
                    return;
                }

                Stop(Result);
            }

            private void Stop(Task unattended)
            {
                // Nobody will await the task any more: observe its fault, if any.
                _ = unattended.ContinueWith(
                    t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                // CancelAsync runs the callbacks on the thread pool, not on the thread of the
                // caller that happened to leave last.
                _ = _stop.CancelAsync();
            }
        }
    }
}
