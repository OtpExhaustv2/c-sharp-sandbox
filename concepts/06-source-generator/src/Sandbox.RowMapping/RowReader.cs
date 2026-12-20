using System.Data.Common;
using System.Runtime.CompilerServices;

namespace Sandbox.RowMapping
{
    /// <summary>Reads typed rows out of a <see cref="DbDataReader"/> through generated mappers.</summary>
    public static class RowReader
    {
        /// <summary>Reads every remaining row and buffers them into a list.</summary>
        public static List<T> ReadAll<T>(this DbDataReader reader) where T : IRowMappable<T>
        {
            var ordinals = T.ResolveOrdinals(reader);
            var rows = new List<T>();

            while (reader.Read())
                rows.Add(T.FromRow(reader, ordinals));

            return rows;
        }

        /// <summary>Reads every remaining row and buffers them into a list.</summary>
        public static async Task<List<T>> ReadAllAsync<T>(
            this DbDataReader reader,
            CancellationToken cancellationToken = default) where T : IRowMappable<T>
        {
            var ordinals = T.ResolveOrdinals(reader);
            var rows = new List<T>();

            while (await reader.ReadAsync(cancellationToken))
                rows.Add(T.FromRow(reader, ordinals));

            return rows;
        }

        /// <summary>Streams rows one at a time, without buffering.</summary>
        public static async IAsyncEnumerable<T> StreamAsync<T>(
            this DbDataReader reader,
            [EnumeratorCancellation] CancellationToken cancellationToken = default) where T : IRowMappable<T>
        {
            var ordinals = T.ResolveOrdinals(reader);

            while (await reader.ReadAsync(cancellationToken))
                yield return T.FromRow(reader, ordinals);
        }
    }
}
