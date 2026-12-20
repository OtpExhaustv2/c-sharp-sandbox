using System.Data.Common;

namespace Sandbox.RowMapping
{
    /// <summary>
    /// A type that knows how to build itself from the current row of a <see cref="DbDataReader"/>.
    /// The members are static abstract, so generic code can call <c>T.FromRow(...)</c> directly:
    /// no reflection, no delegate, no boxing. Implementations are written by the source generator
    /// for types marked with <see cref="GenerateRowMapperAttribute"/>.
    /// </summary>
    public interface IRowMappable<TSelf> where TSelf : IRowMappable<TSelf>
    {
        /// <summary>
        /// Looks up the ordinal of every mapped column. Called once per reader, so the per-row
        /// path never searches columns by name.
        /// </summary>
        static abstract int[] ResolveOrdinals(DbDataReader reader);

        /// <summary>Builds an instance from the reader's current row.</summary>
        static abstract TSelf FromRow(DbDataReader reader, int[] ordinals);
    }
}
