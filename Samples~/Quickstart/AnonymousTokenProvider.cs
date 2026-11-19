using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// A stand-in sign-in for the quickstart: an anonymous player in the product's game Firebase project, over
    /// Firebase Auth's REST API. Content reads accept any valid token from that project; the player profile and the
    /// live socket don't accept anonymous players. The SDK's own sign-in (Google and the rest) comes with
    /// Plaiful.Auth; use that in a game.
    /// </summary>
    /// <remarks>Needs Anonymous sign-in turned on in the Firebase console (Authentication > Sign-in method).</remarks>
    public sealed class AnonymousTokenProvider : ITokenProvider
    {
        private readonly string _webApiKey;
        private readonly IHttp _http;
        private string _idToken;
        private string _refreshToken;
        private DateTime _expiresUtc;

        /// <summary>Creates a provider for the project that <paramref name="webApiKey"/> belongs to.</summary>
        public AnonymousTokenProvider(string webApiKey, IHttp http = null)
        {
            _webApiKey = webApiKey ?? throw new ArgumentNullException(nameof(webApiKey));
            _http = http ?? new UnityHttp();
        }

        /// <inheritdoc />
        public string Uid { get; private set; }

        /// <summary>Signs a new anonymous player in.</summary>
        public async Task<PlaifulResult<string>> SignInAsync()
        {
            var r = await PostJson("https://identitytoolkit.googleapis.com/v1/accounts:signUp?key=" + Uri.EscapeDataString(_webApiKey),
                "{\"returnSecureToken\":true}", "application/json");
            if (!r.Ok) return r.AsFailure<string>();
            _idToken = (string)r.Value["idToken"];
            _refreshToken = (string)r.Value["refreshToken"];
            Uid = (string)r.Value["localId"];
            _expiresUtc = DateTime.UtcNow.AddSeconds(((int?)r.Value["expiresIn"] ?? 3600) - 60);
            return PlaifulResult<string>.Success(Uid);
        }

        /// <inheritdoc />
        public async Task<string> GetTokenAsync(bool forceRefresh)
        {
            if (_refreshToken == null) return null;
            if (!forceRefresh && _idToken != null && DateTime.UtcNow < _expiresUtc) return _idToken;
            var r = await PostJson("https://securetoken.googleapis.com/v1/token?key=" + Uri.EscapeDataString(_webApiKey),
                "grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(_refreshToken), "application/x-www-form-urlencoded");
            if (!r.Ok) return null;
            _idToken = (string)r.Value["id_token"];
            _refreshToken = (string)r.Value["refresh_token"] ?? _refreshToken;
            _expiresUtc = DateTime.UtcNow.AddSeconds(((int?)r.Value["expires_in"] ?? 3600) - 60);
            return _idToken;
        }

        private async Task<PlaifulResult<JObject>> PostJson(string url, string body, string contentType)
        {
            var request = new HttpRequest("POST", url) { Body = Encoding.UTF8.GetBytes(body) };
            request.Headers["Content-Type"] = contentType;
            var api = new ApiClient(_http, null, new ApiClientOptions { SendContractHeader = false, Delay = MainThreadDispatcher.Delay });
            var sent = await api.SendAsync(request, AuthMode.None, CancellationToken.None);
            if (!sent.Ok) return sent.AsFailure<JObject>();
            try
            {
                return PlaifulResult<JObject>.Success(JObject.Parse(sent.Value.Text));
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return PlaifulResult<JObject>.Failure(PlaifulError.InvalidResponse(sent.Status, "Firebase's reply isn't JSON."));
            }
        }
    }
}
