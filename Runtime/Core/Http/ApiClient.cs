using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Whether a request carries the player's Firebase ID token.</summary>
    public enum AuthMode
    {
        /// <summary>Send <c>Authorization: Bearer &lt;token&gt;</c>; without a signed-in player nothing is sent.</summary>
        Required,

        /// <summary>Send no token (public routes, the CDN).</summary>
        None,
    }

    /// <summary>Settings for an <see cref="ApiClient"/>.</summary>
    public sealed class ApiClientOptions
    {
        /// <summary>When failed requests are retried. Defaults to <see cref="RetryPolicy.Default"/>.</summary>
        public RetryPolicy Retry { get; set; } = RetryPolicy.Default;

        /// <summary>The timeout for each attempt.</summary>
        public int TimeoutSeconds { get; set; } = 15;

        /// <summary>
        /// Send <see cref="ContractVersion.HeaderName"/> on every call. The Unity layer turns this off in WebGL
        /// builds, where a header the gateway's CORS rules don't list would fail the browser's preflight.
        /// </summary>
        public bool SendContractHeader { get; set; } = true;

        /// <summary>
        /// Reads the contract version on every answer and warns once when the SDK should be updated. Defaults to
        /// <see cref="ContractVersion.Shared"/>.
        /// </summary>
        public ContractWatch Contract { get; set; }

        /// <summary>Waits between retries. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }

        /// <summary>The clock, for <c>Retry-After</c> dates. Defaults to <see cref="DateTimeOffset.UtcNow"/>.</summary>
        public Func<DateTimeOffset> Clock { get; set; }

        /// <summary>Jitter for backoff, a number in [0, 1). Defaults to a random number.</summary>
        public Func<double> Jitter { get; set; }
    }

    /// <summary>
    /// Sends requests to Plaiful the way every SDK module needs: a fresh token per call, one forced token refresh
    /// and one retry on <c>401</c>, retries for transient failures, and errors mapped to
    /// <see cref="PlaifulError"/>. Never throws for network, configuration or sign-in failures.
    /// </summary>
    public sealed class ApiClient
    {
        private static readonly Regex CodeLike = new Regex("^[a-z0-9_.-]+$", RegexOptions.CultureInvariant);
        private readonly IHttp _http;
        private readonly ApiClientOptions _options;
        private readonly Random _random = new Random();

        /// <summary>Creates a client.</summary>
        /// <param name="http">The transport.</param>
        /// <param name="tokens">Supplies the player's token for <see cref="AuthMode.Required"/> calls; may be set later.</param>
        /// <param name="options">Retry and timeout settings.</param>
        public ApiClient(IHttp http, ITokenProvider tokens = null, ApiClientOptions options = null)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            Tokens = tokens;
            _options = options ?? new ApiClientOptions();
        }

        /// <summary>The token provider used for authenticated calls. Null until the game signs a player in.</summary>
        public ITokenProvider Tokens { get; set; }

        /// <summary>The watch every answer's contract version goes to (<see cref="ContractWatch.Last"/> is the latest).</summary>
        public ContractWatch Contract => _options.Contract ?? ContractVersion.Shared;

        /// <summary>GETs a URL and parses the JSON body.</summary>
        public Task<PlaifulResult<JToken>> GetJsonAsync(string url, AuthMode auth = AuthMode.Required, CancellationToken cancellationToken = default)
        {
            return SendJsonAsync("GET", url, null, auth, cancellationToken);
        }

        /// <summary>Sends a JSON request and parses the JSON reply. An empty reply is a JSON null.</summary>
        public Task<PlaifulResult<JToken>> SendJsonAsync(
            string method, string url, JToken body = null, AuthMode auth = AuthMode.Required, CancellationToken cancellationToken = default)
        {
            return SendJsonAsync(method, url, body, auth, null, cancellationToken);
        }

        /// <summary>Sends a JSON request with its own retry policy (null uses the client's) and parses the JSON reply.</summary>
        public async Task<PlaifulResult<JToken>> SendJsonAsync(string method, string url, JToken body, AuthMode auth, RetryPolicy retry, CancellationToken cancellationToken)
        {
            var request = new HttpRequest(method, url);
            if (body != null) request.WithJsonBody(body.ToString(Formatting.None));
            var sent = await SendAsync(request, auth, retry, cancellationToken);
            if (!sent.Ok) return sent.AsFailure<JToken>();
            var text = sent.Value.Text;
            if (string.IsNullOrWhiteSpace(text)) return PlaifulResult<JToken>.Success(JValue.CreateNull(), sent.Status);
            try
            {
                return PlaifulResult<JToken>.Success(JToken.Parse(text), sent.Status);
            }
            catch (JsonException)
            {
                return PlaifulResult<JToken>.Failure(PlaifulError.InvalidResponse(sent.Status, "The reply from " + Describe(url) + " isn't JSON."));
            }
        }

        /// <summary>
        /// Sends a request with the platform's rules and returns the raw response. Any status outside 2xx is a failure,
        /// except <c>304 Not Modified</c> to a request that carries <c>If-None-Match</c> (a success with status 304).
        /// </summary>
        public Task<PlaifulResult<HttpResponse>> SendAsync(HttpRequest request, AuthMode auth = AuthMode.Required, CancellationToken cancellationToken = default)
        {
            return SendAsync(request, auth, null, cancellationToken);
        }

        /// <summary>
        /// Like <see cref="SendAsync(HttpRequest, AuthMode, CancellationToken)"/>, with its own retry policy
        /// (for example to retry an idempotent POST on <c>429</c>). Null uses the client's policy.
        /// </summary>
        public async Task<PlaifulResult<HttpResponse>> SendAsync(HttpRequest request, AuthMode auth, RetryPolicy retry, CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var policy = retry ?? _options.Retry;
            if (auth == AuthMode.Required && Tokens == null)
            {
                return PlaifulResult<HttpResponse>.Failure(PlaifulError.NotConfigured("No token provider is set: sign a player in before calling " + Describe(request.Url) + "."));
            }

            var refreshed = false;
            var retries = 0;
            while (true)
            {
                if (cancellationToken.IsCancellationRequested) return PlaifulResult<HttpResponse>.Failure(PlaifulError.Cancelled());

                var attempt = request.Clone();
                attempt.TimeoutSeconds = request.TimeoutSeconds > 0 ? request.TimeoutSeconds : _options.TimeoutSeconds;
                if (!attempt.Headers.ContainsKey("Accept")) attempt.Headers["Accept"] = "application/json";
                if (_options.SendContractHeader) attempt.Headers[ContractVersion.HeaderName] = ContractVersion.Current;
                if (auth == AuthMode.Required)
                {
                    string token;
                    try
                    {
                        token = await Tokens.GetTokenAsync(refreshed);
                    }
                    catch (PlaifulTokenException e)
                    {
                        return PlaifulResult<HttpResponse>.Failure(e.Error);
                    }
                    catch (Exception e)
                    {
                        return PlaifulResult<HttpResponse>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "token_unavailable", "Couldn't get a sign-in token: " + e.Message));
                    }

                    if (string.IsNullOrEmpty(token))
                    {
                        return PlaifulResult<HttpResponse>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in."));
                    }

                    attempt.Headers["Authorization"] = "Bearer " + token;
                }

                HttpResponse response;
                try
                {
                    response = await _http.SendAsync(attempt, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return PlaifulResult<HttpResponse>.Failure(PlaifulError.Cancelled());
                }
                catch (Exception e)
                {
                    response = HttpResponse.Failed(e.Message);
                }

                if (cancellationToken.IsCancellationRequested) return PlaifulResult<HttpResponse>.Failure(PlaifulError.Cancelled());
                response = response ?? HttpResponse.Failed("no response");
                Contract.Observe(response);

                // A rejected token: refresh it once and try again. A second 401 is reported.
                if (auth == AuthMode.Required && !refreshed && response.Status == 401)
                {
                    refreshed = true;
                    continue;
                }

                var now = Now();
                if (policy != null && policy.ShouldRetry(request.Method, response, retries, now))
                {
                    var delay = policy.GetDelay(retries, response, now, NextJitter());
                    retries++;
                    try
                    {
                        await Wait(delay, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return PlaifulResult<HttpResponse>.Failure(PlaifulError.Cancelled());
                    }

                    continue;
                }

                if (response.IsTransportFailure)
                {
                    var where = Describe(request.Url);
                    return PlaifulResult<HttpResponse>.Failure(response.TimedOut
                        ? PlaifulError.Timeout("The request to " + where + " timed out.")
                        : PlaifulError.Network("Couldn't reach " + where + " (" + response.TransportError + ")."));
                }

                // A conditional request (If-None-Match) answered "unchanged": the caller serves its kept copy.
                if (response.Status == 304 && request.Headers.ContainsKey("If-None-Match"))
                {
                    return PlaifulResult<HttpResponse>.Success(response, 304);
                }

                if (!response.IsSuccess) return PlaifulResult<HttpResponse>.Failure(ErrorFrom(response));
                return PlaifulResult<HttpResponse>.Success(response, response.Status);
            }
        }

        /// <summary>
        /// Builds the error for a non-2xx response, reading the platform's error bodies: <c>{ "error": "code" }</c>,
        /// <c>{ "error": "text", "code": "code" }</c>, <c>{ "error": { "code", "message" } }</c> and
        /// <c>{ "message": "text" }</c>.
        /// </summary>
        public static PlaifulError ErrorFrom(HttpResponse response)
        {
            string serverCode = null;
            string message = null;
            JObject details = null;
            try
            {
                if (JToken.Parse(response.Text) is JObject o)
                {
                    details = o;
                    if (o["code"] is JValue c && c.Type == JTokenType.String) serverCode = (string)c;
                    var error = o["error"];
                    if (error is JObject eo)
                    {
                        serverCode = serverCode ?? (string)eo["code"];
                        message = (string)eo["message"];
                    }
                    else if (error != null && error.Type == JTokenType.String)
                    {
                        var s = (string)error;
                        if (serverCode == null && CodeLike.IsMatch(s)) serverCode = s;
                        else message = s;
                    }

                    if (message == null && o["message"] != null && o["message"].Type == JTokenType.String) message = (string)o["message"];
                }
            }
            catch (JsonException)
            {
                var text = response.Text;
                if (!string.IsNullOrWhiteSpace(text)) message = text.Length > 300 ? text.Substring(0, 300) : text;
            }

            if (message == null) message = "The server answered " + response.Status + (serverCode != null ? " (" + serverCode + ")." : ".");
            return PlaifulError.FromStatus(response.Status, serverCode, message, details);
        }

        private DateTimeOffset Now()
        {
            return _options.Clock != null ? _options.Clock() : DateTimeOffset.UtcNow;
        }

        private double NextJitter()
        {
            if (_options.Jitter != null) return _options.Jitter();
            lock (_random) return _random.NextDouble();
        }

        private Task Wait(TimeSpan delay, CancellationToken cancellationToken)
        {
            return _options.Delay != null ? _options.Delay(delay, cancellationToken) : Task.Delay(delay, cancellationToken);
        }

        private static string Describe(string url)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) return uri.Host + uri.AbsolutePath;
            return url;
        }
    }
}
