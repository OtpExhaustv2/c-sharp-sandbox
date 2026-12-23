namespace Sandbox.Batching
{
    /// <summary>
    /// The DataLoader pattern: callers ask for one key each, and the loader groups those keys
    /// into fewer, larger fetches. Subclasses only decide <em>when</em> a batch leaves.
    /// </summary>
    /// <remarks>
    /// Everything that calls the same instance can end up in the same batch, so the lifetime of
    /// the instance decides who shares: one per HTTP request, or one for the whole application.
    /// Nothing is cached, and a call never joins a batch that has already left: a load always
    /// sees data at least as recent as the moment it was made.
    /// </remarks>
    public abstract class BatchLoader<TKey, TValue>
        where TKey : notnull
        where TValue : class
    {
        // Guards the queue, every waiter count and the subclass's state. No user code runs while
        // it is held.
        private readonly Lock _lock = new();
        private readonly LinkedList<Load> _queue = new();
        private readonly Dictionary<TKey, LinkedListNode<Load>> _queued;
        private readonly BatchFetch<TKey, TValue> _fetch;
        private readonly BatchOptions<TKey> _options;

        private protected BatchLoader(BatchFetch<TKey, TValue> fetch, BatchOptions<TKey>? options)
        {
            ArgumentNullException.ThrowIfNull(fetch);
            _options = options ?? new BatchOptions<TKey>();
            ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxBatchSize, 1, nameof(options));
            if (_options.MaxDuration != Timeout.InfiniteTimeSpan)
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_options.MaxDuration, TimeSpan.Zero, nameof(options));

            _fetch = fetch;
            _queued = new Dictionary<TKey, LinkedListNode<Load>>(_options.KeyComparer);
        }

        private protected Lock SyncRoot => _lock;
        private protected int QueuedKeys => _queue.Count;
        private protected int MaxBatchSize => _options.MaxBatchSize;
        private protected TimeProvider Clock => _options.TimeProvider;

        /// <summary>
        /// Loads the value of <paramref name="key"/>, or null when there is none. Cancelling
        /// <paramref name="callerToken"/> only detaches this caller: the rest of the batch goes on.
        /// </summary>
        public async Task<TValue?> LoadAsync(TKey key, CancellationToken callerToken = default)
        {
            callerToken.ThrowIfCancellationRequested();

            var load = Join(key);
            try
            {
                return await load.Result.WaitAsync(callerToken).ConfigureAwait(false);
            }
            finally
            {
                Leave(load);
            }
        }

        // The strategy: three events, all raised under the lock, to which a subclass responds by
        // calling SendBatch, or by waiting.

        /// <summary>A new key joined the queue.</summary>
        private protected abstract void OnKeyQueued();

        /// <summary>The callers of the last queued key left before it was sent.</summary>
        private protected virtual void OnQueueAbandoned() { }

        /// <summary>A batch is over, whatever its outcome.</summary>
        private protected virtual void OnBatchFinished() { }

        /// <summary>Sends the oldest queued keys, up to the maximum size. Call it under the lock.</summary>
        private protected void SendBatch()
        {
            var batch = new Batch(Math.Min(_queue.Count, MaxBatchSize));
            while (batch.Loads.Count < batch.Loads.Capacity)
            {
                var load = _queue.First!.Value;
                _queue.RemoveFirst();
                _queued.Remove(load.Key);
                load.Batch = batch;
                batch.Loads.Add(load);
            }
            batch.WantedLoads = batch.Loads.Count;

            // The thread pool rather than this thread, which holds the lock and belongs to one of
            // the callers. "Unsafe" means that the caller's ExecutionContext does not follow: an
            // ambient user (IHttpContextAccessor, AsyncLocal) must not leak into shared work.
            ThreadPool.UnsafeQueueUserWorkItem(static x => _ = x.Loader.RunAsync(x.Batch), (Loader: this, Batch: batch), preferLocal: false);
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

                var load = new Load(key) { Waiters = 1 };
                _queued.Add(key, _queue.AddLast(load));
                OnKeyQueued();
                return load;
            }
        }

        private void Leave(Load load)
        {
            if (load.Result.IsCompleted)
                return;

            lock (_lock)
            {
                if (--load.Waiters > 0)
                    return;

                if (load.Batch is null)
                {
                    // Not sent yet: nobody wants this key any more, so do not fetch it.
                    _queued.Remove(load.Key, out var node);
                    _queue.Remove(node!);
                    if (_queue.Count == 0)
                        OnQueueAbandoned();
                    return;
                }

                if (--load.Batch.WantedLoads > 0)
                    return;
            }

            // CancelAsync runs the callbacks on the thread pool, not on this caller's thread.
            _ = load.Batch.Stop.CancelAsync();
        }

        private async Task RunAsync(Batch batch)
        {
            try
            {
                var values = await FetchAsync(batch).ConfigureAwait(false);
                foreach (var load in batch.Loads)
                    load.Succeed(values.TryGetValue(load.Key, out var value) ? value : null);
            }
            catch (Exception exception)
            {
                // One query, one outcome: every caller of the batch sees the failure.
                foreach (var load in batch.Loads)
                    load.Fail(exception);
            }
        }

        private async Task<IReadOnlyDictionary<TKey, TValue>> FetchAsync(Batch batch)
        {
            Task<IReadOnlyDictionary<TKey, TValue>>? work = null;
            try
            {
                work = _fetch(batch.Loads.ConvertAll(load => load.Key), batch.Stop.Token);

                // Waiting rather than only cancelling: a fetch that ignores its token must not
                // hold the queue once it is abandoned or late.
                return await work
                    .WaitAsync(_options.MaxDuration, _options.TimeProvider, batch.Stop.Token)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException) when (work is { IsCompleted: false })
            {
                _ = batch.Stop.CancelAsync();
                throw new TimeoutException($"The batch did not complete within {_options.MaxDuration}.");
            }
            finally
            {
                // If the fetch is still running, nobody will await it: observe its fault, if any.
                _ = work?.ContinueWith(
                    static t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                lock (_lock)
                    OnBatchFinished();
            }
        }

        /// <summary>One key and the number of callers waiting for it.</summary>
        private sealed class Load(TKey key)
        {
            // Asynchronous continuations: a caller's code must not run in the middle of handing
            // out the results of the batch.
            private readonly TaskCompletionSource<TValue?> _result =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public TKey Key => key;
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
        private sealed class Batch(int size)
        {
            public List<Load> Loads { get; } = new(size);
            public int WantedLoads { get; set; }
            public CancellationTokenSource Stop { get; } = new();
        }
    }
}
