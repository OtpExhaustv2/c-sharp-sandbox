using System.Globalization;
using System.Text;
using Sandbox.Core.Concurrency;

namespace Sandbox.Core.Sql
{
    /// <summary>
    /// Decorates an <see cref="ISqlExecutor"/> so concurrent identical buffered queries
    /// (same SQL + same parameters) execute once and share the result. Streaming is
    /// single-consumer and is passed through without coalescing.
    /// </summary>
    public sealed class CoalescingExecutor : ISqlExecutor
    {
        private readonly ISqlExecutor _inner;
        private readonly SingleFlight<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> _rows
            = new(StringComparer.Ordinal);
        private readonly SingleFlight<string, object?> _scalars
            = new(StringComparer.Ordinal);

        public CoalescingExecutor(ISqlExecutor inner) => _inner = inner;

        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
            => _rows.RunAsync(KeyFor(query), ct => _inner.ExecuteAsync(query, ct), cancellationToken);

        public Task<object?> ExecuteScalarAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
            => _scalars.RunAsync(KeyFor(query), ct => _inner.ExecuteScalarAsync(query, ct), cancellationToken);

        // A DbDataReader-backed stream is single-consumer; it cannot be shared. Pass through.
        public IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
            => _inner.ExecuteStreamAsync(query, cancellationToken);

        /// <summary>
        /// Stable cache key from a query: the SQL plus its parameters ordered by name.
        /// Parameter enumeration order is not guaranteed, so ordering is required for two
        /// otherwise-identical queries to share a key.
        /// </summary>
        internal static string KeyFor(CompiledSql query)
        {
            var sb = new StringBuilder(query.Sql);
            foreach (var p in query.Parameters.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                sb.Append('␟').Append(p.Key).Append('=');
                sb.Append(p.Value is null
                    ? "␀"
                    : Convert.ToString(p.Value, CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
