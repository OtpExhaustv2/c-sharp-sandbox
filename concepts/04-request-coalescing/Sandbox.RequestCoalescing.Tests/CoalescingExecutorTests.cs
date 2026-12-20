using System.Runtime.CompilerServices;
using Sandbox.LinqToSql;
using Sandbox.RequestCoalescing;

namespace Sandbox.RequestCoalescing.Tests
{
    [TestClass]
    public class CoalescingExecutorTests
    {
        [TestMethod]
        public async Task SameQuery_DifferentParamOrder_CoalescesAndSharesResult()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            // Identical SQL + identical name/value pairs, supplied in different order.
            var q1 = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0 AND [B]=@p1",
                new Dictionary<string, object?> { ["@p0"] = 1, ["@p1"] = 2 });
            var q2 = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0 AND [B]=@p1",
                new Dictionary<string, object?> { ["@p1"] = 2, ["@p0"] = 1 });

            var c1 = coalescing.ExecuteAsync(q1);
            var c2 = coalescing.ExecuteAsync(q2);
            gate.TrySetResult();
            var r1 = await c1;
            var r2 = await c2;

            Assert.AreEqual(1, fake.ExecuteCalls);
            Assert.AreSame(r1, r2); // coalesced waiters share one result instance
        }

        [TestMethod]
        public async Task DifferentParams_DoNotCoalesce()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            var q1 = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0",
                new Dictionary<string, object?> { ["@p0"] = 1 });
            var q2 = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0",
                new Dictionary<string, object?> { ["@p0"] = 2 });

            var c1 = coalescing.ExecuteAsync(q1);
            var c2 = coalescing.ExecuteAsync(q2);
            gate.TrySetResult();
            await Task.WhenAll(c1, c2);

            Assert.AreEqual(2, fake.ExecuteCalls);
        }

        [TestMethod]
        public async Task NullValue_AndSentinelString_DoNotCoalesce()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            // A null parameter must not collide with the literal null-sentinel string.
            var nullParam = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0",
                new Dictionary<string, object?> { ["@p0"] = null });
            var sentinelParam = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0",
                new Dictionary<string, object?> { ["@p0"] = "␀" });

            var c1 = coalescing.ExecuteAsync(nullParam);
            var c2 = coalescing.ExecuteAsync(sentinelParam);
            gate.TrySetResult();
            await Task.WhenAll(c1, c2);

            Assert.AreEqual(2, fake.ExecuteCalls);
        }

        [TestMethod]
        public async Task SeparatorInValue_DoesNotForgeAnotherKey()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            // One param whose value embeds what a naive key would use as a separator,
            // versus two separate params. These are different queries; must not coalesce.
            var single = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0",
                new Dictionary<string, object?> { ["@p0"] = "x␟@p1=y" });
            var split = new CompiledSql("SELECT * FROM [P] WHERE [A]=@p0",
                new Dictionary<string, object?> { ["@p0"] = "x", ["@p1"] = "y" });

            var c1 = coalescing.ExecuteAsync(single);
            var c2 = coalescing.ExecuteAsync(split);
            gate.TrySetResult();
            await Task.WhenAll(c1, c2);

            Assert.AreEqual(2, fake.ExecuteCalls);
        }

        [TestMethod]
        public async Task ScalarSameQuery_CoalescesToOneInnerCall()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            var q = new CompiledSql("SELECT COUNT(*) FROM [P]", new Dictionary<string, object?>());

            var c1 = coalescing.ExecuteScalarAsync(q);
            var c2 = coalescing.ExecuteScalarAsync(q);
            gate.TrySetResult();
            await Task.WhenAll(c1, c2);

            Assert.AreEqual(1, fake.ScalarCalls);
        }

        [TestMethod]
        public async Task Streaming_IsNotCoalesced()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gate.TrySetResult(); // streaming fake does not gate
            var fake = new FakeExecutor(gate);
            var coalescing = new CoalescingExecutor(fake);

            var q = new CompiledSql("SELECT * FROM [P]", new Dictionary<string, object?>());

            await foreach (var _ in coalescing.ExecuteStreamAsync(q)) { }
            await foreach (var _ in coalescing.ExecuteStreamAsync(q)) { }

            Assert.AreEqual(2, fake.StreamCalls);
        }

        private sealed class FakeExecutor : ISqlExecutor
        {
            private readonly TaskCompletionSource _gate;
            public int ExecuteCalls;
            public int ScalarCalls;
            public int StreamCalls;

            public FakeExecutor(TaskCompletionSource gate) => _gate = gate;

            public async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
                CompiledSql query, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref ExecuteCalls);
                await _gate.Task;
                // Fresh instance per call so AreSame meaningfully proves result sharing.
                return new List<IReadOnlyDictionary<string, object?>>();
            }

            public async Task<object?> ExecuteScalarAsync(
                CompiledSql query, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref ScalarCalls);
                await _gate.Task;
                return 0;
            }

            public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
                CompiledSql query, [EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref StreamCalls);
                await Task.Yield();
                yield break;
            }
        }
    }
}
