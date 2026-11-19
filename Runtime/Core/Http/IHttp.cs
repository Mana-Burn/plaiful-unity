using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>
    /// Sends one HTTP request. The SDK's only door to the network, so every client can be tested with a fake.
    /// </summary>
    /// <remarks>
    /// Implementations report transport failures (offline, DNS, timeout) as a response with
    /// <see cref="HttpResponse.Status"/> 0 rather than throwing. They may throw
    /// <see cref="OperationCanceledException"/> when the cancellation token is cancelled.
    /// </remarks>
    public interface IHttp
    {
        /// <summary>Sends <paramref name="request"/> once (no retries) and returns what came back.</summary>
        Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken);
    }

    /// <summary>An HTTP request for <see cref="IHttp"/>.</summary>
    public sealed class HttpRequest
    {
        /// <summary>Creates a request.</summary>
        public HttpRequest(string method, string url)
        {
            if (string.IsNullOrEmpty(method)) throw new ArgumentNullException(nameof(method));
            if (string.IsNullOrEmpty(url)) throw new ArgumentNullException(nameof(url));
            Method = method.ToUpperInvariant();
            Url = url;
        }

        /// <summary>The HTTP method, upper case.</summary>
        public string Method { get; }

        /// <summary>The absolute URL.</summary>
        public string Url { get; }

        /// <summary>Request headers (names compared case-insensitively).</summary>
        public IDictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The body, or null for none.</summary>
        public byte[] Body { get; set; }

        /// <summary>How long to wait for the whole response.</summary>
        public int TimeoutSeconds { get; set; } = 15;

        /// <summary>A GET request.</summary>
        public static HttpRequest Get(string url)
        {
            return new HttpRequest("GET", url);
        }

        /// <summary>Sets a header and returns this request.</summary>
        public HttpRequest WithHeader(string name, string value)
        {
            Headers[name] = value;
            return this;
        }

        /// <summary>Sets a UTF-8 JSON body (and its content type) and returns this request.</summary>
        public HttpRequest WithJsonBody(string json)
        {
            Body = json == null ? null : Encoding.UTF8.GetBytes(json);
            Headers["Content-Type"] = "application/json";
            return this;
        }

        /// <summary>A copy of this request, headers included.</summary>
        public HttpRequest Clone()
        {
            var copy = new HttpRequest(Method, Url) { Body = Body, TimeoutSeconds = TimeoutSeconds };
            foreach (var h in Headers) copy.Headers[h.Key] = h.Value;
            return copy;
        }
    }

    /// <summary>What came back for an <see cref="HttpRequest"/>.</summary>
    public sealed class HttpResponse
    {
        private static readonly IReadOnlyDictionary<string, string> NoHeaders =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Creates a response.</summary>
        public HttpResponse(int status, byte[] body, IReadOnlyDictionary<string, string> headers = null)
        {
            Status = status;
            Body = body ?? Array.Empty<byte>();
            Headers = headers ?? NoHeaders;
        }

        /// <summary>The HTTP status, or 0 when no response was received.</summary>
        public int Status { get; }

        /// <summary>The response body (empty, never null).</summary>
        public byte[] Body { get; }

        /// <summary>Response headers (look them up with <see cref="GetHeader"/>, which ignores case).</summary>
        public IReadOnlyDictionary<string, string> Headers { get; }

        /// <summary>The transport error when <see cref="Status"/> is 0.</summary>
        public string TransportError { get; private set; }

        /// <summary>True when the request timed out.</summary>
        public bool TimedOut { get; private set; }

        /// <summary>True when no response was received.</summary>
        public bool IsTransportFailure => Status == 0;

        /// <summary>True for a 2xx status.</summary>
        public bool IsSuccess => Status >= 200 && Status <= 299;

        /// <summary>The body decoded as UTF-8.</summary>
        public string Text => Body.Length == 0 ? string.Empty : Encoding.UTF8.GetString(Body);

        /// <summary>A header's value, or null. Names are compared case-insensitively.</summary>
        public string GetHeader(string name)
        {
            if (Headers.TryGetValue(name, out var v)) return v;
            foreach (var h in Headers)
            {
                if (string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)) return h.Value;
            }

            return null;
        }

        /// <summary>A response for a request that got no answer.</summary>
        public static HttpResponse Failed(string error, bool timedOut = false)
        {
            return new HttpResponse(0, null) { TransportError = error ?? "network error", TimedOut = timedOut };
        }
    }
}
