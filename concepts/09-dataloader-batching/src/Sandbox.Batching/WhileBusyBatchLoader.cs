namespace Sandbox.Batching
{
    /// <summary>
    /// Batch while busy. A key leaves at once when nothing is running; keys that arrive during a
    /// fetch queue up and leave together when it ends. There is no delay to tune: batches grow
    /// with the load. In return, a key may wait for a whole fetch that does not concern it.
    /// </summary>
    public sealed class WhileBusyBatchLoader<TKey, TValue> : BatchLoader<TKey, TValue>
        where TKey : notnull
        where TValue : class
    {
        private readonly int _maxParallelBatches;
        private int _running;

        /// <param name="fetch">Loads the values of one batch.</param>
        /// <param name="maxParallelBatches">
        /// How many batches may run at once. More of them shortens the queue, but makes smaller
        /// batches: when idle, that many keys each leave alone.
        /// </param>
        /// <param name="options">Size, duration, comparer and clock.</param>
        public WhileBusyBatchLoader(
            BatchFetch<TKey, TValue> fetch, int maxParallelBatches = 1, BatchOptions<TKey>? options = null)
            : base(fetch, options)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelBatches, 1);
            _maxParallelBatches = maxParallelBatches;
        }

        private protected override void OnKeyQueued() => SendIfPossible();

        private protected override void OnBatchFinished()
        {
            _running--;
            SendIfPossible();
        }

        private void SendIfPossible()
        {
            // One batch per event is enough: each event adds one key or frees one slot.
            if (QueuedKeys == 0 || _running == _maxParallelBatches)
                return;

            _running++;
            SendBatch();
        }
    }
}
