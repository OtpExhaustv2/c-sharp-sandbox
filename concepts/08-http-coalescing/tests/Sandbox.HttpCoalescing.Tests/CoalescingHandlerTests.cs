using System.Net;
using System.Text;

namespace Sandbox.HttpCoalescing.Tests
{
    [TestClass]
    public class CoalescingHandlerTests
    {
        private readonly GatedServer _server = new();
        private readonly HttpClient _client;

        public CoalescingHandlerTests()
            => _client = new HttpClient(new CoalescingHandler(_server)) { BaseAddress = new Uri("http://api.test") };

        [TestMethod]
        public async Task ConcurrentGets_AreSentOnce_AndEachCallerOwnsItsResponse()
        {
            var calls = Enumerable.Range(0, 5).Select(_ => _client.GetAsync("/products/1")).ToArray();
            _server.Open();
            var responses = await Task.WhenAll(calls);

            Assert.HasCount(1, _server.Received);
            responses[0].Dispose(); // must not affect the others
            foreach (var response in responses.Skip(1))
            {
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.AreEqual("\"v1\"", response.Headers.ETag?.Tag);
                Assert.AreEqual("text/plain", response.Content.Headers.ContentType?.MediaType);
                Assert.AreEqual("answer 1", await response.Content.ReadAsStringAsync());
            }
        }

        [TestMethod]
        public async Task GetAfterTheFirstOneCompleted_IsSentAgain()
        {
            _server.Open();
            await _client.GetAsync("/products/1");
            await _client.GetAsync("/products/1");

            Assert.HasCount(2, _server.Received);
        }

        [TestMethod]
        [DataRow("Authorization", "Bearer alice", "Bearer bob")]
        [DataRow("Accept-Language", "fr", "en")]
        [DataRow("X-Tenant", "1", "2")] // a header the handler has never heard of
        public async Task DifferentHeaderValue_IsNotShared(string header, string first, string second)
            => Assert.AreEqual(2, await CountSent(Get(header, first), Get(header, second)));

        [TestMethod]
        public async Task TracingHeaders_DoNotPreventSharing()
            => Assert.AreEqual(1, await CountSent(Get("X-Request-Id", "1"), Get("X-Request-Id", "2")));

        [TestMethod]
        public async Task DifferentUrl_IsNotShared()
            => Assert.AreEqual(2, await CountSent(
                new HttpRequestMessage(HttpMethod.Get, "/products?page=1"),
                new HttpRequestMessage(HttpMethod.Get, "/products?page=2")));

        [TestMethod]
        [DataRow("POST")]
        [DataRow("PUT")]
        [DataRow("DELETE")]
        public async Task Writes_AreNeverSharedByDefault(string method)
            => Assert.AreEqual(2, await CountSent(
                Json(new HttpMethod(method), """{"a":1}"""), Json(new HttpMethod(method), """{"a":1}""")));

        [TestMethod]
        public async Task OptedInPosts_ShareWhenTheirJsonIsTheSameData()
        {
            var sent = await CountSent(
                Json(HttpMethod.Post, """{ "field": "price", "value": 1 }""").WithCoalescing(),
                Json(HttpMethod.Post, """{"value":1,"field":"pr\u0069ce"}""").WithCoalescing());

            Assert.AreEqual(1, sent);
            Assert.AreEqual("""{ "field": "price", "value": 1 }""", _server.Received.Single().Body);
        }

        [TestMethod]
        [DataRow("""{"a":1}""", """{"a":2}""")]
        [DataRow("""[1,2]""", """[2,1]""")]
        [DataRow("""{"a":1}""", """{"a":"1"}""")]
        [DataRow("""{"a":1,"a":2}""", """{"a":2,"a":1}""")]
        [DataRow("not json", "not  json")]
        public async Task OptedInPosts_WithDifferentBodies_AreNotShared(string first, string second)
            => Assert.AreEqual(2, await CountSent(
                Json(HttpMethod.Post, first).WithCoalescing(), Json(HttpMethod.Post, second).WithCoalescing()));

        [TestMethod]
        public async Task QueryMethod_IsSharedWithoutOptIn()
            => Assert.AreEqual(1, await CountSent(
                Json(HttpMethod.Query, """{"a":1}"""), Json(HttpMethod.Query, """{"a":1}""")));

        [TestMethod]
        public async Task GetOptedOut_IsNotShared()
            => Assert.AreEqual(2, await CountSent(
                new HttpRequestMessage(HttpMethod.Get, "/file").WithCoalescing(false),
                new HttpRequestMessage(HttpMethod.Get, "/file").WithCoalescing(false)));

        [TestMethod]
        public async Task FirstCallerLeavingAndDisposingItsRequest_DoesNotAffectTheOthers()
        {
            using var leaving = new CancellationTokenSource();
            var request = Json(HttpMethod.Post, """{"a":1}""").WithCoalescing();
            var leaver = _client.SendAsync(request, leaving.Token);
            var stayer = _client.SendAsync(Json(HttpMethod.Post, """{"a":1}""").WithCoalescing());

            leaving.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => leaver);
            request.Dispose();
            Assert.IsFalse(_server.Received.Single().Aborted.IsCancellationRequested);

            _server.Open();
            Assert.AreEqual("answer 1", await (await stayer).Content.ReadAsStringAsync());
        }

        [TestMethod]
        public async Task LastCallerLeaving_AbortsTheHttpCall_AndTheNextCallerStartsANewOne()
        {
            using var leaving = new CancellationTokenSource();
            var calls = Enumerable.Range(0, 3).Select(_ => _client.GetAsync("/products/1", leaving.Token)).ToArray();

            leaving.Cancel();
            foreach (var call in calls)
                await Assert.ThrowsAsync<OperationCanceledException>(() => call);
            Assert.IsTrue(_server.Received.Single().Aborted.IsCancellationRequested);

            _server.Open();
            using var next = await _client.GetAsync("/products/1");
            Assert.AreEqual(HttpStatusCode.OK, next.StatusCode);
            Assert.HasCount(2, _server.Received);
        }

        [TestMethod]
        public async Task ReadAfterWrite_DoesNotJoinAReadStartedBefore()
        {
            var before = _client.GetAsync("/products/1");
            _server.LetThrough(HttpMethod.Put);
            await _client.PutAsync("/products/1", new StringContent("new value"));
            var after = _client.GetAsync("/products/1");
            _server.Open();
            await Task.WhenAll(before, after);

            Assert.AreEqual(2, _server.Received.Count(r => r.Method == HttpMethod.Get));
        }

        [TestMethod]
        public async Task Failure_ReachesEveryCaller_AndIsNotRemembered()
        {
            _server.Fail = true;
            var calls = Enumerable.Range(0, 3).Select(_ => _client.GetAsync("/products/1")).ToArray();
            _server.Open();
            foreach (var call in calls)
                await Assert.ThrowsAsync<HttpRequestException>(() => call);
            Assert.HasCount(1, _server.Received);

            _server.Fail = false;
            using var retry = await _client.GetAsync("/products/1");
            Assert.AreEqual(HttpStatusCode.OK, retry.StatusCode);
        }

        [TestMethod]
        public async Task HungCall_TimesOutLikeHttpClient_AndTheNextCallerSendsAgain()
        {
            using var client = new HttpClient(new CoalescingHandler(_server, TimeSpan.FromMilliseconds(100)))
            {
                BaseAddress = _client.BaseAddress,
            };

            var calls = Enumerable.Range(0, 3).Select(_ => client.GetAsync("/products/1")).ToArray();
            foreach (var call in calls)
            {
                var exception = await Assert.ThrowsAsync<TaskCanceledException>(() => call);
                Assert.IsInstanceOfType<TimeoutException>(exception.InnerException);
            }
            Assert.HasCount(1, _server.Received);

            _server.Open();
            using var next = await client.GetAsync("/products/1");
            Assert.AreEqual(HttpStatusCode.OK, next.StatusCode);
        }

        private async Task<int> CountSent(params HttpRequestMessage[] requests)
        {
            var calls = requests.Select(request => _client.SendAsync(request)).ToArray();
            _server.Open();
            await Task.WhenAll(calls);
            return _server.Received.Count;
        }

        private static HttpRequestMessage Get(string header, string value)
            => new(HttpMethod.Get, "/products/1") { Headers = { { header, value } } };

        private static HttpRequestMessage Json(HttpMethod method, string body)
            => new(method, "/products/search") { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        /// <summary>Stands in for the network: records what is sent and answers once opened.</summary>
        private sealed class GatedServer : HttpMessageHandler
        {
            private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly List<ReceivedRequest> _received = [];
            private HttpMethod? _ungated;

            public bool Fail { get; set; }

            public IReadOnlyList<ReceivedRequest> Received
            {
                get { lock (_received) return [.. _received]; }
            }

            public void Open() => _gate.TrySetResult();

            public void LetThrough(HttpMethod method) => _ungated = method;

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                int number;
                lock (_received)
                {
                    _received.Add(new ReceivedRequest(request.Method, body, cancellationToken));
                    number = _received.Count;
                }

                if (request.Method != _ungated)
                    await _gate.Task.WaitAsync(cancellationToken);
                if (Fail)
                    throw new HttpRequestException("connection refused");

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"answer {number}"),
                    Headers = { ETag = new("\"v1\"") },
                };
            }
        }

        private sealed record ReceivedRequest(HttpMethod Method, string? Body, CancellationToken Aborted);
    }
}
