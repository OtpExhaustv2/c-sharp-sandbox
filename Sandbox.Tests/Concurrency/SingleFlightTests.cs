using Sandbox.Core.Concurrency;

namespace Sandbox.Tests.Concurrency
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
    }
}
