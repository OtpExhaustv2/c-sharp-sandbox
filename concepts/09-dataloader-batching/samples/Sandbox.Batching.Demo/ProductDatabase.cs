using Microsoft.Data.Sqlite;

namespace Sandbox.Batching.Demo
{
    public sealed record Product(int Id, string Name);

    /// <summary>
    /// In-memory SQLite dressed up as a remote server: each query takes a few milliseconds and
    /// holds one of a limited number of connections, which is what makes query counts matter.
    /// </summary>
    public sealed class ProductDatabase : IDisposable
    {
        public const int ProductCount = 1_000;
        public const int Connections = 10;
        public const int SlowId = ProductCount + 1; // any query containing it is slow
        public static readonly TimeSpan QueryDuration = TimeSpan.FromMilliseconds(8);
        public static readonly TimeSpan SlowQueryDuration = TimeSpan.FromMilliseconds(500);

        private const string ConnectionString = "Data Source=batching-demo;Mode=Memory;Cache=Shared";
        private readonly SqliteConnection _keepAlive = new(ConnectionString); // the data lives as long as it does
        private readonly SemaphoreSlim _pool = new(Connections);
        private int _queries;
        private int _cancelled;

        public int Queries => Volatile.Read(ref _queries);
        public int Cancelled => Volatile.Read(ref _cancelled);

        public ProductDatabase()
        {
            _keepAlive.Open();
            using var command = _keepAlive.CreateCommand();
            command.CommandText = $"""
                CREATE TABLE Products (Id INTEGER PRIMARY KEY, Name TEXT NOT NULL);
                WITH RECURSIVE Ids(Id) AS (SELECT 1 UNION ALL SELECT Id + 1 FROM Ids WHERE Id < {SlowId})
                INSERT INTO Products SELECT Id, 'Product ' || Id FROM Ids;
                """;
            command.ExecuteNonQuery();
        }

        /// <summary>The batch function: one query for all the ids.</summary>
        public async Task<IReadOnlyDictionary<int, Product>> GetByIdsAsync(
            IReadOnlyList<int> ids, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _queries);
            try
            {
                await _pool.WaitAsync(cancellationToken);
                try
                {
                    await Task.Delay(ids.Contains(SlowId) ? SlowQueryDuration : QueryDuration, cancellationToken);
                    return await QueryAsync(ids, cancellationToken);
                }
                finally
                {
                    _pool.Release();
                }
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelled);
                throw;
            }
        }

        /// <summary>What the code looks like without batching: one query per id.</summary>
        public async Task<Product?> GetByIdAsync(int id, CancellationToken cancellationToken)
            => (await GetByIdsAsync([id], cancellationToken)).GetValueOrDefault(id);

        private static async Task<IReadOnlyDictionary<int, Product>> QueryAsync(
            IReadOnlyList<int> ids, CancellationToken cancellationToken)
        {
            await using var connection = new SqliteConnection(ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"SELECT Id, Name FROM Products WHERE Id IN ({string.Join(", ", ids.Select((_, i) => $"@p{i}"))})";
            for (var i = 0; i < ids.Count; i++)
                command.Parameters.AddWithValue($"@p{i}", ids[i]);

            var products = new Dictionary<int, Product>(ids.Count);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                products.Add(reader.GetInt32(0), new Product(reader.GetInt32(0), reader.GetString(1)));
            return products;
        }

        public void Dispose()
        {
            _keepAlive.Dispose();
            _pool.Dispose();
        }
    }
}
