using Microsoft.Extensions.Time.Testing;

namespace Sandbox.Batching.Tests
{
    [TestClass]
    public class WhileBusyBatchLoaderTests
    {
        private static readonly TimeSpan MaxWait = TimeSpan.FromMilliseconds(20);
        private readonly GatedFetch _fetch = new();
        private readonly FakeTimeProvider _clock = new();

        [TestMethod]
        public async Task FirstKeyLeavesAtOnce_ThenKeysQueueUntilTheBatchEnds()
        {
            var loader = Create();

            var first = loader.LoadAsync(1);
            var running = await _fetch.NextAsync();
            var queued = new[] { 2, 3, 4, 2 }.Select(key => loader.LoadAsync(key)).ToArray();
            CollectionAssert.AreEqual(new[] { 1 }, running.Keys);
            Assert.AreEqual(1, _fetch.Count);

            running.Complete();
            var next = await _fetch.NextAsync();
            next.Complete();

            CollectionAssert.AreEqual(new[] { 2, 3, 4 }, next.Keys);
            Assert.AreEqual("v1", await first);
            CollectionAssert.AreEqual(new[] { "v2", "v3", "v4", "v2" }, await Task.WhenAll(queued));
        }

        [TestMethod]
        public async Task SlowFetch_HoldsTheOthersNoLongerThanTheMaximumWait()
        {
            var loader = Create();
            var slow = loader.LoadAsync(1);
            await _fetch.NextAsync(); // still running at the end of the test

            var second = loader.LoadAsync(2);
            _clock.Advance(MaxWait / 2);
            var third = loader.LoadAsync(3);
            Assert.AreEqual(1, _fetch.Count);
            _clock.Advance(MaxWait / 2);

            var batch = await _fetch.NextAsync();
            batch.Complete();
            CollectionAssert.AreEqual(new[] { 2, 3 }, batch.Keys);
            Assert.AreEqual("v2", await second);
            Assert.AreEqual("v3", await third);
            Assert.IsFalse(slow.IsCompleted);
        }

        [TestMethod]
        public async Task FullBatch_LeavesEvenWhenBusy()
        {
            var loader = Create(new() { MaxBatchSize = 2 });
            _ = loader.LoadAsync(1);
            await _fetch.NextAsync();

            _ = loader.LoadAsync(2);
            _ = loader.LoadAsync(3);

            CollectionAssert.AreEqual(new[] { 2, 3 }, (await _fetch.NextAsync()).Keys);
        }

        [TestMethod]
        public async Task LongQueue_LeavesInOrder_InBatchesOfTheMaximumSize()
        {
            var loader = Create(new() { MaxBatchSize = 2, MaxParallelBatches = 1 });

            var loads = Enumerable.Range(1, 6).Select(key => loader.LoadAsync(key)).ToArray();
            foreach (var expected in new int[][] { [1], [2, 3], [4, 5], [6] })
            {
                var batch = await _fetch.NextAsync();
                CollectionAssert.AreEqual(expected, batch.Keys);
                batch.Complete();
            }
            await Task.WhenAll(loads);
        }

        [TestMethod]
        public async Task AbandonedFetch_NoLongerHoldsTheOthers()
        {
            var loader = Create();
            using var leaving = new CancellationTokenSource();

            var leaver = loader.LoadAsync(1, leaving.Token);
            await _fetch.NextAsync(); // ignores its token and never ends
            var queued = loader.LoadAsync(2);
            leaving.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => leaver);

            (await _fetch.NextAsync()).Complete();
            Assert.AreEqual("v2", await queued);
        }

        private WhileBusyBatchLoader<int, string> Create(BatchOptions<int>? options = null)
            => new(_fetch.FetchAsync, MaxWait, (options ?? new()) with { TimeProvider = _clock });
    }
}
