using System.Diagnostics.Metrics;
using Microsoft.Extensions.Time.Testing;

namespace Sandbox.Batching.Tests
{
    /// <summary>What happens when the database cannot keep up, or does not answer at all.</summary>
    [TestClass]
    public class OverloadTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromMilliseconds(5);
        private readonly GatedFetch _fetch = new();
        private readonly FakeTimeProvider _clock = new();

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task ParallelFetches_NeverExceedTheLimit_AndTheQueueResumesAfterwards(bool window)
        {
            var loader = Create(window, new() { MaxParallelBatches = 2 });
            var running = new List<GatedFetch.Call>();
            for (var key = 1; key <= 2; key++)
            {
                _ = loader.LoadAsync(key);
                _clock.Advance(Wait);
                running.Add(await _fetch.NextAsync());
            }

            _ = loader.LoadAsync(3);
            _clock.Advance(Wait * 10);
            _ = loader.LoadAsync(4);
            await Task.Delay(20); // real time, for a batch that should not exist to show up
            Assert.AreEqual(2, _fetch.Count);

            running[0].Complete();
            CollectionAssert.AreEqual(new[] { 3, 4 }, (await _fetch.NextAsync()).Keys);
        }

        [TestMethod]
        public async Task AbandonedFetchThatIgnoresItsToken_StillCountsTowardsTheLimit()
        {
            var loader = Create(window: false, new() { MaxParallelBatches = 1 });
            using var leaving = new CancellationTokenSource();
            var leaver = loader.LoadAsync(1, leaving.Token);
            var stubborn = await _fetch.NextAsync();
            var queued = loader.LoadAsync(2);

            leaving.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => leaver);
            _clock.Advance(Wait * 10);
            await Task.Delay(20);
            Assert.AreEqual(1, _fetch.Count);

            stubborn.Complete(); // it ends at last
            (await _fetch.NextAsync()).Complete();
            Assert.AreEqual("v2", await queued);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task FetchThatNeverAnswers_TimesOut_AndIsCancelled(bool window)
        {
            var loader = Create(window, new());
            var load = loader.LoadAsync(1);
            _clock.Advance(Wait);
            var batch = await _fetch.NextAsync();

            _clock.Advance(TimeSpan.FromSeconds(30));

            await Assert.ThrowsAsync<TimeoutException>(() => load);
            await batch.WaitUntilStoppedAsync();
        }

        [TestMethod]
        public async Task TimeSpentInTheQueue_CountsTowardsTheTimeout_AndTheKeyIsNotFetched()
        {
            var loader = Create(window: false, new() { MaxParallelBatches = 1 });
            _ = loader.LoadAsync(1);
            var stubborn = await _fetch.NextAsync();
            var queued = loader.LoadAsync(2);

            _clock.Advance(TimeSpan.FromSeconds(30));
            await Assert.ThrowsAsync<TimeoutException>(() => queued);

            _ = loader.LoadAsync(3);
            stubborn.Complete();
            CollectionAssert.AreEqual(new[] { 3 }, (await _fetch.NextAsync()).Keys);
        }

        [TestMethod]
        public async Task FullQueue_RefusesNewKeys_ButNotTheOnesItAlreadyHolds()
        {
            var loader = Create(window: false, new() { MaxBatchSize = 2, MaxQueuedKeys = 2, MaxParallelBatches = 1 });
            _ = loader.LoadAsync(1);
            var running = await _fetch.NextAsync();
            _ = loader.LoadAsync(2);
            _ = loader.LoadAsync(3);

            await Assert.ThrowsAsync<BatchQueueFullException>(() => loader.LoadAsync(4));
            var duplicate = loader.LoadAsync(3);

            running.Complete();
            (await _fetch.NextAsync()).Complete();
            Assert.AreEqual("v3", await duplicate);
            _ = loader.LoadAsync(4);
            CollectionAssert.AreEqual(new[] { 4 }, (await _fetch.NextAsync()).Keys);
        }

        [TestMethod]
        public async Task Metrics_DescribeEachBatch()
        {
            var name = Guid.NewGuid().ToString(); // other tests publish to the same meter
            var measured = new TaskCompletionSource<(int Size, string? Outcome)>();
            using var listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == BatchMetrics.MeterName && instrument.Name == "batching.batch.size")
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<int>((_, size, tags, _) =>
            {
                var values = tags.ToArray().ToDictionary(t => t.Key, t => t.Value as string);
                if (values["loader"] == name)
                    measured.TrySetResult((size, values["outcome"]));
            });
            listener.Start();

            var loader = Create(window: true, new() { Name = name });
            _ = loader.LoadAsync(1);
            _ = loader.LoadAsync(2);
            _clock.Advance(Wait);
            (await _fetch.NextAsync()).Complete();

            Assert.AreEqual((2, "success"), await measured.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        /// <summary>
        /// Everything at once, in real time: slow, failing and stubborn fetches, callers leaving at
        /// any moment, hot keys. Every load must end, with its own value or a legitimate error.
        /// </summary>
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task Chaos_NeverLosesALoad_NorExceedsTheLimits(bool window)
        {
            const int maxParallel = 4, maxSize = 10;
            int running = 0, peak = 0, wrongBatches = 0;

            async Task<IReadOnlyDictionary<int, string>> Fetch(IReadOnlyList<int> keys, CancellationToken stop)
            {
                InterlockedMax(ref peak, Interlocked.Increment(ref running));
                try
                {
                    if (keys.Count > maxSize || keys.Distinct().Count() != keys.Count)
                        Interlocked.Increment(ref wrongBatches);

                    var dice = Random.Shared.Next(100);
                    await Task.Delay(dice < 5 ? 40 : dice < 60 ? 1 : 0, dice % 2 == 0 ? stop : CancellationToken.None);
                    if (dice is >= 90 and < 95)
                        throw new InvalidOperationException("boom");
                    return keys.ToDictionary(k => k, k => $"v{k}");
                }
                finally
                {
                    Interlocked.Decrement(ref running);
                }
            }

            var options = new BatchOptions<int> { MaxBatchSize = maxSize, MaxParallelBatches = maxParallel };
            BatchLoader<int, string> loader = window
                ? new WindowBatchLoader<int, string>(Fetch, TimeSpan.FromMilliseconds(1), options)
                : new WhileBusyBatchLoader<int, string>(Fetch, TimeSpan.FromMilliseconds(5), options);

            var served = 0;
            await Parallel.ForAsync(0, 20_000, new ParallelOptions { MaxDegreeOfParallelism = 200 }, async (_, _) =>
            {
                var key = Random.Shared.Next(60);
                using var leaving = new CancellationTokenSource();
                if (Random.Shared.Next(4) == 0)
                    leaving.CancelAfter(Random.Shared.Next(4));
                try
                {
                    Assert.AreEqual($"v{key}", await loader.LoadAsync(key, leaving.Token));
                    Interlocked.Increment(ref served);
                }
                catch (OperationCanceledException) when (leaving.IsCancellationRequested) { }
                catch (InvalidOperationException exception) when (exception.Message == "boom") { }
            }).WaitAsync(TimeSpan.FromSeconds(25)); // less than LoadTimeout, which would hide a lost load

            Assert.AreEqual(0, wrongBatches);
            Assert.IsLessThanOrEqualTo(maxParallel, peak);
            Assert.IsGreaterThan(10_000, served);
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while (value > (seen = Volatile.Read(ref target)))
                Interlocked.CompareExchange(ref target, value, seen);
        }

        private BatchLoader<int, string> Create(bool window, BatchOptions<int> options)
        {
            options = options with { TimeProvider = _clock };
            return window
                ? new WindowBatchLoader<int, string>(_fetch.FetchAsync, Wait, options)
                : new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync, Wait, options);
        }
    }
}
