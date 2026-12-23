namespace Sandbox.Batching
{
    /// <summary>
    /// Loads many keys in one go, typically with <c>WHERE Id IN (...)</c>. The keys are distinct.
    /// A key without a value is simply left out of the result.
    /// </summary>
    /// <param name="keys">The keys to load, in the order they were asked for.</param>
    /// <param name="cancellationToken">
    /// Belongs to the batch, not to a caller: cancelled once nobody waits for any of its keys,
    /// or when the batch exceeds <see cref="BatchOptions{TKey}.MaxDuration"/>.
    /// </param>
    public delegate Task<IReadOnlyDictionary<TKey, TValue>> BatchFetch<TKey, TValue>(
        IReadOnlyList<TKey> keys, CancellationToken cancellationToken) where TKey : notnull;

    /// <summary>Settings shared by every batching strategy.</summary>
    public sealed record BatchOptions<TKey> where TKey : notnull
    {
        /// <summary>
        /// The most keys one batch may hold. SQL Server refuses a query with more than about
        /// 2,100 parameters.
        /// </summary>
        public int MaxBatchSize { get; init; } = 100;

        /// <summary>
        /// How long one batch may run. Past it, its callers get a <see cref="TimeoutException"/>.
        /// It matters most to <see cref="WhileBusyBatchLoader{TKey, TValue}"/>, where a hung
        /// batch would otherwise block every key queued behind it.
        /// </summary>
        public TimeSpan MaxDuration { get; init; } = TimeSpan.FromSeconds(30);

        /// <summary>Decides which keys are duplicates; the default comparer when null.</summary>
        public IEqualityComparer<TKey>? KeyComparer { get; init; }

        /// <summary>The clock; replaced in tests.</summary>
        public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
    }
}
