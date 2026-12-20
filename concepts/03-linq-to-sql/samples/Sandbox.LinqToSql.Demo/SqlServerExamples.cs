using Microsoft.Data.SqlClient;
using Sandbox.LinqToSql;

namespace Sandbox.LinqToSql.Demo
{
    public class SqlServerExamples
    {
        private const string Server = @"DESKTOP-424PEIH\SQLEXPRESS";
        private const string Database = "SandboxLinqSql";

        private static string MasterConnectionString =>
            $"Server={Server};Database=master;Trusted_Connection=True;Encrypt=False";
        private static string DbConnectionString =>
            $"Server={Server};Database={Database};Trusted_Connection=True;Encrypt=False";

        public static async Task Run()
        {
            try
            {
                await BootstrapAsync();
                await RunQueriesAsync();
            }
            catch (SqlException ex)
            {
                Console.WriteLine($"Could not reach SQL Server at {Server}: {ex.Message}");
                Console.WriteLine("Is the SQLEXPRESS instance running, with TCP/IP or named pipes enabled?");
            }
        }

        private static async Task RunQueriesAsync()
        {
            var executor = new SqlServerExecutor(DbConnectionString);

            Console.WriteLine("=== Price > 50, cheapest first ===");
            await PrintAsync(SqlQuery.From("Products")
                .Where(r => (decimal)r["Price"] > 50m)
                .OrderBy(r => r["Price"])
                .ToSql(), executor);

            Console.WriteLine("\n=== Name contains 'o', top 2 by price desc ===");
            await PrintAsync(SqlQuery.From("Products")
                .Where(r => ((string)r["Name"]).Contains("o"))
                .OrderByDescending(r => r["Price"])
                .Take(2)
                .ToSql(), executor);

            Console.WriteLine("\n=== Available tools, projected to Name + Price ===");
            await PrintAsync(SqlQuery.From("Products")
                .Where(r => (string)r["Category"] == "Tools" && (bool)r["IsAvailable"] == true)
                .Select(r => new { Name = r["Name"], Price = r["Price"] })
                .ToSql(), executor);

            Console.WriteLine("\n=== Streaming: all products, one row at a time ===");
            var allProducts = SqlQuery.From("Products").OrderBy(r => r["Id"]).ToSql();
            Console.WriteLine($"SQL: {allProducts.Sql}");
            var streamed = 0;
            await foreach (var row in executor.ExecuteStreamAsync(allProducts))
            {
                Console.WriteLine("  " + string.Join(", ", row.Select(kv => $"{kv.Key}={kv.Value}")));
                streamed++;
            }
            Console.WriteLine($"  (streamed {streamed} row(s))");

            Console.WriteLine("\n=== Context (DbContext-lite): execute directly from the query ===");
            var ctx = new SqlServerQueryContext(DbConnectionString);

            var availableTools = ctx.Query("Products")
                .Where(r => (string)r["Category"] == "Tools" && (bool)r["IsAvailable"] == true);

            var toolList = await availableTools.ToListAsync();
            Console.WriteLine($"ToListAsync: {toolList.Count} available tool(s)");

            var cheapest = await ctx.Query("Products").OrderBy(r => r["Price"]).FirstOrDefaultAsync();
            Console.WriteLine($"FirstOrDefaultAsync cheapest: {cheapest?["Name"]} ({cheapest?["Price"]})");

            var availableToolCount = await availableTools.CountAsync();
            Console.WriteLine($"CountAsync available tools: {availableToolCount}");

            var anyHardware = await ctx.Query("Products").Where(r => (string)r["Category"] == "Hardware").AnyAsync();
            Console.WriteLine($"AnyAsync hardware: {anyHardware}");

            Console.WriteLine("Streaming via context:");
            await foreach (var row in ctx.Query("Products").OrderByDescending(r => r["Price"]).AsAsyncEnumerable())
                Console.WriteLine($"  {row["Name"]} = {row["Price"]}");
        }

        private static async Task PrintAsync(CompiledSql query, SqlServerExecutor executor)
        {
            Console.WriteLine($"SQL: {query.Sql}");
            var rows = await executor.ExecuteAsync(query);
            foreach (var row in rows)
                Console.WriteLine("  " + string.Join(", ", row.Select(kv => $"{kv.Key}={kv.Value}")));
            Console.WriteLine($"  ({rows.Count} row(s))");
        }

        private static async Task BootstrapAsync()
        {
            await using (var master = new SqlConnection(MasterConnectionString))
            {
                await master.OpenAsync();
                await ExecuteNonQueryAsync(master, $"IF DB_ID('{Database}') IS NULL CREATE DATABASE [{Database}];");
            }

            await using var db = new SqlConnection(DbConnectionString);
            await db.OpenAsync();

            await ExecuteNonQueryAsync(db, """
                IF OBJECT_ID('dbo.Products', 'U') IS NULL
                CREATE TABLE [Products] (
                    [Id]            INT            NOT NULL PRIMARY KEY,
                    [Name]          NVARCHAR(100)  NOT NULL,
                    [Price]         DECIMAL(18,2)  NOT NULL,
                    [Category]      NVARCHAR(50)   NOT NULL,
                    [StockQuantity] INT            NOT NULL,
                    [IsAvailable]   BIT            NOT NULL
                );
                """);

            // Deterministic re-seed so repeated runs are idempotent.
            await ExecuteNonQueryAsync(db, "DELETE FROM [Products];");
            await ExecuteNonQueryAsync(db, """
                INSERT INTO [Products] ([Id],[Name],[Price],[Category],[StockQuantity],[IsAvailable]) VALUES
                    (1, N'Widget',   30.00, N'Tools',     12, 1),
                    (2, N'Sprocket', 10.00, N'Tools',      0, 0),
                    (3, N'Cog',      75.00, N'Tools',      5, 1),
                    (4, N'Bolt',      5.00, N'Hardware', 200, 1),
                    (5, N'Nut',       2.00, N'Hardware', 500, 1),
                    (6, N'Hammer',   55.00, N'Tools',      8, 1);
                """);

            Console.WriteLine($"Database [{Database}] ready with seeded [Products].\n");
        }

        private static async Task ExecuteNonQueryAsync(SqlConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }
}
