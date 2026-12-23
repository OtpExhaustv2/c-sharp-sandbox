using System.Data.Common;
using System.Runtime.CompilerServices;
using Sandbox.LinqToSql;

namespace Sandbox.HttpCoalescing
{
    /// <summary>
    /// <see cref="ISqlExecutor"/> over any ADO.NET provider. Each execution opens its own
    /// connection, so a query shared by several requests never depends on a connection (or a
    /// DbContext) that belongs to one of them.
    /// </summary>
    public sealed class AdoNetExecutor(Func<DbConnection> createConnection) : ISqlExecutor
    {
        public async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = CreateCommand(connection, query);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await RowMaterializer.MaterializeAsync(reader, cancellationToken);
        }

        public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
            CompiledSql query, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = CreateCommand(connection, query);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                yield return RowMaterializer.MapRow(reader);
        }

        public async Task<object?> ExecuteScalarAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var command = CreateCommand(connection, query);
            return await command.ExecuteScalarAsync(cancellationToken);
        }

        private async Task<DbConnection> OpenAsync(CancellationToken cancellationToken)
        {
            var connection = createConnection();
            try
            {
                await connection.OpenAsync(cancellationToken);
                return connection;
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        private static DbCommand CreateCommand(DbConnection connection, CompiledSql query)
        {
            var command = connection.CreateCommand();
            command.CommandText = query.Sql;
            foreach (var (name, value) in query.Parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
            return command;
        }
    }
}
