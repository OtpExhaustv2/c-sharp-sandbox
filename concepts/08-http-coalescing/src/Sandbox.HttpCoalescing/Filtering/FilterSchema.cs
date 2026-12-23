namespace Sandbox.HttpCoalescing.Filtering
{
    public enum FieldType { Text, Integer, Number, Boolean }

    /// <summary>
    /// The fields a client may filter on. Parameters protect values, but a column name cannot
    /// be a parameter: names reach the SQL only from here, never from the request body.
    /// </summary>
    public sealed class FilterSchema(string table, string keyColumn)
    {
        private readonly Dictionary<string, (string Column, FieldType Type)> _fields
            = new(StringComparer.OrdinalIgnoreCase);

        public string Table { get; } = table;

        /// <summary>Used to order results, so that the same filter always gives the same response.</summary>
        public string KeyColumn { get; } = keyColumn;

        public FilterSchema Field(string name, string column, FieldType type)
        {
            _fields.Add(name, (column, type));
            return this;
        }

        internal (string Column, FieldType Type) Resolve(string name)
            => _fields.TryGetValue(name, out var field)
                ? field
                : throw new FilterException($"Unknown field '{name}'. Known fields: {string.Join(", ", _fields.Keys)}.");
    }

    /// <summary>The filter sent by the client is invalid. The message is safe to return to it.</summary>
    public sealed class FilterException(string message) : Exception(message);
}
