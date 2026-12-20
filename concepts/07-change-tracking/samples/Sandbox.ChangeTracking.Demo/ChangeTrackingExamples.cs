using Microsoft.Data.Sqlite;
using Sandbox.LinqToSql;

namespace Sandbox.ChangeTracking.Demo
{
    /// <summary>A plain object: no base class, no interface, no change notification.</summary>
    public class Product
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public decimal Price { get; set; }
        public bool IsAvailable { get; set; }
    }

    /// <summary>
    /// Walks through a unit of work against an in-memory SQLite database: load, edit plain
    /// objects, look at what the tracker detected and the SQL it would run, save atomically,
    /// then watch a failing save roll back without losing the pending changes.
    /// </summary>
    public static class ChangeTrackingExamples
    {
        public static async Task Run()
        {
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            await ExecuteAsync(connection, """
                CREATE TABLE Products (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL UNIQUE,
                    Price TEXT NOT NULL,
                    IsAvailable INTEGER NOT NULL
                );
                INSERT INTO Products (Name, Price, IsAvailable) VALUES ('Bolt', '5.00', 1), ('Hammer', '25.50', 1), ('Old saw', '12.00', 0);
                """);

            var model = new ModelBuilder()
                .Entity<Product>("Products", p => p.Id, generatedKey: true)
                .Build();
            var unitOfWork = new UnitOfWork(connection, model, SqlDialect.Sqlite);

            Console.WriteLine("=== 1. Load: entities come back tracked as Unchanged ===");
            var bolt = (await unitOfWork.FindAsync<Product>(1))!;
            var unavailable = await unitOfWork.QueryAsync<Product>(
                SqlQuery.From("Products").Where(r => (bool)r["IsAvailable"] == false).ToSql());
            PrintTracker(unitOfWork);

            Console.WriteLine("\n=== 2. Identity map: the same row is the same object ===");
            var boltAgain = await unitOfWork.FindAsync<Product>(1);
            Console.WriteLine($"  ReferenceEquals(bolt, boltAgain) = {ReferenceEquals(bolt, boltAgain)}");

            Console.WriteLine("\n=== 3. Work with plain objects, then let the tracker find out ===");
            bolt.Price = 5.75m;
            bolt.Name = "Bolt M8";
            unitOfWork.Remove(unavailable[0]);
            var washer = new Product { Name = "Washer", Price = 0.10m, IsAvailable = true };
            unitOfWork.Add(washer);
            unitOfWork.ChangeTracker.DetectChanges();
            PrintTracker(unitOfWork);

            Console.WriteLine("\n=== 4. The commands a save would run (nothing executed yet) ===");
            foreach (var command in unitOfWork.PreviewCommands())
                PrintCommand(command);

            Console.WriteLine("\n=== 5. Save: one transaction, then everything is Unchanged again ===");
            var executed = await unitOfWork.SaveChangesAsync();
            Console.WriteLine($"  {executed} command(s) executed; washer.Id is now {washer.Id}");
            PrintTracker(unitOfWork);
            await PrintTableAsync(connection);

            Console.WriteLine("\n=== 6. A failing save rolls back everything and keeps the pending changes ===");
            bolt.Price = 6.00m;
            var duplicate = new Product { Name = "Hammer", Price = 1m }; // Name is UNIQUE
            unitOfWork.Add(duplicate);
            try
            {
                await unitOfWork.SaveChangesAsync();
            }
            catch (SqliteException exception)
            {
                Console.WriteLine($"  Save failed: {exception.Message}");
            }
            await PrintTableAsync(connection);
            PrintTracker(unitOfWork);

            Console.WriteLine("\n=== 7. Fix the cause and retry ===");
            duplicate.Name = "Mallet";
            Console.WriteLine($"  {await unitOfWork.SaveChangesAsync()} command(s) executed");
            await PrintTableAsync(connection);
        }

        private static void PrintTracker(UnitOfWork unitOfWork)
        {
            foreach (var entry in unitOfWork.ChangeTracker.Entries)
                Console.WriteLine("  " + entry);
        }

        private static void PrintCommand(CompiledSql command)
        {
            var parameters = string.Join(", ", command.Parameters.Select(p => $"{p.Key}={p.Value ?? "NULL"}"));
            Console.WriteLine($"  {command.Sql}\n      [{parameters}]");
        }

        private static async Task PrintTableAsync(SqliteConnection connection)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id, Name, Price, IsAvailable FROM Products ORDER BY Id";
            await using var reader = await command.ExecuteReaderAsync();
            Console.WriteLine("  Products table:");
            while (await reader.ReadAsync())
                Console.WriteLine($"    {reader.GetInt32(0)} | {reader.GetString(1),-8} | {reader.GetString(2),5} | {reader.GetBoolean(3)}");
        }

        private static async Task ExecuteAsync(SqliteConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }
}
