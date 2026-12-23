using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Sandbox.Batching.Tests
{
    /// <summary>
    /// The loader inside a real API (Kestrel on a local port), called over real connections. The
    /// fetch is gated, so the tests decide when "the database" answers.
    /// </summary>
    [TestClass]
    public class HttpTests
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
        private readonly GatedFetch _fetch = new();

        [TestMethod]
        public async Task RequestsFromDifferentClients_ShareAQuery_AndEachGetsItsOwnValue()
        {
            await using var api = await StartAsync(new() { MaxParallelBatches = 1 });
            using var alice = Client(api);
            using var bob = Client(api);

            var first = alice.GetAsync("/products/1");
            var running = await _fetch.NextAsync();
            var queued = new[] { alice.GetAsync("/products/2"), bob.GetAsync("/products/3"), bob.GetAsync("/products/-1") };
            await ReceivedAsync(api, 4);
            running.Complete();
            var batch = await _fetch.NextAsync();
            batch.Complete();

            CollectionAssert.AreEquivalent(new[] { 2, 3, -1 }, batch.Keys);
            Assert.AreEqual("v1", await BodyAsync(first));
            Assert.AreEqual("v2", await BodyAsync(queued[0]));
            Assert.AreEqual("v3", await BodyAsync(queued[1]));
            Assert.AreEqual(HttpStatusCode.NotFound, (await queued[2]).StatusCode);
        }

        [TestMethod]
        public async Task OneRequestLoadingManyKeys_WithAScopedLoader_SendsTwoQueries()
        {
            await using var api = await StartAsync(new());
            using var client = Client(api);

            var order = client.GetFromJsonAsync<string[]>("/orders/50");
            var first = await _fetch.NextAsync();
            first.Complete();
            var rest = await _fetch.NextAsync();
            rest.Complete();

            CollectionAssert.AreEqual(Enumerable.Range(1, 50).Select(id => $"v{id}").ToArray(), await order);
            Assert.HasCount(1, first.Keys);
            Assert.HasCount(49, rest.Keys);
        }

        [TestMethod]
        public async Task ClientDisconnecting_LeavesTheOthersServed_AndTheLastOneCancelsTheQuery()
        {
            await using var api = await StartAsync(new() { MaxParallelBatches = 1 });
            using var client = Client(api);
            using var firstLeaves = new CancellationTokenSource();
            using var lastLeaves = new CancellationTokenSource();

            // Two requests in one batch, behind a query that keeps the loader busy.
            _ = client.GetAsync("/products/1");
            var running = await _fetch.NextAsync();
            var first = client.GetAsync("/products/2", firstLeaves.Token);
            var last = client.GetAsync("/products/3", lastLeaves.Token);
            await ReceivedAsync(api, 3);
            running.Complete();
            var batch = await _fetch.NextAsync();
            Assert.HasCount(2, batch.Keys);

            firstLeaves.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => first);
            await AbortedAsync(api, 1); // the server has noticed
            Assert.IsFalse(batch.Stop.IsCancellationRequested);

            lastLeaves.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => last);
            await batch.WaitUntilStoppedAsync();
        }

        [TestMethod]
        public async Task ClientDisconnecting_DoesNotCostTheOthersTheirAnswer()
        {
            await using var api = await StartAsync(new());
            using var client = Client(api);
            using var leaving = new CancellationTokenSource();

            _ = client.GetAsync("/products/1");
            var running = await _fetch.NextAsync();
            var leaver = client.GetAsync("/products/2", leaving.Token);
            var stayer = client.GetAsync("/products/2"); // even for the same key
            await ReceivedAsync(api, 3);
            running.Complete();
            var batch = await _fetch.NextAsync();

            leaving.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => leaver);
            await AbortedAsync(api, 1);
            batch.Complete();

            Assert.AreEqual("v2", await BodyAsync(stayer));
        }

        [TestMethod]
        public async Task Overload_Gives503_ATimeout504_AndAFailedQuery500()
        {
            await using var api = await StartAsync(new()
            {
                MaxBatchSize = 1, MaxQueuedKeys = 1, MaxParallelBatches = 1, LoadTimeout = TimeSpan.FromSeconds(2),
            });
            using var client = Client(api);

            var stuck = client.GetAsync("/products/1");
            var running = await _fetch.NextAsync();
            var queued = client.GetAsync("/products/2");
            await ReceivedAsync(api, 2);

            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/products/3")).StatusCode);
            Assert.AreEqual(HttpStatusCode.GatewayTimeout, (await stuck).StatusCode);
            Assert.AreEqual(HttpStatusCode.GatewayTimeout, (await queued).StatusCode);

            // The API recovers by itself once the database does.
            running.Complete();
            var failing = client.GetAsync("/products/4");
            (await _fetch.NextAsync()).Fail(new InvalidOperationException("boom"));
            Assert.AreEqual(HttpStatusCode.InternalServerError, (await failing).StatusCode);

            var healthy = client.GetAsync("/products/5");
            (await _fetch.NextAsync()).Complete();
            Assert.AreEqual("v5", await BodyAsync(healthy));
        }

        /// <summary>What the API has seen so far, counted once the loader holds the key.</summary>
        private sealed class Seen
        {
            public int Received;
            public int Aborted;
        }

        private async Task<WebApplication> StartAsync(BatchOptions<int> options)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton<Seen>();
            // An hour rather than 20 ms: only the end of a query may release the queue here.
            builder.Services.AddKeyedSingleton("shared",
                (_, _) => new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync, TimeSpan.FromHours(1), options));
            builder.Services.AddScoped(
                _ => new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync, TimeSpan.FromHours(1), options));
            var api = builder.Build();

            api.MapGet("/products/{id:int}", async (
                int id, Seen seen, [FromKeyedServices("shared")] WhileBusyBatchLoader<int, string> products,
                CancellationToken aborted) =>
            {
                try
                {
                    var load = products.LoadAsync(id, aborted);
                    Interlocked.Increment(ref seen.Received);
                    return await load is { } product ? Results.Text(product) : Results.NotFound();
                }
                catch (BatchQueueFullException) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
                catch (TimeoutException) { return Results.StatusCode(StatusCodes.Status504GatewayTimeout); }
                catch (OperationCanceledException) when (aborted.IsCancellationRequested)
                {
                    Interlocked.Increment(ref seen.Aborted);
                    return Results.Empty;
                }
            });

            api.MapGet("/orders/{lines:int}", (
                int lines, WhileBusyBatchLoader<int, string> products, CancellationToken aborted) =>
                Task.WhenAll(Enumerable.Range(1, lines).Select(id => products.LoadAsync(id, aborted))));

            await api.StartAsync();
            return api;
        }

        private static HttpClient Client(WebApplication api)
            => new() { BaseAddress = new Uri(api.Urls.First()), Timeout = Patience };

        private static async Task<string> BodyAsync(Task<HttpResponseMessage> call)
        {
            using var response = await call;
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        private static Task ReceivedAsync(WebApplication api, int count)
            => UntilAsync(() => Volatile.Read(ref api.Services.GetRequiredService<Seen>().Received) >= count);

        private static Task AbortedAsync(WebApplication api, int count)
            => UntilAsync(() => Volatile.Read(ref api.Services.GetRequiredService<Seen>().Aborted) >= count);

        private static async Task UntilAsync(Func<bool> condition)
        {
            using var patience = new CancellationTokenSource(Patience);
            while (!condition())
                await Task.Delay(1, patience.Token);
        }
    }
}
