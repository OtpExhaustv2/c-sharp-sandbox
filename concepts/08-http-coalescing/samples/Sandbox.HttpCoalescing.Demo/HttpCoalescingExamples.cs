using System.Net.Http.Json;
using System.Text;

namespace Sandbox.HttpCoalescing.Demo
{
    /// <summary>
    /// Fires concurrent HTTP calls at a real local API and shows, for each scenario, how many
    /// calls were made, how many reached the API, and how many SQL queries they cost.
    /// </summary>
    public static class HttpCoalescingExamples
    {
        private const string CheapTools =
            """{ "and": [ { "field": "category", "op": "eq", "value": "Tools" }, { "field": "price", "op": "lt", "value": 50 } ] }""";

        // Same JSON data as CheapTools: other property order, other whitespace.
        private const string CheapToolsRespelled =
            """{"and":[{"value":"Tools","op":"eq","field":"category"},{"op":"lt","value":50,"field":"price"}]}""";

        // Different JSON, same meaning: the conditions are swapped and 50 is written 50.0.
        private const string CheapToolsReordered =
            """{ "and": [ { "field": "price", "op": "lt", "value": 50.0 }, { "field": "category", "op": "eq", "value": "Tools" } ] }""";

        public static async Task Run()
        {
            await using var api = await ProductsApi.StartAsync();
            using var plain = new HttpClient { BaseAddress = api.BaseAddress };
            using var coalescing = new HttpClient(new CoalescingHandler(new SocketsHttpHandler()))
            {
                BaseAddress = api.BaseAddress,
            };

            Console.WriteLine($"{"",-62} {"calls",6} {"HTTP",6} {"SQL",6}");

            Section("GET");
            await Measure(api, "10 x GET, plain clients (the server coalesces the SQL)",
                10, _ => plain.GetAsync("/products/1"));
            await Measure(api, "10 x GET, coalescing client",
                10, _ => coalescing.GetAsync("/products/1"));
            await Measure(api, "5 x GET for Alice + 5 for Bob: never shared between users",
                10, i => coalescing.SendAsync(GetAs(i < 5 ? "alice" : "bob", "/products/1")));

            Section("POST with a filter in the body");
            await Measure(api, "10 x same search, not marked as a read",
                10, _ => coalescing.SendAsync(Search(HttpMethod.Post, CheapTools)));
            Console.WriteLine($"      {api.Sql.Last}");
            Console.WriteLine($"      [{string.Join(", ", api.Sql.Last!.Parameters.Select(p => $"{p.Key}={p.Value}"))}]");
            await Measure(api, "10 x same search, WithCoalescing(), two JSON spellings",
                10, i => coalescing.SendAsync(
                    Search(HttpMethod.Post, i % 2 == 0 ? CheapTools : CheapToolsRespelled).WithCoalescing()));
            await Measure(api, "10 x same search, conditions swapped in half of them",
                10, i => coalescing.SendAsync(
                    Search(HttpMethod.Post, i % 2 == 0 ? CheapTools : CheapToolsReordered).WithCoalescing()));
            await Measure(api, "10 x QUERY (RFC 10008): a read by definition, no opt-in",
                10, _ => coalescing.SendAsync(Search(HttpMethod.Query, CheapTools)));
            await Measure(api, "3 x POST that creates a product: never merged",
                3, _ => coalescing.PostAsJsonAsync("/products", new NewProduct("Nail", "Hardware", 0.05m)));

            Section("Callers leaving the page");
            await SomeCallersLeave(api, coalescing);
            await EveryCallerLeaves(api, "coalescing client", Repeat(5, () => coalescing));
            await EveryCallerLeaves(api, "plain clients, e.g. 5 browsers", Repeat(5, () => plain));

            Section("Reading after a write");
            await ReadAfterWrite(coalescing);
        }

        private static async Task SomeCallersLeave(ProductsApi api, HttpClient client)
        {
            using var leaving = new CancellationTokenSource();
            var cancelledBefore = api.Sql.Cancelled;

            // The very first caller, the one that started the call, is among those leaving.
            var leavers = Repeat(4, () => client.GetAsync("/products/1", leaving.Token));
            var stayer = client.GetAsync("/products/1");
            await Task.Delay(100);
            leaving.Cancel();

            var left = await CountCancelled(leavers);
            using var response = await stayer;
            Console.WriteLine($"  4 of 5 callers leave: {left} cancelled, the 5th gets {(int)response.StatusCode}, " +
                              $"SQL queries cancelled: {api.Sql.Cancelled - cancelledBefore}");
        }

        private static async Task EveryCallerLeaves(ProductsApi api, string label, HttpClient[] clients)
        {
            using var leaving = new CancellationTokenSource();
            var (startedBefore, cancelledBefore) = (api.Sql.Started, api.Sql.Cancelled);

            var calls = clients.Select(client => client.GetAsync("/products/1", leaving.Token)).ToArray();
            await Task.Delay(100);
            leaving.Cancel();
            var left = await CountCancelled(calls);
            await Task.Delay(100); // the server learns about it through the closed connections

            Console.WriteLine($"  all 5 leave ({label}): {left} cancelled, " +
                              $"SQL queries started: {api.Sql.Started - startedBefore}, " +
                              $"cancelled: {api.Sql.Cancelled - cancelledBefore}");
        }

        private static async Task ReadAfterWrite(HttpClient client)
        {
            const string wrenches = """{ "field": "name", "op": "startsWith", "value": "Wrench" }""";
            async Task<int> CountWrenches()
            {
                using var response = await client.SendAsync(Search(HttpMethod.Query, wrenches));
                return (await response.Content.ReadFromJsonAsync<object[]>())!.Length;
            }

            var before = CountWrenches();
            await Task.Delay(100);
            using (await client.PostAsJsonAsync("/products", new NewProduct("Wrench", "Tools", 15m))) { }
            var after = CountWrenches(); // the first search is still running, but must not be joined

            Console.WriteLine($"  search started before the write: {await before} row(s), after it: {await after} row(s)");
        }

        private static async Task Measure(
            ProductsApi api, string label, int count, Func<int, Task<HttpResponseMessage>> send)
        {
            var (httpBefore, sqlBefore) = (api.HttpRequests, api.Sql.Started);

            foreach (var response in await Task.WhenAll(Repeat(count, send)))
                using (response)
                    response.EnsureSuccessStatusCode();

            Console.WriteLine($"  {label,-60} {count,6} {api.HttpRequests - httpBefore,6} {api.Sql.Started - sqlBefore,6}");
        }

        private static async Task<int> CountCancelled(IEnumerable<Task> calls)
        {
            var cancelled = 0;
            foreach (var call in calls)
            {
                try { await call; }
                catch (OperationCanceledException) { cancelled++; }
            }
            return cancelled;
        }

        private static HttpRequestMessage GetAs(string user, string path)
            => new(HttpMethod.Get, path) { Headers = { { "Authorization", $"Bearer {user}" } } };

        private static HttpRequestMessage Search(HttpMethod method, string filter)
            => new(method, "/products/search") { Content = new StringContent(filter, Encoding.UTF8, "application/json") };

        private static T[] Repeat<T>(int count, Func<T> create) => Repeat(count, _ => create());

        private static T[] Repeat<T>(int count, Func<int, T> create)
            => Enumerable.Range(0, count).Select(create).ToArray();

        private static void Section(string title) => Console.WriteLine($"\n{title}");
    }
}
