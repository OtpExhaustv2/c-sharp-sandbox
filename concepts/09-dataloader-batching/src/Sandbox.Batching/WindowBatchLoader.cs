namespace Sandbox.Batching
{
    /// <summary>
    /// Time window + maximum size. The first key opens a window; the batch leaves when the
    /// window closes, or as soon as it is full. Every load pays for the wait, even a lone one,
    /// but calls made together do leave together.
    /// </summary>
    public sealed class WindowBatchLoader<TKey, TValue> : BatchLoader<TKey, TValue>
        where TKey : notnull
        where TValue : class
    {
        private readonly TimeSpan _window;
        private Window? _open; // null when the queue is empty

        /// <param name="fetch">Loads the values of one batch.</param>
        /// <param name="window">
        /// How long the first key waits for others. The system timer may stretch it: on Windows
        /// its resolution is about 15 ms, so a 2 ms window can last that long.
        /// </param>
        /// <param name="options">Size, duration, comparer and clock.</param>
        public WindowBatchLoader(
            BatchFetch<TKey, TValue> fetch, TimeSpan window, BatchOptions<TKey>? options = null)
            : base(fetch, options)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
            _window = window;
        }

        private protected override void OnKeyQueued()
        {
            if (QueuedKeys == MaxBatchSize)
            {
                CloseWindow();
                SendBatch();
            }
            else if (_open is null)
            {
                OpenWindow();
            }
        }

        private protected override void OnQueueAbandoned() => CloseWindow();

        private void OpenWindow()
        {
            // Each window is its own object, so that a timer firing just as its window closes
            // early cannot be mistaken for the end of the next one.
            var window = _open = new Window();
            window.Timer = Clock.CreateTimer(_ => OnElapsed(window), null, _window, Timeout.InfiniteTimeSpan);
        }

        private void CloseWindow()
        {
            _open?.Timer?.Dispose();
            _open = null;
        }

        private void OnElapsed(Window window)
        {
            lock (SyncRoot)
            {
                if (!ReferenceEquals(_open, window))
                    return;

                CloseWindow();
                SendBatch();
            }
        }

        private sealed class Window
        {
            public ITimer? Timer { get; set; }
        }
    }
}
