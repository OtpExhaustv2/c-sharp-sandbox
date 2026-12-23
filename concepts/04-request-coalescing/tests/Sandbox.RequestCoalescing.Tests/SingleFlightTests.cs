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
            await sf.RunAsync("k", Factory); // a settled run is never joined → factory runs again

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
        public async Task LastCallerLeaving_CancelsSharedWork()
        {
            var sf = new SingleFlight<string, int>();
            var workToken = CancellationToken.None;

            async Task<int> Factory(CancellationToken ct)
            {
                workToken = ct;
                await Task.Delay(Timeout.Infinite, ct);
                return 0;
            }

            using var first = new CancellationTokenSource();
            using var second = new CancellationTokenSource();
            var call1 = sf.RunAsync("k", Factory, first.Token);
            var call2 = sf.RunAsync("k", Factory, second.Token);

            first.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => call1);
            Assert.IsFalse(workToken.IsCancellationRequested); // call2 is still waiting

            second.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => call2);
            Assert.IsTrue(workToken.IsCancellationRequested);
        }

        [TestMethod]
        public async Task CallerArrivingAfterTheLastOneLeft_DoesNotJoinTheCancelledRun()
        {
            var sf = new SingleFlight<string, int>();
            var neverStops = new TaskCompletionSource<int>();
            var runs = 0;

            // The first run ignores its token, so it is still in flight after being abandoned.
            Task<int> Factory(CancellationToken _)
                => Interlocked.Increment(ref runs) == 1 ? neverStops.Task : Task.FromResult(2);

            using var cts = new CancellationTokenSource();
            var abandoned = sf.RunAsync("k", Factory, cts.Token);
            cts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => abandoned);

            Assert.AreEqual(2, await sf.RunAsync("k", Factory));
        }

        [TestMethod]
        public async Task CallersJoiningAndLeavingConcurrently_NeverSeeSomeoneElsesCancellation()
        {
            var sf = new SingleFlight<string, int>();

            async Task<int> Factory(CancellationToken ct)
            {
                await Task.Delay(1, ct);
                return 1;
            }

            // Half of the callers leave almost at once; the others have no token at all, so
            // an OperationCanceledException there would mean they joined a cancelled run.
            async Task Caller(int i)
            {
                for (var n = 0; n < 200; n++)
                {
                    if (i % 2 == 0)
                    {
                        Assert.AreEqual(1, await sf.RunAsync("k", Factory));
                        continue;
                    }

                    using var cts = new CancellationTokenSource();
                    var call = sf.RunAsync("k", Factory, cts.Token);
                    await Task.Yield();
                    cts.Cancel();
                    try { await call; } catch (OperationCanceledException) { }
                }
            }

            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => Caller(i))));
        }

        [TestMethod]
        public async Task AlreadyCancelledCaller_DoesNotStartTheWork()
        {
            var sf = new SingleFlight<string, int>();

            await Assert.ThrowsAsync<OperationCanceledException>(
                () => sf.RunAsync("k", _ => Task.FromResult(1), new CancellationToken(canceled: true)));

            Assert.AreEqual(0, sf.Executed);
        }

        [TestMethod]
        public async Task ForgetInFlight_NewCallersStartAgain_AttachedCallersKeepTheirResult()
        {
            var sf = new SingleFlight<string, string>();
            var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            var before = sf.RunAsync("k", _ => gate.Task);
            sf.ForgetInFlight();
            var after = await sf.RunAsync("k", _ => Task.FromResult("new"));
            gate.SetResult("old");

            Assert.AreEqual("new", after);
            Assert.AreEqual("old", await before);
        }

        [TestMethod]
        public async Task HungWork_TimesOutEveryCaller_IsCancelled_AndTheNextCallerStartsAgain()
        {
            var sf = new SingleFlight<string, int>(maxDuration: TimeSpan.FromMilliseconds(100));
            var hung = new TaskCompletionSource<int>(); // ignores its token, like a stuck driver
            var cancelled = new TaskCompletionSource();

            Task<int> Hang(CancellationToken ct)
            {
                ct.Register(cancelled.SetResult);
                return hung.Task;
            }

            var calls = Enumerable.Range(0, 3).Select(_ => sf.RunAsync("k", Hang)).ToArray();
            foreach (var call in calls)
                await Assert.ThrowsExactlyAsync<TimeoutException>(() => call);

            Assert.AreEqual(1, sf.Executed);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.AreEqual(2, await sf.RunAsync("k", _ => Task.FromResult(2)));
        }

        [TestMethod]
        public async Task TimeoutThrownByTheWorkItself_IsPassedThrough()
        {
            var sf = new SingleFlight<string, int>(maxDuration: TimeSpan.FromMinutes(1));

            var exception = await Assert.ThrowsExactlyAsync<TimeoutException>(
                () => sf.RunAsync("k", _ => Task.FromException<int>(new TimeoutException("from the work"))));

            Assert.AreEqual("from the work", exception.Message);
        }

        [TestMethod]
        public void MaxDuration_MustBePositive()
            => Assert.ThrowsExactly<ArgumentOutOfRangeException>(
                () => new SingleFlight<string, int>(maxDuration: TimeSpan.Zero));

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
