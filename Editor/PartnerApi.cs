using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk.Editor
{
    /// <summary>A sign-in attempt started with <see cref="PartnerApi.StartLoginAsync"/>.</summary>
    internal sealed class LoginStart
    {
        public string DeviceCode;
        public string UserCode;
        public string VerificationUrl;
        public int ExpiresInSeconds;
        public int IntervalSeconds;
    }

    /// <summary>One poll of a sign-in attempt.</summary>
    internal sealed class LoginPoll
    {
        public bool Approved;
        public string Token;
        public string Email;
        public DateTime ExpiresAtUtc;
        public int IntervalSeconds;
    }

    /// <summary>A product the signed-in person may use.</summary>
    internal sealed class ProductAccess
    {
        public string ProductId;
        public string Role;
        public string Status;
    }

    /// <summary>The signed-in person.</summary>
    internal sealed class WhoAmI
    {
        public string Email;
        public bool Staff;
        public DateTime? SessionExpiresUtc;
        public List<ProductAccess> Products = new List<ProductAccess>();
    }

    /// <summary>What <c>GET /partner/{product}/game</c> returns for the game client.</summary>
    internal sealed class GameClientInfo
    {
        public JObject ClientConfig;
        public string AnalyticsIngestKey;
        public string AnalyticsIngestKeyNote;
        public string Environment;
    }

    /// <summary>A SmartBuilder agent of the product.</summary>
    internal sealed class AgentInfo
    {
        public string Name;
        public string DisplayName;
    }

    /// <summary>
    /// The Plaiful partner API, as the <c>plaiful</c> CLI uses it: the device-approval sign-in
    /// (<c>/partner/cli-login</c>), <c>whoami</c>, the product's game client configuration and its agents.
    /// </summary>
    internal sealed class PartnerApi
    {
        /// <summary>The partner API the <c>plaiful</c> CLI uses by default.</summary>
        public const string DefaultUrl = "https://p2rfkd5mn8.execute-api.us-west-1.amazonaws.com";

        private readonly ApiClient _api;
        private readonly string _token;

        public PartnerApi(string baseUrl, string sessionToken, IHttp http = null)
        {
            BaseUrl = ConfigValues.CleanUrl(baseUrl) ?? DefaultUrl;
            _token = sessionToken;
            _api = new ApiClient(http ?? new UnityHttp(), null, new ApiClientOptions { Delay = MainThreadDispatcher.Delay });
        }

        public string BaseUrl { get; }

        public bool HasSession => !string.IsNullOrEmpty(_token);

        public async Task<PlaifulResult<LoginStart>> StartLoginAsync()
        {
            var r = await Send("POST", "/partner/cli-login", new JObject(), false);
            if (!r.Ok) return r.AsFailure<LoginStart>();
            var o = r.Value as JObject ?? new JObject();
            var start = new LoginStart
            {
                DeviceCode = (string)o["device_code"],
                UserCode = (string)o["user_code"],
                VerificationUrl = (string)o["verification_url"],
                ExpiresInSeconds = (int?)o["expires_in"] ?? 600,
                IntervalSeconds = (int?)o["interval"] ?? 3,
            };
            if (string.IsNullOrEmpty(start.DeviceCode) || string.IsNullOrEmpty(start.VerificationUrl))
            {
                return PlaifulResult<LoginStart>.Failure(PlaifulError.InvalidResponse(r.Status, "The sign-in reply had no device code."));
            }

            return PlaifulResult<LoginStart>.Success(start, r.Status);
        }

        public async Task<PlaifulResult<LoginPoll>> PollLoginAsync(string deviceCode)
        {
            var r = await Send("POST", "/partner/cli-login/token", new JObject { ["device_code"] = deviceCode }, false);
            if (!r.Ok) return r.AsFailure<LoginPoll>();
            var o = r.Value as JObject ?? new JObject();
            var poll = new LoginPoll
            {
                Approved = (string)o["status"] == "approved",
                Token = (string)o["token"],
                Email = (string)o["email"],
                IntervalSeconds = (int?)o["interval"] ?? 3,
            };
            if (DateTime.TryParse((string)o["expires_at"], null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var exp))
            {
                poll.ExpiresAtUtc = exp;
            }

            return PlaifulResult<LoginPoll>.Success(poll, r.Status);
        }

        public async Task<PlaifulResult<WhoAmI>> WhoAmIAsync()
        {
            var r = await Send("GET", "/partner/whoami", null, true);
            if (!r.Ok) return r.AsFailure<WhoAmI>();
            var o = r.Value as JObject ?? new JObject();
            var who = new WhoAmI { Email = (string)o["email"], Staff = (bool?)o["staff"] ?? false };
            if (DateTime.TryParse((string)o["session_expires_at"], null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var exp))
            {
                who.SessionExpiresUtc = exp;
            }

            if (o["products"] is JArray products)
            {
                foreach (var p in products)
                {
                    var id = (string)p["product_id"];
                    if (!string.IsNullOrEmpty(id)) who.Products.Add(new ProductAccess { ProductId = id, Role = (string)p["role"], Status = (string)p["status"] });
                }
            }

            return PlaifulResult<WhoAmI>.Success(who, r.Status);
        }

        /// <summary>The product's dev game client configuration (and the dev ingest key, for editors and owners).</summary>
        public async Task<PlaifulResult<GameClientInfo>> GetGameClientAsync(string product)
        {
            var r = await Send("GET", "/partner/" + Uri.EscapeDataString(product) + "/game", null, true);
            if (!r.Ok) return r.AsFailure<GameClientInfo>();
            var o = r.Value as JObject ?? new JObject();
            var info = new GameClientInfo
            {
                ClientConfig = o["client_config"] as JObject,
                AnalyticsIngestKey = (string)o["analytics_ingest_key"],
                AnalyticsIngestKeyNote = (string)o["analytics_ingest_key_note"],
                Environment = (string)o["env"],
            };
            if (info.ClientConfig == null)
            {
                return PlaifulResult<GameClientInfo>.Failure(PlaifulError.InvalidResponse(r.Status, "The partner API's game reply had no client_config."));
            }

            return PlaifulResult<GameClientInfo>.Success(info, r.Status);
        }

        /// <summary>The dev client-config.md the CLI's <c>plaiful docs pull</c> writes (a fallback for the JSON).</summary>
        public async Task<PlaifulResult<string>> GetClientConfigMarkdownAsync(string product)
        {
            var r = await Send("GET", "/partner/" + Uri.EscapeDataString(product) + "/docs?docs=none", null, true);
            if (!r.Ok) return r.AsFailure<string>();
            var content = (string)r.Value?["client_config"]?["content"];
            return string.IsNullOrEmpty(content)
                ? PlaifulResult<string>.Failure(PlaifulError.InvalidResponse(r.Status, "The docs reply had no client configuration."))
                : PlaifulResult<string>.Success(content, r.Status);
        }

        public async Task<PlaifulResult<IReadOnlyList<AgentInfo>>> ListAgentsAsync(string product)
        {
            var r = await Send("GET", "/partner/" + Uri.EscapeDataString(product) + "/agents", null, true);
            if (!r.Ok) return r.AsFailure<IReadOnlyList<AgentInfo>>();
            var list = new List<AgentInfo>();
            if (r.Value?["agents"] is JArray agents)
            {
                foreach (var a in agents)
                {
                    var name = (string)a["name"];
                    if (!string.IsNullOrEmpty(name)) list.Add(new AgentInfo { Name = name, DisplayName = (string)a["display_name"] });
                }
            }

            list.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
            return PlaifulResult<IReadOnlyList<AgentInfo>>.Success(list, r.Status);
        }

        public async Task LogoutAsync()
        {
            if (HasSession) await Send("POST", "/partner/logout", new JObject(), true);
        }

        private async Task<PlaifulResult<JToken>> Send(string method, string path, JObject body, bool withSession)
        {
            var request = new HttpRequest(method, BaseUrl + path);
            if (body != null) request.WithJsonBody(body.ToString(Newtonsoft.Json.Formatting.None));
            if (withSession)
            {
                if (!HasSession) return PlaifulResult<JToken>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "no_session", "Not signed in to Plaiful."));
                request.Headers["Authorization"] = "Bearer " + _token;
            }

            // The session token isn't a Firebase token: it isn't refreshed, so the call goes out as-is.
            var sent = await _api.SendAsync(request, AuthMode.None);
            if (!sent.Ok) return sent.AsFailure<JToken>();
            try
            {
                var text = sent.Value.Text;
                return PlaifulResult<JToken>.Success(string.IsNullOrWhiteSpace(text) ? new JObject() : JToken.Parse(text), sent.Status);
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return PlaifulResult<JToken>.Failure(PlaifulError.InvalidResponse(sent.Status, "The partner API's reply isn't JSON."));
            }
        }
    }
}
