using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Sandbox.Batching
{
    /// <summary>
    /// What to watch in production, readable by OpenTelemetry or <c>dotnet-counters</c>.
    /// </summary>
    public static class BatchMetrics
    {
        public const string MeterName = "Sandbox.Batching";

        private static readonly Meter Meter = new(MeterName);

        private static readonly Histogram<int> Size = Meter.CreateHistogram<int>(
            "batching.batch.size", "{key}", "Keys per batch.");

        private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
            "batching.batch.duration", "s", "Duration of a fetch.");

        private static readonly Histogram<double> QueueTime = Meter.CreateHistogram<double>(
            "batching.queue.time", "s", "Time the oldest key of a batch waited before it was sent.");

        private static readonly Counter<long> Rejected = Meter.CreateCounter<long>(
            "batching.rejected", "{load}", "Loads refused because the queue was full.");

        private static readonly Counter<long> TimedOut = Meter.CreateCounter<long>(
            "batching.timed_out", "{load}", "Loads that exceeded their time limit.");

        internal static void BatchFinished(string loader, int size, TimeSpan queueTime, TimeSpan duration, string outcome)
        {
            var tags = new TagList { { "loader", loader }, { "outcome", outcome } };
            Size.Record(size, tags);
            QueueTime.Record(queueTime.TotalSeconds, tags);
            Duration.Record(duration.TotalSeconds, tags);
        }

        internal static void LoadRejected(string loader) => Rejected.Add(1, new KeyValuePair<string, object?>("loader", loader));

        internal static void LoadTimedOut(string loader) => TimedOut.Add(1, new KeyValuePair<string, object?>("loader", loader));
    }
}
