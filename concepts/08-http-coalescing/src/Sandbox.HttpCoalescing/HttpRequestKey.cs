using System.Net.Http.Headers;
using System.Text;

namespace Sandbox.HttpCoalescing
{
    /// <summary>
    /// Builds the key that decides whether two requests are "the same". A key that is too
    /// precise only costs a missed merge; one that is too loose hands a user somebody else's
    /// data. So every header takes part (Authorization, Cookie, Accept, tenant headers...),
    /// except the few known to change on each request without affecting the response.
    /// </summary>
    internal static class HttpRequestKey
    {
        private static readonly HashSet<string> IgnoredHeaders = new(StringComparer.OrdinalIgnoreCase)
        {
            "traceparent", "tracestate", "baggage", "Request-Id", "Correlation-Context",
            "X-Request-Id", "X-Correlation-Id",
            "Content-Length", // depends on the whitespace that the canonical body removes
        };

        public static string For(HttpRequestMessage request, byte[]? body)
        {
            var key = new StringBuilder();
            Append(key, request.Method.Method);
            Append(key, request.RequestUri?.AbsoluteUri ?? "");
            AppendHeaders(key, request.Headers);

            if (body is not null)
            {
                AppendHeaders(key, request.Content!.Headers);

                // Tagged, so a text body can never pass for the canonical form of a JSON one.
                if (IsUtf8Json(request.Content.Headers.ContentType)
                    && CanonicalJson.TryCanonicalize(body, out var json))
                    Append(key.Append('J'), json);
                else
                    Append(key.Append('B'), Convert.ToBase64String(body));
            }

            return key.ToString();
        }

        private static void AppendHeaders(StringBuilder key, HttpHeaders headers)
        {
            var relevant = headers.NonValidated
                .Where(h => !IgnoredHeaders.Contains(h.Key))
                .OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            key.Append(relevant.Count).Append('#');
            foreach (var (name, values) in relevant)
            {
                Append(key, name.ToLowerInvariant());
                key.Append(values.Count).Append('#');
                foreach (var value in values)
                    Append(key, value);
            }
        }

        // Length-prefixed, as in CoalescingExecutor: no value can forge another request's key.
        private static void Append(StringBuilder key, string text)
            => key.Append(text.Length).Append(':').Append(text).Append(';');

        private static bool IsUtf8Json(MediaTypeHeaderValue? type)
            => type?.MediaType is { } mediaType
               && (mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                   || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase))
               && (type.CharSet is null || type.CharSet.Trim('"').Equals("utf-8", StringComparison.OrdinalIgnoreCase));
    }
}
