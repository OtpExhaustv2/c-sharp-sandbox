namespace Sandbox.Batching
{
    /// <summary>
    /// Batch while busy. A key leaves at once when no fetch is running. Keys that arrive during
    /// a fetch wait for it to end and leave together, but never wait longer than a set time: a
    /// slow fetch does not hold up the others. Batches grow with the load, and a quiet
    /// application pays nothing.
    /// </summary>
    /// <param name="fetch">Loads the values of one batch.</param>
    /// <param name="maxWait">
    /// The longest a key waits for the running fetch before leaving anyway; 20 ms when null.
    /// Choose it a little above the usual duration of a fetch.
    /// </param>
    /// <param name="options">Limits, comparer and clock.</param>
    public sealed class WhileBusyBatchLoader<TKey, TValue>(
        BatchFetch<TKey, TValue> fetch, TimeSpan? maxWait = null, BatchOptions<TKey>? options = null)
        : BatchLoader<TKey, TValue>(fetch, maxWait ?? TimeSpan.FromMilliseconds(20), leavesWhenIdle: true, options)
        where TKey : notnull
        where TValue : class;
}
