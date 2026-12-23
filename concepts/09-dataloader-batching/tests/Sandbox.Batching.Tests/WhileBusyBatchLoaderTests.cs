namespace Sandbox.Batching.Tests
{
    [TestClass]
    public class WhileBusyBatchLoaderTests
    {
        private readonly GatedFetch _fetch = new();

        [TestMethod]
        public async Task FirstKeyLeavesAtOnce_ThenKeysQueueUntilTheBatchEnds()
        {
            var loader = new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync);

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
        public async Task LongQueue_LeavesInOrder_InBatchesOfTheMaximumSize()
        {
            var loader = new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync, options: new() { MaxBatchSize = 2 });

            var loads = Enumerable.Range(1, 4).Select(key => loader.LoadAsync(key)).ToArray();
            foreach (var expected in new int[][] { [1], [2, 3], [4] })
            {
                var batch = await _fetch.NextAsync();
                CollectionAssert.AreEqual(expected, batch.Keys);
                batch.Complete();
            }
            await Task.WhenAll(loads);
        }

        [TestMethod]
        public async Task ParallelBatches_AreLimited()
        {
            var loader = new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync, maxParallelBatches: 2);

            _ = Enumerable.Range(1, 4).Select(key => loader.LoadAsync(key)).ToArray();
            var running = new[] { await _fetch.NextAsync(), await _fetch.NextAsync() };
            CollectionAssert.AreEquivalent(new[] { 1, 2 }, running.SelectMany(b => b.Keys).ToArray());
            Assert.AreEqual(2, _fetch.Count);

            running[0].Complete();
            CollectionAssert.AreEqual(new[] { 3, 4 }, (await _fetch.NextAsync()).Keys);
        }

        [TestMethod]
        public async Task FailedBatch_DoesNotBlockTheQueue()
        {
            var loader = new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync);

            var failing = loader.LoadAsync(1);
            var running = await _fetch.NextAsync();
            var queued = loader.LoadAsync(2);
            running.Fail(new InvalidOperationException("boom"));
            (await _fetch.NextAsync()).Complete();

            await Assert.ThrowsAsync<InvalidOperationException>(() => failing);
            Assert.AreEqual("v2", await queued);
        }

        [TestMethod]
        public async Task AbandonedBatch_FreesItsSlot_EvenWhenItIgnoresItsToken()
        {
            var loader = new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync);
            using var leaving = new CancellationTokenSource();

            var leaver = loader.LoadAsync(1, leaving.Token);
            await _fetch.NextAsync(); // never completes
            var queued = loader.LoadAsync(2);
            leaving.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => leaver);

            (await _fetch.NextAsync()).Complete();
            Assert.AreEqual("v2", await queued);
        }

        [TestMethod]
        public async Task CallersComingAndGoing_NeverLoseALoadOrASlot()
        {
            var loader = new WhileBusyBatchLoader<int, string>(async (keys, stop) =>
            {
                await Task.Delay(1, stop);
                return keys.ToDictionary(k => k, k => $"v{k}");
            }, maxParallelBatches: 2, new() { MaxBatchSize = 5 });

            await Parallel.ForAsync(0, 5_000, new ParallelOptions { MaxDegreeOfParallelism = 64 }, async (i, _) =>
            {
                using var leaving = new CancellationTokenSource();
                var key = i % 20;
                var load = loader.LoadAsync(key, leaving.Token);
                if (i % 3 == 0)
                {
                    await Task.Yield();
                    leaving.Cancel();
                }

                try { Assert.AreEqual($"v{key}", await load.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None)); }
                catch (OperationCanceledException) when (leaving.IsCancellationRequested) { }
            });

            Assert.AreEqual("v1", await loader.LoadAsync(1).WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }
}
