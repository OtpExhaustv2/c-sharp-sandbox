using System.Data;
using System.Data.Common;
using Sandbox.LinqToSql;

namespace Sandbox.ChangeTracking
{
    /// <summary>
    /// A business transaction: load entities, change them as plain objects, then
    /// <see cref="SaveChangesAsync"/> writes every pending change in one database transaction,
    /// all or nothing.
    ///
    /// The connection belongs to the caller. It is opened on first use if needed and never
    /// closed here. A unit of work is meant to be short-lived and is not thread-safe.
    /// </summary>
    public sealed class UnitOfWork
    {
        private readonly DbConnection _connection;
        private readonly Model _model;
        private readonly CommandBuilder _commands;

        public UnitOfWork(DbConnection connection, Model model, SqlDialect dialect)
        {
            _connection = connection;
            _model = model;
            _commands = new CommandBuilder(dialect);
            ChangeTracker = new ChangeTracker(model);
        }

        public ChangeTracker ChangeTracker { get; }

        /// <summary>Registers a new entity; it is inserted on the next save.</summary>
        public void Add<T>(T entity) where T : class => ChangeTracker.Add(entity);

        /// <summary>Starts tracking an entity known to exist in the database, as Unchanged.</summary>
        public void Attach<T>(T entity) where T : class => ChangeTracker.Attach(entity);

        /// <summary>Marks a tracked entity for deletion on the next save.</summary>
        public void Remove<T>(T entity) where T : class => ChangeTracker.Remove(entity);

        /// <summary>
        /// Returns the entity with this key. A tracked instance is returned as is, without
        /// touching the database; otherwise the row is loaded and tracked as Unchanged.
        /// </summary>
        public async Task<T?> FindAsync<T>(object key, CancellationToken cancellationToken = default) where T : class
        {
            if (ChangeTracker.Find<T>(key) is { } tracked)
                return ChangeTracker.StateOf(tracked) == EntityState.Deleted ? null : tracked;

            var map = _model.MapOf<T>();
            var query = _commands.SelectByKey(map, ChangeTracker.NormalizeKey(map, key));
            var rows = await QueryAsync<T>(query, cancellationToken);
            return rows.Count == 0 ? null : rows[0];
        }

        /// <summary>
        /// Runs a SELECT (for instance one built with concept 03's <c>SqlQuery...ToSql()</c>) and
        /// returns tracked entities. A row whose key is already tracked yields the existing
        /// instance, pending changes included, rather than a second copy; a row pending deletion
        /// is left out.
        /// </summary>
        public async Task<IReadOnlyList<T>> QueryAsync<T>(CompiledSql query, CancellationToken cancellationToken = default)
            where T : class
        {
            var map = _model.MapOf<T>();
            await EnsureOpenAsync(cancellationToken);

            IReadOnlyList<IReadOnlyDictionary<string, object?>> rows;
            await using (var command = CreateCommand(query, transaction: null))
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
                rows = await RowMaterializer.MaterializeAsync(reader, cancellationToken);

            var entities = new List<T>(rows.Count);
            foreach (var row in rows)
            {
                var key = ChangeTracker.NormalizeKey(map, map.ReadColumn(row, map.Key)!);
                if (ChangeTracker.Find<T>(key) is { } tracked)
                {
                    // Pending changes win over what the database still says, deletions included.
                    if (ChangeTracker.StateOf(tracked) != EntityState.Deleted)
                        entities.Add(tracked);
                    continue;
                }

                var entity = (T)map.Materialize(row);
                ChangeTracker.Attach(entity);
                entities.Add(entity);
            }

            return entities;
        }

        /// <summary>The commands the next save would run, in order, without running them.</summary>
        public IReadOnlyList<CompiledSql> PreviewCommands()
        {
            ChangeTracker.DetectChanges();
            return PendingEntries().Select(e => _commands.Build(e)!).ToArray();
        }

        /// <summary>
        /// Detects changes, then writes them inside one transaction: inserts, then updates, then
        /// deletes. If anything fails the transaction is rolled back and the tracker is left
        /// exactly as it was, so the save can be retried once the cause is fixed.
        /// </summary>
        /// <returns>The number of commands executed.</returns>
        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            ChangeTracker.DetectChanges();
            var pending = PendingEntries();
            if (pending.Count == 0)
                return 0;

            await EnsureOpenAsync(cancellationToken);
            var generatedKeys = new Dictionary<EntityEntry, object>();

            await using (var transaction = await _connection.BeginTransactionAsync(cancellationToken))
            {
                try
                {
                    foreach (var entry in pending)
                    {
                        await using var command = CreateCommand(_commands.Build(entry)!, transaction);

                        if (entry.State == EntityState.Added && entry.Map.KeyIsGenerated)
                        {
                            generatedKeys[entry] = await command.ExecuteScalarAsync(cancellationToken)
                                                   ?? throw new InvalidOperationException(
                                                       $"The INSERT into {entry.Map.Table} did not return a generated key.");
                            continue;
                        }

                        var affected = await command.ExecuteNonQueryAsync(cancellationToken);
                        if (entry.State != EntityState.Added && affected != 1)
                            throw new ConcurrencyException(entry, affected);
                    }

                    await transaction.CommitAsync(cancellationToken);
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
            }

            // Only now that the database has accepted everything do entities and tracker move on:
            // generated keys are assigned, snapshots refreshed, deleted entities forgotten.
            ChangeTracker.AcceptChanges(pending, generatedKeys);
            return pending.Count;
        }

        private List<EntityEntry> PendingEntries()
        {
            static int Order(EntityState state) => state switch
            {
                EntityState.Added => 0,
                EntityState.Modified => 1,
                _ => 2,
            };

            return ChangeTracker.Entries
                .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .OrderBy(e => Order(e.State)) // stable: tracking order is kept within a group
                .ToList();
        }

        private DbCommand CreateCommand(CompiledSql sql, DbTransaction? transaction)
        {
            var command = _connection.CreateCommand();
            command.CommandText = sql.Sql;
            command.Transaction = transaction;

            foreach (var (name, value) in sql.Parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }

            return command;
        }

        private async Task EnsureOpenAsync(CancellationToken cancellationToken)
        {
            if (_connection.State != ConnectionState.Open)
                await _connection.OpenAsync(cancellationToken);
        }
    }
}
