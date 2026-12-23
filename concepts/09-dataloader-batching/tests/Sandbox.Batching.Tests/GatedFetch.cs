using System.Threading.Channels;

namespace Sandbox.Batching.Tests
{
    /// <summary>
    /// A fetch that finishes only when the test says so. The value of key n is "vn"; negative
    /// keys do not exist.
    /// </summary>
    internal sealed class GatedFetch
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
        private readonly Channel<Call> _calls = Channel.CreateUnbounded<Call>();
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public Task<IReadOnlyDictionary<int, string>> FetchAsync(IReadOnlyList<int> keys, CancellationToken stop)
        {
            Interlocked.Increment(ref _count);
            var call = new Call(keys, stop);
            _calls.Writer.TryWrite(call);
            return call.Task;
        }

        /// <summary>Waits for the next batch to be sent.</summary>
        public Task<Call> NextAsync() => _calls.Reader.ReadAsync().AsTask().WaitAsync(Patience);

        internal sealed class Call(IReadOnlyList<int> keys, CancellationToken stop)
        {
            private readonly TaskCompletionSource<IReadOnlyDictionary<int, string>> _result =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public int[] Keys => [.. keys];
            public CancellationToken Stop => stop;
            public Task<IReadOnlyDictionary<int, string>> Task => _result.Task;

            public void Complete() => _result.SetResult(keys.Where(k => k >= 0).ToDictionary(k => k, k => $"v{k}"));
            public void Fail(Exception exception) => _result.SetException(exception);

            public async Task WaitUntilStoppedAsync()
            {
                var stopped = new TaskCompletionSource();
                await using var _ = stop.Register(stopped.SetResult);
                await stopped.Task.WaitAsync(Patience);
            }
        }
    }
}
