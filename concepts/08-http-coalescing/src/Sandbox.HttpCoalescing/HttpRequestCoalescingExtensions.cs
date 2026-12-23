namespace Sandbox.HttpCoalescing
{
    public static class HttpRequestCoalescingExtensions
    {
        private static readonly HttpRequestOptionsKey<bool> Coalesce = new("Sandbox.HttpCoalescing.Coalesce");

        /// <summary>
        /// Overrides the default decision of <see cref="CoalescingHandler"/> for this request.
        /// <para>
        /// <c>true</c> is a promise the HTTP method cannot make by itself: every concurrent
        /// identical caller is happy with the outcome of a single call. Typical cases are a
        /// search sent as a POST, or a token refresh.
        /// </para>
        /// <para>
        /// <c>false</c> opts a GET out, for instance a large download that should be streamed
        /// rather than buffered.
        /// </para>
        /// </summary>
        public static HttpRequestMessage WithCoalescing(this HttpRequestMessage request, bool enabled = true)
        {
            request.Options.Set(Coalesce, enabled);
            return request;
        }

        internal static bool ShouldCoalesce(this HttpRequestMessage request)
            => request.Options.TryGetValue(Coalesce, out var enabled)
                ? enabled
                : request.Method == HttpMethod.Get
                  || request.Method == HttpMethod.Head
                  || request.Method == HttpMethod.Query;

        /// <summary>True when the request may change state on the server.</summary>
        internal static bool IsWrite(this HttpRequestMessage request)
        {
            // An explicit opt-in marks the request as a shared read.
            if (request.Options.TryGetValue(Coalesce, out var enabled) && enabled)
                return false;

            return request.Method != HttpMethod.Get
                   && request.Method != HttpMethod.Head
                   && request.Method != HttpMethod.Query
                   && request.Method != HttpMethod.Options
                   && request.Method != HttpMethod.Trace;
        }
    }
}
