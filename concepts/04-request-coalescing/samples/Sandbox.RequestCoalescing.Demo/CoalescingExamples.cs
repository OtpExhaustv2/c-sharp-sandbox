using Sandbox.RequestCoalescing;

namespace Sandbox.RequestCoalescing.Demo
{
    /// <summary>
    /// Demonstrates that ten concurrent calls with the same key run the underlying
    /// work once, while a later call (after the first settled) runs it again.
    /// </summary>
    public static class CoalescingExamples
    {
        public static async Task Run()
        {
            var sf = new SingleFlight<string, int>();
            var runs = 0;

            async Task<int> SlowWork(CancellationToken ct)
            {
                Interlocked.Increment(ref runs);
                await Task.Delay(200, ct);
                return 99;
            }

            var concurrent = Enumerable.Range(0, 10)
                .Select(_ => sf.RunAsync("same-key", SlowWork))
                .ToArray();
            await Task.WhenAll(concurrent);

            Console.WriteLine($"10 concurrent calls -> work ran {runs} time(s); " +
                              $"executed={sf.Executed}, coalesced={sf.Coalesced}");

            await sf.RunAsync("same-key", SlowWork); // after settle -> runs again
            Console.WriteLine($"1 later call -> work ran {runs} time(s) total");
        }
    }
}
