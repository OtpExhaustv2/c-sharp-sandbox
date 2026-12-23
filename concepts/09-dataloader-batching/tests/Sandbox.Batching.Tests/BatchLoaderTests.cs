using Microsoft.Extensions.Time.Testing;

namespace Sandbox.Batching.Tests
{
    /// <summary>What every strategy guarantees, whenever its batches leave.</summary>
    [TestClass]
    public class BatchLoaderTests
    {
        private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(2);
        private readonly GatedFetch _fetch = new();
        private readonly FakeTimeProvider _clock = new();

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task OneCallerLeaving_DoesNotDisturbTheOthers(bool window)
        {
            using var leaving = new CancellationTokenSource();
            var (batch, loads) = await SendTogether(window, [1, 1, 2], [leaving.Token, default, default]);

            leaving.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => loads[0]);
            Assert.IsFalse(batch.Stop.IsCancellationRequested);

            batch.Complete();
            Assert.AreEqual("v1", await loads[1]);
            Assert.AreEqual("v2", await loads[2]);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task LastCallerLeaving_CancelsTheFetch(bool window)
        {
            using var first = new CancellationTokenSource();
            using var last = new CancellationTokenSource();
            var (batch, loads) = await SendTogether(window, [1, 2], [first.Token, last.Token]);

            first.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => loads[0]);
            Assert.IsFalse(batch.Stop.IsCancellationRequested);

            last.Cancel();
            await batch.WaitUntilStoppedAsync();
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task Failure_ReachesEveryCallerOfTheBatch(bool window)
        {
            var (batch, loads) = await SendTogether(window, [1, 2], [default, default]);
            batch.Fail(new InvalidOperationException("boom"));

            foreach (var load in loads)
                await Assert.ThrowsAsync<InvalidOperationException>(() => load);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task KeyWithoutAValue_GivesNull(bool window)
        {
            var (batch, loads) = await SendTogether(window, [1, -1], [default, default]);
            batch.Complete();

            Assert.AreEqual("v1", await loads[0]);
            Assert.IsNull(await loads[1]);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task BatchThatLastsTooLong_IsCancelled_AndTimesOut(bool window)
        {
            var (batch, loads) = await SendTogether(window, [1], [default]);

            // The time limit is armed just after the fetch starts: advance until it is.
            while (!loads[0].IsCompleted)
            {
                _clock.Advance(TimeSpan.FromSeconds(30));
                await Task.Delay(1);
            }

            await Assert.ThrowsAsync<TimeoutException>(() => loads[0]);
            await batch.WaitUntilStoppedAsync();
        }

        [TestMethod]
        public async Task LoadMadeWhileItsKeyIsBeingFetched_IsFetchedAgain()
        {
            // The running query may have read the row before a write that this caller knows about.
            var loader = new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync, maxParallelBatches: 2);
            _ = loader.LoadAsync(1);
            await _fetch.NextAsync();
            _ = loader.LoadAsync(1);

            CollectionAssert.AreEqual(new[] { 1 }, (await _fetch.NextAsync()).Keys);
        }

        [TestMethod]
        public async Task FetchThatThrowsSynchronously_FailsTheLoad()
        {
            var loader = new WhileBusyBatchLoader<int, string>((_, _) => throw new InvalidOperationException("boom"));

            await Assert.ThrowsAsync<InvalidOperationException>(() => loader.LoadAsync(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => loader.LoadAsync(1)); // the slot is free
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task AmbientContextOfTheFirstCaller_IsNotVisibleToTheFetch(bool window)
        {
            var user = new AsyncLocal<string?>();
            string? seen = "not run";
            Task<IReadOnlyDictionary<int, string>> Fetch(IReadOnlyList<int> keys, CancellationToken stop)
            {
                seen = user.Value;
                return Task.FromResult<IReadOnlyDictionary<int, string>>(new Dictionary<int, string>());
            }

            user.Value = "alice";
            BatchLoader<int, string> loader = window
                ? new WindowBatchLoader<int, string>(Fetch, Window)
                : new WhileBusyBatchLoader<int, string>(Fetch);
            await loader.LoadAsync(1);

            Assert.IsNull(seen);
        }

        [TestMethod]
        public async Task KeyComparer_DecidesWhatIsADuplicate()
        {
            IReadOnlyList<string>? sent = null;
            var loader = new WindowBatchLoader<string, string>(
                (keys, _) =>
                {
                    sent = keys;
                    return Task.FromResult<IReadOnlyDictionary<string, string>>(
                        keys.ToDictionary(k => k, k => k, StringComparer.OrdinalIgnoreCase));
                },
                Window, new() { KeyComparer = StringComparer.OrdinalIgnoreCase, TimeProvider = _clock });

            var loads = new[] { loader.LoadAsync("be"), loader.LoadAsync("BE") };
            _clock.Advance(Window);

            CollectionAssert.AreEqual(new[] { "be", "be" }, await Task.WhenAll(loads));
            Assert.HasCount(1, sent!);
        }

        /// <summary>Gets the given loads into one running batch, whatever the strategy.</summary>
        private async Task<(GatedFetch.Call Batch, Task<string?>[] Loads)> SendTogether(
            bool window, int[] keys, CancellationToken[] tokens)
        {
            var options = new BatchOptions<int> { TimeProvider = _clock };
            BatchLoader<int, string> loader;
            GatedFetch.Call? busy = null;
            if (window)
            {
                loader = new WindowBatchLoader<int, string>(_fetch.FetchAsync, Window, options);
            }
            else
            {
                loader = new WhileBusyBatchLoader<int, string>(_fetch.FetchAsync, options: options);
                _ = loader.LoadAsync(0); // keeps the only slot busy while the others queue
                busy = await _fetch.NextAsync();
            }

            var loads = keys.Zip(tokens, (key, token) => loader.LoadAsync(key, token)).ToArray();
            _clock.Advance(Window);
            busy?.Complete();
            return (await _fetch.NextAsync(), loads);
        }
    }
}
