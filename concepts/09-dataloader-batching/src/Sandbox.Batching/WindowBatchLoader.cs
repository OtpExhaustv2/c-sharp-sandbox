namespace Sandbox.Batching
{
    /// <summary>
    /// Time window + maximum size. A batch leaves once its first key has waited for the whole
    /// window, or as soon as it is full. Every load pays for the wait, even a lone one, but
    /// calls made together do leave together.
    /// </summary>
    /// <param name="fetch">Loads the values of one batch.</param>
    /// <param name="window">
    /// How long the first key waits for others. The system timer may stretch it: on Windows its
    /// resolution is about 15 ms, so a 2 ms window can last that long.
    /// </param>
    /// <param name="options">Limits, comparer and clock.</param>
    public sealed class WindowBatchLoader<TKey, TValue>(
        BatchFetch<TKey, TValue> fetch, TimeSpan window, BatchOptions<TKey>? options = null)
        : BatchLoader<TKey, TValue>(fetch, window, leavesWhenIdle: false, options)
        where TKey : notnull
        where TValue : class;
}
