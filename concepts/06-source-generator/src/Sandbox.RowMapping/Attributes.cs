namespace Sandbox.RowMapping
{
    /// <summary>
    /// Marks a partial class, struct or record for which the source generator emits an
    /// <see cref="IRowMappable{TSelf}"/> implementation at compile time.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = false)]
    public sealed class GenerateRowMapperAttribute : Attribute
    {
    }

    /// <summary>Maps a property or constructor parameter to a column with a different name.</summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter, Inherited = false)]
    public sealed class ColumnAttribute : Attribute
    {
        public ColumnAttribute(string name) => Name = name;

        public string Name { get; }
    }

    /// <summary>Excludes a settable property from the mapping.</summary>
    [AttributeUsage(AttributeTargets.Property, Inherited = false)]
    public sealed class IgnoreColumnAttribute : Attribute
    {
    }
}
