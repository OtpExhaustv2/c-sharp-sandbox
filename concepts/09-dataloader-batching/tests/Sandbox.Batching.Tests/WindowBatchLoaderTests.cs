using Microsoft.Extensions.Time.Testing;

namespace Sandbox.Batching.Tests
{
    [TestClass]
    public class WindowBatchLoaderTests
    {
        private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(2);
        private readonly GatedFetch _fetch = new();
        private readonly FakeTimeProvider _clock = new();
        private readonly WindowBatchLoader<int, string> _loader;

        public WindowBatchLoaderTests()
            => _loader = new(_fetch.FetchAsync, Window, new() { MaxBatchSize = 3, TimeProvider = _clock });

        [TestMethod]
        public async Task KeysAskedWithinTheWindow_LeaveTogether_WhenItCloses()
        {
            var first = _loader.LoadAsync(1);
            _clock.Advance(Window / 2);
            var second = _loader.LoadAsync(2);
            Assert.AreEqual(0, _fetch.Count);

            _clock.Advance(Window / 2); // counted from the first key, not from the last one
            var batch = await _fetch.NextAsync();
            batch.Complete();

            CollectionAssert.AreEqual(new[] { 1, 2 }, batch.Keys);
            Assert.AreEqual("v1", await first);
            Assert.AreEqual("v2", await second);
        }

        [TestMethod]
        public async Task FullBatch_LeavesWithoutWaiting_AndTheNextKeyGetsAFullWindow()
        {
            _ = _loader.LoadAsync(1);
            _clock.Advance(Window / 2);
            _ = _loader.LoadAsync(2);
            _ = _loader.LoadAsync(3);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, (await _fetch.NextAsync()).Keys);

            _ = _loader.LoadAsync(4);
            _clock.Advance(Window / 2); // the end of the first window, which no longer exists
            _ = _loader.LoadAsync(5);
            _clock.Advance(Window / 2);

            CollectionAssert.AreEqual(new[] { 4, 5 }, (await _fetch.NextAsync()).Keys);
        }

        [TestMethod]
        public async Task KeyAbandonedBeforeTheWindowCloses_IsNotFetched()
        {
            using var leaving = new CancellationTokenSource();
            var leaver = _loader.LoadAsync(1, leaving.Token);
            _ = _loader.LoadAsync(2);

            leaving.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => leaver);
            _clock.Advance(Window);

            CollectionAssert.AreEqual(new[] { 2 }, (await _fetch.NextAsync()).Keys);
        }

        [TestMethod]
        public async Task WindowAbandonedByEveryone_SendsNothing_AndTheNextKeyOpensANewOne()
        {
            using var leaving = new CancellationTokenSource();
            var leaver = _loader.LoadAsync(1, leaving.Token);
            _clock.Advance(Window / 2);
            leaving.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => leaver);

            _ = _loader.LoadAsync(2);
            _clock.Advance(Window / 2);
            _ = _loader.LoadAsync(3);
            _clock.Advance(Window / 2);

            CollectionAssert.AreEqual(new[] { 2, 3 }, (await _fetch.NextAsync()).Keys);
            Assert.AreEqual(1, _fetch.Count);
        }
    }
}
