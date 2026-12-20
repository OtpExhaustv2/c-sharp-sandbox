namespace Sandbox.LinqToSql
{
    /// <summary>
    /// Executes a <see cref="CompiledSql"/> query. Seam that lets the executor be
    /// decorated (e.g. by <see cref="CoalescingExecutor"/>) and faked in tests.
    /// </summary>
    public interface ISqlExecutor
    {
        /// <summary>Executes the query and buffers all rows into a list.</summary>
        Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
            CompiledSql query, CancellationToken cancellationToken = default);

        /// <summary>Executes the query and streams rows one at a time.</summary>
        IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
            CompiledSql query, CancellationToken cancellationToken = default);

        /// <summary>Executes the query and returns the first column of the first row.</summary>
        Task<object?> ExecuteScalarAsync(
            CompiledSql query, CancellationToken cancellationToken = default);
    }
}
