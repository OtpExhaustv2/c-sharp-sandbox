using System.Collections.Concurrent;

namespace Sandbox.RequestCoalescing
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
                    t =>
                    {
                        _inFlight.TryRemove(
                            new KeyValuePair<TKey, Lazy<Task<TResult>>>(key, entry));
                        // Observe any fault so a fully-cancelled waiter set does not
                        // leave the shared task's exception unobserved.
                        _ = t.Exception;
                    },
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
