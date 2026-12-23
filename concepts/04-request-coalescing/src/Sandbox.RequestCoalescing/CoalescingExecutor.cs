using System.Globalization;
using System.Text;
using Sandbox.LinqToSql;

namespace Sandbox.RequestCoalescing
{
    /// <summary>
    /// Decorates an <see cref="ISqlExecutor"/> so concurrent identical buffered queries
    /// (same SQL + same parameters) execute once and share the result. Streaming is
    /// single-consumer and is passed through without coalescing.
    /// </summary>
    public sealed class CoalescingExecutor : ISqlExecutor
    {
        private readonly ISqlExecutor _inner;
        private readonly SingleFlight<string, IReadOnlyList<IReadOnlyDictionary<string, object?>>> _rows;
        private readonly SingleFlight<string, object?> _scalars;

        /// <param name="inner">Runs the queries.</param>
        /// <param name="maxDuration">
        /// Limit for one shared query; none when null, which leaves it to the command timeout of
        /// <paramref name="inner"/>.
        /// </param>
        public CoalescingExecutor(ISqlExecutor inner, TimeSpan? maxDuration = null)
        {
            _inner = inner;
            _rows = new(StringComparer.Ordinal, maxDuration);
            _scalars = new(StringComparer.Ordinal, maxDuration);
        }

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
        /// Call after a write: queries issued from now on will not join a query that started
        /// before it, so they see the written data.
        /// </summary>
        public void ForgetInFlight()
        {
            _rows.ForgetInFlight();
            _scalars.ForgetInFlight();
        }

        /// <summary>
        /// Stable, collision-resistant cache key from a query: the SQL plus its parameters
        /// ordered by name. Every text segment is length-prefixed (netstring style) so no
        /// separator or value content can forge another query's key, and null is encoded
        /// distinctly from any string value. Values use invariant formatting; byte arrays
        /// are hex-encoded.
        /// </summary>
        internal static string KeyFor(CompiledSql query)
        {
            var sb = new StringBuilder();
            AppendSegment(sb, query.Sql);
            foreach (var p in query.Parameters.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                AppendSegment(sb, p.Key);
                if (p.Value is null)
                {
                    sb.Append("N;");
                }
                else
                {
                    sb.Append('V');
                    AppendSegment(sb, FormatValue(p.Value));
                }
            }
            return sb.ToString();
        }

        // Length-prefixed segment "{length}:{text};" — an injective encoding, so any
        // concatenation of segments is unambiguous regardless of the characters in text.
        private static void AppendSegment(StringBuilder sb, string text)
            => sb.Append(text.Length).Append(':').Append(text).Append(';');

        private static string FormatValue(object value) => value switch
        {
            byte[] bytes => Convert.ToHexString(bytes),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
    }
}
