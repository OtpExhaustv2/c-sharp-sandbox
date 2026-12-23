using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Sandbox.HttpCoalescing.Filtering;
using Sandbox.LinqToSql;
using Sandbox.RequestCoalescing;

namespace Sandbox.HttpCoalescing.Demo
{
    public sealed record NewProduct(string Name, string Category, decimal Price);

    /// <summary>
    /// A products API listening on a random local port, backed by in-memory SQLite. It counts
    /// the HTTP requests it receives and the SQL queries it runs.
    /// </summary>
    public sealed class ProductsApi : IAsyncDisposable
    {
        private const string ConnectionString = "Data Source=http-coalescing-demo;Mode=Memory;Cache=Shared";

        // What clients may filter on. Everything else in the body is refused with a 400.
        private static readonly FilterSchema Schema = new FilterSchema("Products", keyColumn: "Id")
            .Field("id", "Id", FieldType.Integer)
            .Field("name", "Name", FieldType.Text)
            .Field("category", "Category", FieldType.Text)
            .Field("price", "Price", FieldType.Number);

        private readonly SqliteConnection _keepAlive; // the database lives as long as one connection
        private readonly WebApplication _app;
        private int _httpRequests;

        public Uri BaseAddress => new(_app.Urls.First());
        public int HttpRequests => Volatile.Read(ref _httpRequests);
        public SlowExecutor Sql { get; }

        private ProductsApi(SqliteConnection keepAlive)
        {
            _keepAlive = keepAlive;
            Sql = new SlowExecutor(new AdoNetExecutor(() => new SqliteConnection(ConnectionString)));

            // The one line that coalesces on the server: same SQL + same parameters = one query,
            // whichever client, user or endpoint asked for it.
            var executor = new CoalescingExecutor(Sql);

            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            _app = builder.Build();
            _app.Urls.Add("http://127.0.0.1:0");

            _app.Use((context, next) =>
            {
                Interlocked.Increment(ref _httpRequests);
                return next(context);
            });

            // The CancellationToken is HttpContext.RequestAborted: it fires when the client leaves.
            _app.MapGet("/products/{id:long}", async (long id, CancellationToken aborted) =>
            {
                var query = SqlQuery.From("Products").Where(row => (long)row["Id"] == id).ToSql();
                var rows = await executor.ExecuteAsync(query, aborted);
                return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
            });

            _app.MapMethods("/products/search", ["POST", "QUERY"], async (JsonElement filter, CancellationToken aborted) =>
            {
                try
                {
                    return Results.Ok(await executor.ExecuteAsync(FilterSqlTranslator.ToSql(filter, Schema), aborted));
                }
                catch (FilterException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }
            });

            _app.MapPost("/products", async (NewProduct product) =>
            {
                await InsertAsync(product);
                executor.ForgetInFlight(); // later reads must see this row
                return Results.StatusCode(StatusCodes.Status201Created);
            });
        }

        public static async Task<ProductsApi> StartAsync()
        {
            var keepAlive = new SqliteConnection(ConnectionString);
            await keepAlive.OpenAsync();
            await using (var command = keepAlive.CreateCommand())
            {
                command.CommandText = """
                    CREATE TABLE Products (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        Name TEXT NOT NULL,
                        Category TEXT NOT NULL,
                        Price REAL NOT NULL
                    );
                    INSERT INTO Products (Name, Category, Price) VALUES
                        ('Hammer', 'Tools', 25.5), ('Saw', 'Tools', 60), ('Screwdriver', 'Tools', 8),
                        ('Bolt', 'Hardware', 0.2), ('Washer', 'Hardware', 0.1);
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var api = new ProductsApi(keepAlive);
            await api._app.StartAsync();
            return api;
        }

        private static async Task InsertAsync(NewProduct product)
        {
            await using var connection = new SqliteConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO Products (Name, Category, Price) VALUES (@name, @category, @price)";
            command.Parameters.AddWithValue("@name", product.Name);
            command.Parameters.AddWithValue("@category", product.Category);
            command.Parameters.AddWithValue("@price", product.Price);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            await _keepAlive.DisposeAsync();
        }
    }

    /// <summary>
    /// Counts queries and makes each one last a while. The rows are read first and the delay
    /// comes after, so a query returns the data as it was when it started.
    /// </summary>
    public sealed class SlowExecutor(ISqlExecutor inner) : ISqlExecutor
    {
        private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(400);
        private int _started;
        private int _cancelled;

        public int Started => Volatile.Read(ref _started);
        public int Cancelled => Volatile.Read(ref _cancelled);
        public CompiledSql? Last { get; private set; }

        public Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
            CompiledSql query, CancellationToken cancellationToken = default)
            => RunSlowlyAsync(query, inner.ExecuteAsync, cancellationToken);

        public Task<object?> ExecuteScalarAsync(CompiledSql query, CancellationToken cancellationToken = default)
            => RunSlowlyAsync(query, inner.ExecuteScalarAsync, cancellationToken);

        public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
            CompiledSql query, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var row in await ExecuteAsync(query, cancellationToken))
                yield return row;
        }

        private async Task<T> RunSlowlyAsync<T>(
            CompiledSql query, Func<CompiledSql, CancellationToken, Task<T>> run, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _started);
            Last = query;
            try
            {
                var result = await run(query, cancellationToken);
                await Task.Delay(Duration, cancellationToken);
                return result;
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelled);
                throw;
            }
        }
    }
}
