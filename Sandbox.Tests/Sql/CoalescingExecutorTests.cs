using System.Runtime.CompilerServices;
using Sandbox.Core.Sql;

namespace Sandbox.Tests.Sql
{
    [TestClass]
    public class CoalescingExecutorTests
    {
        [TestMethod]
        public async Task SameQuery_DifferentParamOrder_CoalescesToOneInnerCall()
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
            await Task.WhenAll(c1, c2);

            Assert.AreEqual(1, fake.ExecuteCalls);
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
            public int StreamCalls;

            public FakeExecutor(TaskCompletionSource gate) => _gate = gate;

            public async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExecuteAsync(
                CompiledSql query, CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref ExecuteCalls);
                await _gate.Task;
                return Array.Empty<IReadOnlyDictionary<string, object?>>();
            }

            public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ExecuteStreamAsync(
                CompiledSql query, [EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                Interlocked.Increment(ref StreamCalls);
                await Task.Yield();
                yield break;
            }

            public Task<object?> ExecuteScalarAsync(
                CompiledSql query, CancellationToken cancellationToken = default)
                => throw new NotImplementedException();
        }
    }
}
