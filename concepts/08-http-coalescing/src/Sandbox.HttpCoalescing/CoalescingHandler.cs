using Sandbox.RequestCoalescing;

namespace Sandbox.HttpCoalescing
{
    /// <summary>
    /// An <see cref="HttpClient"/> handler that sends concurrent identical requests once and
    /// gives every caller its own copy of the response.
    /// <list type="bullet">
    /// <item>GET, HEAD and QUERY are coalesced by default; anything else only when the caller
    /// opts in with <see cref="HttpRequestCoalescingExtensions.WithCoalescing"/>.</item>
    /// <item>A caller that cancels (or whose <see cref="HttpClient.Timeout"/> elapses) only
    /// detaches itself. The HTTP call is aborted when the last caller has left.</item>
    /// <item>Once a write completes, later reads no longer join reads that started before it.</item>
    /// </list>
    /// </summary>
    public sealed class CoalescingHandler : DelegatingHandler
    {
        /// <summary>The same as the default <see cref="HttpClient.Timeout"/>.</summary>
        public static readonly TimeSpan DefaultMaxDuration = TimeSpan.FromSeconds(100);

        private readonly SingleFlight<string, BufferedResponse> _flights;

        /// <param name="maxDuration">
        /// Limit for one shared call, headers and body included; <see cref="DefaultMaxDuration"/>
        /// when null. <see cref="HttpClient.Timeout"/> cannot play this role, because it only
        /// detaches the caller it applies to.
        /// </param>
        public CoalescingHandler(TimeSpan? maxDuration = null)
            => _flights = new(StringComparer.Ordinal, maxDuration ?? DefaultMaxDuration);

        /// <inheritdoc cref="CoalescingHandler(TimeSpan?)"/>
        public CoalescingHandler(HttpMessageHandler innerHandler, TimeSpan? maxDuration = null)
            : this(maxDuration)
            => InnerHandler = innerHandler;

        /// <summary>Number of coalescable requests that were really sent.</summary>
        public long Executed => _flights.Executed;

        /// <summary>Number of requests answered by somebody else's call.</summary>
        public long Coalesced => _flights.Coalesced;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!request.ShouldCoalesce())
            {
                try
                {
                    return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    // Also on failure: a write that timed out may well have been applied.
                    if (request.IsWrite())
                        _flights.ForgetInFlight();
                }
            }

            var body = request.Content is null
                ? null
                : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                var response = await _flights.RunAsync(
                    HttpRequestKey.For(request, body),
                    async sharedToken =>
                    {
                        // The first caller may leave and dispose its request while others still
                        // wait, so the shared call works on its own copy.
                        using var copy = Clone(request, body);
                        using var original = await base.SendAsync(copy, sharedToken).ConfigureAwait(false);
                        return await BufferedResponse.ReadAsync(original, sharedToken).ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);

                return response.ToMessage(request);
            }
            catch (TimeoutException exception)
            {
                // The shape HttpClient gives its own timeouts, so callers handle both alike.
                throw new TaskCanceledException(exception.Message, exception);
            }
        }

        /// <summary>Synchronous sends are not coalesced, but their writes still count.</summary>
        protected override HttpResponseMessage Send(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                return base.Send(request, cancellationToken);
            }
            finally
            {
                if (request.IsWrite())
                    _flights.ForgetInFlight();
            }
        }

        private static HttpRequestMessage Clone(HttpRequestMessage request, byte[]? body)
        {
            var clone = new HttpRequestMessage(request.Method, request.RequestUri)
            {
                Version = request.Version,
                VersionPolicy = request.VersionPolicy,
            };

            foreach (var (name, values) in request.Headers.NonValidated)
                clone.Headers.TryAddWithoutValidation(name, values);

            foreach (var (name, value) in request.Options)
                ((IDictionary<string, object?>)clone.Options)[name] = value;

            if (body is not null)
            {
                clone.Content = new ByteArrayContent(body);
                foreach (var (name, values) in request.Content!.Headers.NonValidated)
                    clone.Content.Headers.TryAddWithoutValidation(name, values);
            }

            return clone;
        }
    }
}
