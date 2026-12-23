using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Sandbox.Batching.Demo
{
    using Load = Func<int, CancellationToken, Task<Product?>>;

    /// <summary>
    /// Runs the same loads without batching and with each strategy, and shows what they cost in
    /// queries and in waiting time.
    /// </summary>
    public static class BatchingExamples
    {
        private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(2);

        // Each scenario gets a new loader, as if the application had just started.
        private static readonly (string Name, Func<ProductDatabase, Load> Create)[] Strategies =
        [
            ("no batching", db => db.GetByIdAsync),
            ("window of 2 ms", db => new WindowBatchLoader<int, Product>(db.GetByIdsAsync, Window).LoadAsync),
            ("while busy, 20 ms at most", db => new WhileBusyBatchLoader<int, Product>(db.GetByIdsAsync).LoadAsync),
            ("while busy, no maximum", db => new WhileBusyBatchLoader<int, Product>(db.GetByIdsAsync, TimeSpan.FromHours(1)).LoadAsync),
        ];

        public static async Task Run()
        {
            using var db = new ProductDatabase();
            await WarmUp(db);

            Console.WriteLine($"One query: {ProductDatabase.QueryDuration.TotalMilliseconds} ms (simulated), " +
                              $"at most {ProductDatabase.Connections} at once. Times are per load, in ms.");

            await Compare(db, "A lone call: 30 loads, one after the other", OneAfterTheOther);
            await Compare(db, "One request: an order of 50 lines about 40 distinct products", OneOrder);
            await Compare(db, "Many requests, quiet: about 100 loads/s", load => Traffic(load, perSecond: 100));
            await Compare(db, "Many requests, busy: about 1,000 loads/s", load => Traffic(load, perSecond: 1_000));
            await Compare(db, "Many requests, more than 10 connections can take: about 2,000 loads/s",
                load => Traffic(load, perSecond: 2_000));

            await Compare(db, $"100 loads arriving during one slow query of {ProductDatabase.SlowQueryDuration.TotalMilliseconds} ms",
                DuringASlowQuery);

            await Compare(db, "Over real HTTP: 200 users, 10 GET /products/{id} each", OverHttp);

            Console.WriteLine("\nCallers leaving the page");
            await Leave(db, leavers: 4);
            await Leave(db, leavers: 5);
        }

        private static async Task<double[]> OneAfterTheOther(Load load)
        {
            var times = new List<double>();
            for (var id = 1; id <= 30; id++)
                times.Add(await Time(load, id));
            return [.. times];
        }

        // The N+1 problem: each line asks for its own product, unaware of the others.
        private static Task<double[]> OneOrder(Load load)
            => Task.WhenAll(Enumerable.Range(0, 50).Select(line => Time(load, 1 + line % 40)));

        // Loads arrive at random moments, whether or not the previous ones are done, as HTTP
        // requests from independent users do.
        private static async Task<double[]> Traffic(Load load, int perSecond)
        {
            var random = new Random(42); // the same arrivals for every strategy
            var duration = TimeSpan.FromSeconds(1.5);
            var loads = new List<Task<double>>();
            var clock = Stopwatch.StartNew();

            for (var next = TimeSpan.Zero; next < duration;
                 next += TimeSpan.FromSeconds(-Math.Log(1 - random.NextDouble()) / perSecond))
            {
                while (clock.Elapsed < next)
                    await Task.Delay(1);
                loads.Add(Time(load, random.Next(1, ProductDatabase.ProductCount + 1)));
            }
            return await Task.WhenAll(loads);
        }

        // Times the others only: the slow load is slow whatever the strategy.
        private static async Task<double[]> DuringASlowQuery(Load load)
        {
            var slow = Time(load, ProductDatabase.SlowId);
            await Task.Delay(20); // it has left, alone
            var others = new List<Task<double>>();
            for (var id = 1; id <= 100; id++)
            {
                others.Add(Time(load, id));
                await Task.Delay(1);
            }
            var times = await Task.WhenAll(others);
            await slow;
            return times;
        }

        // A real API on a local port: one loader for the whole application, one call per request.
        private static async Task<double[]> OverHttp(Load load)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            await using var api = builder.Build();
            api.Urls.Add("http://127.0.0.1:0");
            api.MapGet("/products/{id:int}", async (int id, CancellationToken aborted) =>
                await load(id, aborted) is { } product ? Results.Ok(product) : Results.NotFound());
            api.MapGet("/warmup", async () => { await Task.Delay(50); return "ready"; });
            await api.StartAsync();

            using var client = new HttpClient { BaseAddress = new Uri(api.Urls.First()) };
            async Task<Product?> Get(int id, CancellationToken cancellationToken)
                => await client.GetFromJsonAsync<Product>($"/products/{id}", cancellationToken);
            await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => client.GetStringAsync("/warmup"))); // opens connections

            var times = await Task.WhenAll(Enumerable.Range(0, 200).Select(async user =>
            {
                var random = new Random(user);
                var own = new double[10];
                for (var i = 0; i < own.Length; i++)
                    own[i] = await Time(Get, random.Next(1, ProductDatabase.ProductCount + 1));
                return own;
            }));
            return [.. times.SelectMany(t => t)];
        }

        private static async Task Leave(ProductDatabase db, int leavers)
        {
            const int callers = 5;
            var (queries, cancelled) = (db.Queries, db.Cancelled);
            var loader = new WindowBatchLoader<int, Product>(db.GetByIdsAsync, Window);
            using var leaving = new CancellationTokenSource();

            var loads = Enumerable.Range(1, callers)
                .Select(id => loader.LoadAsync(id, id <= leavers ? leaving.Token : default))
                .ToArray();
            while (db.Queries == queries)
                await Task.Yield(); // until the batch has left
            leaving.Cancel();

            await Task.WhenAll(loads).ContinueWith(_ => { }, TaskScheduler.Default);
            await Task.Delay(50); // the cancellation reaches the query in the background
            Console.WriteLine($"  {leavers} of {callers} leave: {loads.Count(l => l.IsCompletedSuccessfully)} still served, " +
                              $"queries sent: {db.Queries - queries}, cancelled: {db.Cancelled - cancelled}");
        }

        private static async Task Compare(ProductDatabase db, string title, Func<Load, Task<double[]>> scenario)
        {
            Console.WriteLine($"\n{title}");
            Console.WriteLine($"  {"",-26} {"loads",6} {"queries",8} {"median",8} {"95%",8}");
            foreach (var (name, create) in Strategies)
            {
                var queries = db.Queries;
                var times = await scenario(create(db));
                queries = db.Queries - queries;

                Array.Sort(times);
                Console.WriteLine($"  {name,-26} {times.Length,6} {queries,8} " +
                                  $"{times[times.Length / 2],8:F1} {times[times.Length * 95 / 100],8:F1}");
            }
        }

        private static async Task<double> Time(Load load, int id)
        {
            var start = Stopwatch.GetTimestamp();
            var product = await load(id, CancellationToken.None);
            if (product?.Id != id)
                throw new InvalidOperationException($"Asked for product {id}, got {product}.");
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        // Compiles the code paths first, so that the first strategy measured does not pay for it.
        private static async Task WarmUp(ProductDatabase db)
        {
            foreach (var (_, create) in Strategies)
                await OneOrder(create(db));
        }
    }
}
