using System.Net;

namespace Sandbox.HttpCoalescing
{
    /// <summary>
    /// An immutable copy of a response. An <see cref="HttpResponseMessage"/> cannot be shared:
    /// its content may be readable only once, and any caller may dispose it. This is what the
    /// callers share instead; each one gets its own message built from it.
    /// </summary>
    internal sealed class BufferedResponse
    {
        private readonly HttpStatusCode _status;
        private readonly string? _reason;
        private readonly Version _version;
        private readonly KeyValuePair<string, string[]>[] _headers;
        private readonly KeyValuePair<string, string[]>[] _contentHeaders;
        private readonly byte[] _body;

        private BufferedResponse(HttpResponseMessage response, byte[] body)
        {
            _status = response.StatusCode;
            _reason = response.ReasonPhrase;
            _version = response.Version;
            _headers = [.. response.Headers.NonValidated.Select(h => KeyValuePair.Create(h.Key, h.Value.ToArray()))];
            _contentHeaders = [.. response.Content.Headers.NonValidated.Select(h => KeyValuePair.Create(h.Key, h.Value.ToArray()))];
            _body = body;
        }

        public static async Task<BufferedResponse> ReadAsync(
            HttpResponseMessage response, CancellationToken cancellationToken)
            => new(response, await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));

        public HttpResponseMessage ToMessage(HttpRequestMessage request)
        {
            var message = new HttpResponseMessage(_status)
            {
                ReasonPhrase = _reason,
                Version = _version,
                RequestMessage = request,
                Content = new ByteArrayContent(_body),
            };

            foreach (var (name, values) in _headers)
                message.Headers.TryAddWithoutValidation(name, values);
            foreach (var (name, values) in _contentHeaders)
                message.Content.Headers.TryAddWithoutValidation(name, values);

            return message;
        }
    }
}
