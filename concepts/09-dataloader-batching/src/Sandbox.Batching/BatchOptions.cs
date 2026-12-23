namespace Sandbox.Batching
{
    /// <summary>
    /// Loads many keys in one go, typically with <c>WHERE Id IN (...)</c>. The keys are distinct.
    /// A key without a value is simply left out of the result.
    /// </summary>
    /// <param name="keys">The keys to load, in the order they were asked for.</param>
    /// <param name="cancellationToken">
    /// Belongs to the batch, not to a caller: cancelled once nobody waits for any of its keys.
    /// It must be honoured, because the batch occupies one of the
    /// <see cref="BatchOptions{TKey}.MaxParallelBatches"/> until the fetch really ends.
    /// </param>
    public delegate Task<IReadOnlyDictionary<TKey, TValue>> BatchFetch<TKey, TValue>(
        IReadOnlyList<TKey> keys, CancellationToken cancellationToken) where TKey : notnull;

    /// <summary>Limits and settings shared by every batching strategy.</summary>
    public sealed record BatchOptions<TKey> where TKey : notnull
    {
        /// <summary>
        /// The most keys one batch may hold. SQL Server refuses a query with more than about
        /// 2,100 parameters.
        /// </summary>
        public int MaxBatchSize { get; init; } = 100;

        /// <summary>
        /// The most fetches this loader may have running, whatever happens. It is what protects
        /// the connection pool from a slow database: keep it well below the size of the pool.
        /// With 1, fetches never overlap.
        /// </summary>
        public int MaxParallelBatches { get; init; } = 8;

        /// <summary>
        /// The most keys that may wait to be sent. Past it, loads fail at once with a
        /// <see cref="BatchQueueFullException"/> instead of piling up behind a database that
        /// cannot keep up.
        /// </summary>
        public int MaxQueuedKeys { get; init; } = 10_000;

        /// <summary>
        /// How long one caller may wait, in the queue and for the fetch together. Past it, the
        /// caller gets a <see cref="TimeoutException"/>.
        /// </summary>
        public TimeSpan LoadTimeout { get; init; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Decides which keys are the same, both when grouping loads and when reading the
        /// result of a fetch; the default comparer when null.
        /// </summary>
        public IEqualityComparer<TKey>? KeyComparer { get; init; }

        /// <summary>Tells loaders apart in the metrics.</summary>
        public string Name { get; init; } = "default";

        /// <summary>The clock; replaced in tests.</summary>
        public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

        internal void Validate()
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(MaxBatchSize, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(MaxParallelBatches, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(MaxQueuedKeys, MaxBatchSize);
            if (LoadTimeout != Timeout.InfiniteTimeSpan)
                ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(LoadTimeout, TimeSpan.Zero);
            ArgumentNullException.ThrowIfNull(TimeProvider);
        }
    }

    /// <summary>Too many keys are already waiting. In a web API, answer 503.</summary>
    public sealed class BatchQueueFullException(int maxQueuedKeys)
        : Exception($"The batch loader already has {maxQueuedKeys} keys waiting.");
}
