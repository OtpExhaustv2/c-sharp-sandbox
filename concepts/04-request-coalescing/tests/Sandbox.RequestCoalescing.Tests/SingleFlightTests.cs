using Sandbox.RequestCoalescing;

namespace Sandbox.RequestCoalescing.Tests
{
    [TestClass]
    public class SingleFlightTests
    {
        [TestMethod]
        public async Task ConcurrentCallsWithSameKey_RunFactoryOnce()
        {
            var sf = new SingleFlight<string, int>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runs = 0;

            Task<int> Factory(CancellationToken _) => RunGated();
            async Task<int> RunGated()
            {
                Interlocked.Increment(ref runs);
                await gate.Task;
                return 42;
            }

            // Issue five concurrent calls; the factory parks on the gate after running once.
            var calls = Enumerable.Range(0, 5)
                .Select(_ => sf.RunAsync("k", Factory))
                .ToArray();

            gate.TrySetResult();
            var results = await Task.WhenAll(calls);

            Assert.AreEqual(1, runs);
            Assert.IsTrue(results.All(r => r == 42));
        }

        [TestMethod]
        public async Task CallAfterSettle_RunsFactoryAgain()
        {
            var sf = new SingleFlight<string, int>();
            var runs = 0;
            Task<int> Factory(CancellationToken _)
            {
                Interlocked.Increment(ref runs);
                return Task.FromResult(1);
            }

            await sf.RunAsync("k", Factory);
            await sf.RunAsync("k", Factory); // entry evicted on settle → factory runs again

            Assert.AreEqual(2, runs);
        }

        [TestMethod]
        public async Task DifferentKeys_RunIndependently()
        {
            var sf = new SingleFlight<string, int>();
            var runs = 0;
            Task<int> Factory(CancellationToken _)
            {
                Interlocked.Increment(ref runs);
                return Task.FromResult(1);
            }

            await Task.WhenAll(sf.RunAsync("a", Factory), sf.RunAsync("b", Factory));

            Assert.AreEqual(2, runs);
        }

        [TestMethod]
        public async Task CallerCancellation_DoesNotCancelSharedWork()
        {
            var sf = new SingleFlight<string, int>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var runs = 0;

            async Task<int> Factory(CancellationToken _)
            {
                Interlocked.Increment(ref runs);
                await gate.Task;
                return 7;
            }

            using var cts = new CancellationTokenSource();
            var cancelled = sf.RunAsync("k", Factory, cts.Token);
            var survivor = sf.RunAsync("k", Factory); // attaches to the same in-flight run

            cts.Cancel();

            OperationCanceledException? caught = null;
            try { await cancelled; }
            catch (OperationCanceledException ex) { caught = ex; }
            Assert.IsNotNull(caught);

            gate.TrySetResult();
            Assert.AreEqual(7, await survivor); // shared work completed despite the cancel
            Assert.AreEqual(1, runs);
        }

        [TestMethod]
        public async Task FaultedFactory_PropagatesAndDoesNotNegativeCache()
        {
            var sf = new SingleFlight<string, int>();
            var runs = 0;

            Task<int> Boom(CancellationToken _)
            {
                Interlocked.Increment(ref runs);
                return Task.FromException<int>(new InvalidOperationException("boom"));
            }

            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => sf.RunAsync("k", Boom));
            // Failure is not retained; the next caller re-runs the factory.
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => sf.RunAsync("k", Boom));

            Assert.AreEqual(2, runs);
        }

        [TestMethod]
        public async Task Counters_SplitLeaderAndFollowers()
        {
            var sf = new SingleFlight<string, int>();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            async Task<int> Factory(CancellationToken _)
            {
                await gate.Task;
                return 1;
            }

            var calls = Enumerable.Range(0, 5).Select(_ => sf.RunAsync("k", Factory)).ToArray();
            gate.TrySetResult();
            await Task.WhenAll(calls);

            Assert.AreEqual(1, sf.Executed);
            Assert.AreEqual(4, sf.Coalesced);
        }
    }
}
