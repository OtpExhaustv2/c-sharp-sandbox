using Sandbox.LinqToSql;

namespace Sandbox.ChangeTracking
{
    /// <summary>
    /// Turns a tracked entry into the parameterized command that brings its row in line:
    /// INSERT for Added, UPDATE (changed columns only) for Modified, DELETE for Deleted.
    /// </summary>
    public sealed class CommandBuilder
    {
        private readonly SqlDialect _dialect;

        public CommandBuilder(SqlDialect dialect) => _dialect = dialect;

        /// <summary>The command for the entry's current state, or null when there is nothing to write.</summary>
        public CompiledSql? Build(EntityEntry entry) => entry.State switch
        {
            EntityState.Added => Insert(entry),
            EntityState.Modified => Update(entry),
            EntityState.Deleted => Delete(entry),
            _ => null,
        };

        public CompiledSql Insert(EntityEntry entry)
        {
            var map = entry.Map;
            var parameters = new Dictionary<string, object?>();

            // A generated key is left out of the INSERT: the database fills it in.
            var columns = map.Columns.Where(c => !(map.KeyIsGenerated && ReferenceEquals(c, map.Key))).ToArray();
            var columnList = string.Join(", ", columns.Select(c => _dialect.Quote(c.Name)));
            var valueList = string.Join(", ", columns.Select(c => AddParameter(parameters, c.GetParameterValue(entry.Entity))));
            var table = _dialect.Quote(map.Table);

            var sql = map.KeyIsGenerated
                ? _dialect.InsertReturningKey(table, columnList, valueList, _dialect.Quote(map.Key.Name))
                : $"INSERT INTO {table} ({columnList}) VALUES ({valueList})";

            return new CompiledSql(sql, parameters);
        }

        public CompiledSql Update(EntityEntry entry)
        {
            var parameters = new Dictionary<string, object?>();
            var assignments = entry.GetChanges()
                .Select(c => $"{_dialect.Quote(c.Column.Name)} = {AddParameter(parameters, ColumnMap.ToParameterValue(c.Current))}")
                .ToArray();

            if (assignments.Length == 0)
                throw new InvalidOperationException("Nothing changed on this entity: there is no UPDATE to build.");

            return new CompiledSql(
                $"UPDATE {_dialect.Quote(entry.Map.Table)} SET {string.Join(", ", assignments)}{WhereKey(entry.Map, entry.OriginalKey, parameters)}",
                parameters);
        }

        public CompiledSql Delete(EntityEntry entry)
        {
            var parameters = new Dictionary<string, object?>();
            return new CompiledSql(
                $"DELETE FROM {_dialect.Quote(entry.Map.Table)}{WhereKey(entry.Map, entry.OriginalKey, parameters)}",
                parameters);
        }

        public CompiledSql SelectByKey(EntityMap map, object key)
        {
            var parameters = new Dictionary<string, object?>();
            var columnList = string.Join(", ", map.Columns.Select(c => _dialect.Quote(c.Name)));
            return new CompiledSql(
                $"SELECT {columnList} FROM {_dialect.Quote(map.Table)}{WhereKey(map, key, parameters)}",
                parameters);
        }

        private string WhereKey(EntityMap map, object? key, Dictionary<string, object?> parameters)
            => $" WHERE {_dialect.Quote(map.Key.Name)} = {AddParameter(parameters, ColumnMap.ToParameterValue(key))}";

        private static string AddParameter(Dictionary<string, object?> parameters, object? value)
        {
            var name = "@p" + parameters.Count;
            parameters[name] = value;
            return name;
        }
    }
}
