namespace Sandbox.Batching
{
    /// <summary>
    /// The DataLoader pattern: callers ask for one key each, and the loader groups those keys
    /// into fewer, larger fetches. Subclasses only decide <em>when</em> a batch leaves.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Everything that calls the same instance can end up in the same batch, so the lifetime of
    /// the instance decides who shares: one per HTTP request, or one for the whole application.
    /// Callers asking for the same key together receive the same object: treat it as read-only.
    /// </para>
    /// <para>
    /// Nothing is cached, and a call never joins a batch that has already left: a load always
    /// sees data at least as recent as the moment it was made.
    /// </para>
    /// </remarks>
    public abstract class BatchLoader<TKey, TValue>
        where TKey : notnull
        where TValue : class
    {
        // Guards everything below, including the counts held by loads and batches. The fetch and
        // the callers' code never run while it is held.
        private readonly Lock _lock = new();
        private readonly LinkedList<Load> _queue = new(); // oldest first
        private readonly Dictionary<TKey, LinkedListNode<Load>> _queued;
        private int _running;     // fetches that have not ended, abandoned ones included
        private int _wanted;      // running fetches that somebody still waits for
        private bool _timerArmed;

        private readonly BatchFetch<TKey, TValue> _fetch;
        private readonly BatchOptions<TKey> _options;
        private readonly TimeProvider _clock;
        private readonly TimeSpan _maxWait;
        private readonly bool _leavesWhenIdle;
        private readonly ITimer _timer;

        /// <param name="fetch">Loads the values of one batch.</param>
        /// <param name="maxWait">How long a key may wait for others before its batch is due.</param>
        /// <param name="leavesWhenIdle">Whether a key leaves at once when nothing is running.</param>
        /// <param name="options">Limits, comparer and clock.</param>
        private protected BatchLoader(
            BatchFetch<TKey, TValue> fetch, TimeSpan maxWait, bool leavesWhenIdle, BatchOptions<TKey>? options)
        {
            ArgumentNullException.ThrowIfNull(fetch);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxWait, TimeSpan.Zero);
            _options = options ?? new BatchOptions<TKey>();
            _options.Validate();

            _fetch = fetch;
            _maxWait = maxWait;
            _leavesWhenIdle = leavesWhenIdle;
            _clock = _options.TimeProvider;
            _queued = new Dictionary<TKey, LinkedListNode<Load>>(_options.KeyComparer);
            _timer = CreateTimer();
        }

        /// <summary>
        /// Loads the value of <paramref name="key"/>, or null when there is none. Cancelling
        /// <paramref name="callerToken"/> only detaches this caller: the rest of the batch goes on.
        /// </summary>
        /// <exception cref="TimeoutException">
        /// The value did not arrive within <see cref="BatchOptions{TKey}.LoadTimeout"/>.
        /// </exception>
        /// <exception cref="BatchQueueFullException">Too many keys are already waiting.</exception>
        public async Task<TValue?> LoadAsync(TKey key, CancellationToken callerToken = default)
        {
            callerToken.ThrowIfCancellationRequested();

            var load = Join(key);
            try
            {
                return await load.Result.WaitAsync(_options.LoadTimeout, _clock, callerToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (!load.Result.IsCompleted)
            {
                BatchMetrics.LoadTimedOut(_options.Name);
                throw new TimeoutException($"The value was not loaded within {_options.LoadTimeout}.");
            }
            finally
            {
                Leave(load);
            }
        }

        private Load Join(TKey key)
        {
            lock (_lock)
            {
                if (_queued.TryGetValue(key, out var existing))
                {
                    existing.Value.Waiters++;
                    return existing.Value;
                }

                if (_queue.Count < _options.MaxQueuedKeys)
                {
                    var load = new Load(key, _clock.GetTimestamp()) { Waiters = 1 };
                    _queued.Add(key, _queue.AddLast(load));
                    SendWhatIsDue();
                    return load;
                }
            }

            BatchMetrics.LoadRejected(_options.Name);
            throw new BatchQueueFullException(_options.MaxQueuedKeys);
        }

        private void Leave(Load load)
        {
            if (load.Result.IsCompleted)
                return;

            lock (_lock)
            {
                if (--load.Waiters > 0)
                    return;

                if (load.Batch is not { } batch)
                {
                    // Not sent yet: nobody wants this key any more, so do not fetch it.
                    _queued.Remove(load.Key, out var node);
                    _queue.Remove(node!);
                    return;
                }

                if (--batch.WantedLoads > 0 || batch.IsOver)
                    return;

                // The next keys need not wait for work that nobody wants.
                batch.IsAbandoned = true;
                _wanted--;
                SendWhatIsDue();
            }

            // CancelAsync runs the callbacks on the thread pool, not on this caller's thread.
            _ = load.Batch.Stop.CancelAsync();
        }

        /// <summary>
        /// The one place where batches leave. Called under the lock whenever the answer may have
        /// changed: a key arrived, a fetch ended or was abandoned, the oldest key waited enough.
        /// </summary>
        private void SendWhatIsDue()
        {
            while (_queue.First is { Value: var oldest } && _running < _options.MaxParallelBatches)
            {
                var remaining = _maxWait - _clock.GetElapsedTime(oldest.QueuedAt);
                var isDue = _queue.Count >= _options.MaxBatchSize // waiting longer would add nothing
                    || remaining <= TimeSpan.Zero
                    || (_leavesWhenIdle && _wanted == 0);

                if (!isDue)
                {
                    WakeUpIn(remaining);
                    return;
                }
                SendBatch();
            }
        }

        private void SendBatch()
        {
            var batch = new Batch(Math.Min(_queue.Count, _options.MaxBatchSize), _clock.GetTimestamp());
            while (batch.Loads.Count < batch.Loads.Capacity)
            {
                var load = _queue.First!.Value;
                _queue.RemoveFirst();
                _queued.Remove(load.Key);
                load.Batch = batch;
                batch.Loads.Add(load);
            }
            batch.WantedLoads = batch.Loads.Count;
            _running++;
            _wanted++;

            // The thread pool rather than this thread, which holds the lock and belongs to one of
            // the callers. "Unsafe" means that the caller's ExecutionContext does not follow: an
            // ambient user (IHttpContextAccessor, AsyncLocal) must not leak into shared work.
            ThreadPool.UnsafeQueueUserWorkItem(
                static x => _ = x.Loader.RunAsync(x.Batch), (Loader: this, Batch: batch), preferLocal: false);
        }

        private async Task RunAsync(Batch batch)
        {
            var started = _clock.GetTimestamp();
            IReadOnlyDictionary<TKey, TValue>? values = null;
            Exception? failure = null;
            try
            {
                values = await _fetch(batch.Loads.ConvertAll(load => load.Key), batch.Stop.Token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The fetch returned null instead of a dictionary.");
            }
            catch (OperationCanceledException exception) when (!batch.Stop.IsCancellationRequested)
            {
                // As it is, callers would take it for their own cancellation, and ASP.NET Core for
                // a client that left. It is a failure, such as a timeout inside the fetch.
                failure = new InvalidOperationException("The fetch was cancelled, but not by its callers.", exception);
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            lock (_lock)
            {
                batch.IsOver = true;
                _running--;
                if (!batch.IsAbandoned)
                    _wanted--;
                SendWhatIsDue();
            }

            if (failure is null)
                failure = HandOut(batch, values!);
            if (failure is not null)
            {
                // One query, one outcome: every caller of the batch sees the failure.
                foreach (var load in batch.Loads)
                    load.Fail(failure);
            }

            BatchMetrics.BatchFinished(
                _options.Name,
                batch.Loads.Count,
                _clock.GetElapsedTime(batch.Loads[0].QueuedAt, batch.SentAt),
                _clock.GetElapsedTime(started),
                outcome: batch.IsAbandoned ? "abandoned" : failure is null ? "success" : "failure");
        }

        private Exception? HandOut(Batch batch, IReadOnlyDictionary<TKey, TValue> values)
        {
            try
            {
                // Indexed again with the loader's own comparer: the database may return "ABC" for
                // "abc", and the dictionary of the fetch may not know that they are the same key.
                var byKey = new Dictionary<TKey, TValue>(values.Count, _options.KeyComparer);
                foreach (var (key, value) in values)
                    byKey[key] = value;

                foreach (var load in batch.Loads)
                    load.Succeed(byKey.GetValueOrDefault(load.Key));
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        private void WakeUpIn(TimeSpan delay)
        {
            // An armed timer is left alone even if it was meant for a key that has gone since:
            // it wakes up early, finds nothing due, and is armed again for the time that remains.
            if (_timerArmed)
                return;

            _timerArmed = true;
            // Timers count whole milliseconds; rounding down would make this one spin.
            _timer.Change(TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
        }

        private void OnTimer()
        {
            lock (_lock)
            {
                _timerArmed = false;
                SendWhatIsDue();
            }
        }

        private ITimer CreateTimer()
        {
            // A timer keeps the ExecutionContext it was created in. For a singleton that would be
            // the context of whichever HTTP request came first, kept for ever.
            using (ExecutionContext.IsFlowSuppressed() ? default(AsyncFlowControl?) : ExecutionContext.SuppressFlow())
            {
                return _clock.CreateTimer(
                    static loader => ((BatchLoader<TKey, TValue>)loader!).OnTimer(),
                    this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>One key and the number of callers waiting for it.</summary>
        private sealed class Load(TKey key, long queuedAt)
        {
            // Asynchronous continuations: a caller's code must not run in the middle of handing
            // out the results of the batch.
            private readonly TaskCompletionSource<TValue?> _result =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public TKey Key => key;
            public long QueuedAt => queuedAt;
            public Task<TValue?> Result => _result.Task;
            public int Waiters { get; set; }

            /// <summary>The batch it left in; null while it is queued.</summary>
            public Batch? Batch { get; set; }

            public void Succeed(TValue? value) => _result.TrySetResult(value);

            public void Fail(Exception exception)
            {
                if (_result.TrySetException(exception))
                    _ = _result.Task.Exception; // every caller may have left already
            }
        }

        /// <summary>One fetch and the number of its keys that somebody still wants.</summary>
        private sealed class Batch(int size, long sentAt)
        {
            public List<Load> Loads { get; } = new(size);
            public long SentAt => sentAt;
            public int WantedLoads { get; set; }
            public bool IsAbandoned { get; set; }
            public bool IsOver { get; set; }
            public CancellationTokenSource Stop { get; } = new();
        }
    }
}
