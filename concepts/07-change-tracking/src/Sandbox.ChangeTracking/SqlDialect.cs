namespace Sandbox.ChangeTracking
{
    /// <summary>
    /// The two places where the write commands differ between databases: how identifiers are
    /// quoted, and how an INSERT hands back the key the database generated.
    /// </summary>
    public abstract class SqlDialect
    {
        public static SqlDialect SqlServer { get; } = new SqlServerDialect();
        public static SqlDialect Sqlite { get; } = new SqliteDialect();

        public abstract string Quote(string identifier);

        /// <summary>An INSERT that returns the generated key as its single scalar result.</summary>
        public abstract string InsertReturningKey(string table, string columnList, string valueList, string keyColumn);

        private sealed class SqlServerDialect : SqlDialect
        {
            public override string Quote(string identifier) => "[" + identifier.Replace("]", "]]") + "]";

            public override string InsertReturningKey(string table, string columnList, string valueList, string keyColumn)
                => $"INSERT INTO {table} ({columnList}) OUTPUT INSERTED.{keyColumn} VALUES ({valueList})";
        }

        private sealed class SqliteDialect : SqlDialect
        {
            public override string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

            public override string InsertReturningKey(string table, string columnList, string valueList, string keyColumn)
                => $"INSERT INTO {table} ({columnList}) VALUES ({valueList}) RETURNING {keyColumn}";
        }
    }
}
