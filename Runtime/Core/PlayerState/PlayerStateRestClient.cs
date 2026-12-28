using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The player-state routes on the product's own gateway, with the player's Firebase ID token (the player is the
    /// token's, never sent): the bundle and section reads, client writes, actions, attempts and progression. Replies are
    /// read with dates left as text. Writes that carry a request id (actions, attempt starts, commits) and finishes are
    /// safe to send twice, so they're retried on no answer, <c>429</c> and <c>5xx</c> like reads.
    /// </summary>
    public sealed class PlayerStateRestClient
    {
        /// <summary>The longest request id the server takes.</summary>
        public const int MaxRequestIdChars = 64;

        private static readonly RetryPolicy WriteRetry = new RetryPolicy { RetryWrites = true };
        private static readonly Regex SectionId = new Regex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant);
        private static readonly Regex ActionId = new Regex("^[a-z0-9][a-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant);
        private static readonly Regex RequestId = new Regex("^[A-Za-z0-9_.:-]{1,64}$", RegexOptions.CultureInvariant);
        private readonly ApiClient _api;
        private readonly string _game;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="apiBaseUrl">The product's gateway; null leaves every call not configured.</param>
        public PlayerStateRestClient(ApiClient api, string apiBaseUrl)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            var b = ConfigValues.CleanUrl(apiBaseUrl);
            _game = b == null ? null : b + "/game";
        }

        /// <summary>The bundle's route (<c>{apiBaseUrl}/game/player-state</c>), or null when not configured.</summary>
        public string Endpoint => _game == null ? null : _game + "/player-state";

        /// <summary>True when the gateway is configured.</summary>
        public bool IsConfigured => _game != null;

        /// <summary>The client underneath.</summary>
        public ApiClient Api => _api;

        /// <summary>True for a section id the SDK sends.</summary>
        public static bool IsSectionId(string id)
        {
            return id != null && SectionId.IsMatch(id);
        }

        /// <summary>True for an action id (or attempt kind, or event type) the SDK sends: lower case, digits, <c>_ . -</c>.</summary>
        public static bool IsActionId(string id)
        {
            return id != null && ActionId.IsMatch(id);
        }

        /// <summary>True for a request id the server takes (1 to 64 letters, digits and <c>_ . : -</c>).</summary>
        public static bool IsRequestId(string id)
        {
            return id != null && RequestId.IsMatch(id);
        }

        /// <summary>A new request id: <paramref name="prefix"/>, the time and 80 random bits.</summary>
        public static string NewRequestId(string prefix = "rq_")
        {
            return CreationsClient.NewId(prefix);
        }

        /// <summary>
        /// <c>GET /game/player-state</c> (one page): the raw answer, so the caller reads its <c>ETag</c>. A <c>304</c> to
        /// <paramref name="ifNoneMatch"/> is a success with status 304. <paramref name="next"/>: the previous page's
        /// <c>next</c>.
        /// </summary>
        public Task<PlaifulResult<HttpResponse>> GetBundlePageAsync(string ifNoneMatch, string next, int timeoutSeconds, RetryPolicy retry, CancellationToken cancellationToken = default)
        {
            if (_game == null) return Task.FromResult(PlaifulResult<HttpResponse>.Failure(PlayerStateErrors.Missing()));
            var url = Endpoint + (string.IsNullOrEmpty(next) ? string.Empty : "?next=" + Uri.EscapeDataString(next));
            var request = new HttpRequest("GET", url);
            if (timeoutSeconds > 0) request.TimeoutSeconds = timeoutSeconds;
            if (!string.IsNullOrEmpty(ifNoneMatch)) request.Headers["If-None-Match"] = ifNoneMatch;
            return _api.SendAsync(request, AuthMode.Required, retry, cancellationToken);
        }

        /// <summary><c>GET /game/player-state/{section}</c>.</summary>
        public Task<PlaifulResult<JToken>> GetSectionAsync(string section, CancellationToken cancellationToken = default)
        {
            if (!IsSectionId(section)) return Bad("section is a section id (letters, digits, _ . -).");
            return Send("GET", "/player-state/" + Uri.EscapeDataString(section), null, cancellationToken);
        }

        /// <summary><c>PUT /game/player-state/{section}</c> <c>{value, expected_version}</c> (client sections only).</summary>
        public Task<PlaifulResult<JToken>> PutSectionAsync(string section, JToken value, long expectedVersion, CancellationToken cancellationToken = default)
        {
            if (!IsSectionId(section)) return Bad("section is a section id (letters, digits, _ . -).");
            var body = new JObject { ["value"] = value?.DeepClone() ?? JValue.CreateNull(), ["expected_version"] = expectedVersion };
            return Send("PUT", "/player-state/" + Uri.EscapeDataString(section), body, cancellationToken);
        }

        /// <summary><c>PUT /game/player-state/{section}/{record_id}</c> <c>{value, expected_version}</c> (client collections).</summary>
        public Task<PlaifulResult<JToken>> PutRecordAsync(string section, string recordId, JToken value, long expectedVersion, CancellationToken cancellationToken = default)
        {
            if (!IsSectionId(section)) return Bad("section is a section id (letters, digits, _ . -).");
            if (!IsRecordId(recordId)) return Bad("record_id: 1 to 128 characters, no / or spaces.");
            var body = new JObject { ["value"] = value?.DeepClone() ?? JValue.CreateNull(), ["expected_version"] = expectedVersion };
            return Send("PUT", "/player-state/" + Uri.EscapeDataString(section) + "/" + Uri.EscapeDataString(recordId), body, cancellationToken);
        }

        /// <summary><c>DELETE /game/player-state/{section}/{record_id}?expected_version=</c> (client collections).</summary>
        public Task<PlaifulResult<JToken>> DeleteRecordAsync(string section, string recordId, long expectedVersion, CancellationToken cancellationToken = default)
        {
            if (!IsSectionId(section)) return Bad("section is a section id (letters, digits, _ . -).");
            if (!IsRecordId(recordId)) return Bad("record_id: 1 to 128 characters, no / or spaces.");
            var path = "/player-state/" + Uri.EscapeDataString(section) + "/" + Uri.EscapeDataString(recordId) + "?expected_version=" + expectedVersion;
            return Send("DELETE", path, null, cancellationToken);
        }

        /// <summary><c>POST /game/actions/{action_id}</c> <c>{inputs, request_id}</c>.</summary>
        public Task<PlaifulResult<JToken>> PostActionAsync(string actionId, JObject inputs, string requestId, CancellationToken cancellationToken = default)
        {
            if (!IsActionId(actionId)) return Bad("action_id is lower case letters, digits and _ . - (skill.fuse).");
            if (!IsRequestId(requestId)) return Bad("request_id: 1 to 64 letters, digits and _ . : -.");
            var body = new JObject { ["inputs"] = inputs ?? new JObject(), ["request_id"] = requestId };
            return Send("POST", "/actions/" + Uri.EscapeDataString(actionId), body, cancellationToken);
        }

        /// <summary><c>POST /game/attempts/start</c> <c>{kind, target_id, request_id}</c>.</summary>
        public Task<PlaifulResult<JToken>> StartAttemptAsync(string kind, string targetId, string requestId, CancellationToken cancellationToken = default)
        {
            if (!IsActionId(kind)) return Bad("kind is one of the game's attempt kinds (lower case letters, digits and _ . -).");
            if (string.IsNullOrEmpty(targetId) || targetId.Length > 128) return Bad("target_id is the target's id (1 to 128 characters).");
            if (!IsRequestId(requestId)) return Bad("request_id: 1 to 64 letters, digits and _ . : -.");
            var body = new JObject { ["kind"] = kind, ["target_id"] = targetId, ["request_id"] = requestId };
            return Send("POST", "/attempts/start", body, cancellationToken);
        }

        /// <summary><c>POST /game/attempts/finish</c> <c>{attempt_id, success}</c> (the server pays a finish once, so a replay is safe).</summary>
        public Task<PlaifulResult<JToken>> FinishAttemptAsync(string attemptId, bool success, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(attemptId) || attemptId.Length > 128) return Bad("attempt_id is the attempt's id.");
            var body = new JObject { ["attempt_id"] = attemptId, ["success"] = success };
            return Send("POST", "/attempts/finish", body, cancellationToken);
        }

        /// <summary><c>GET /game/progression</c>.</summary>
        public Task<PlaifulResult<JToken>> GetProgressionAsync(CancellationToken cancellationToken = default)
        {
            return Send("GET", "/progression", null, cancellationToken);
        }

        /// <summary><c>POST /game/progression/commit</c> <c>{request_id, events}</c>.</summary>
        public Task<PlaifulResult<JToken>> CommitProgressionAsync(string requestId, JArray events, CancellationToken cancellationToken = default)
        {
            if (!IsRequestId(requestId)) return Bad("request_id: 1 to 64 letters, digits and _ . : -.");
            if (events == null || events.Count == 0) return Bad("A commit has at least one event.");
            var body = new JObject { ["request_id"] = requestId, ["events"] = events };
            return Send("POST", "/progression/commit", body, cancellationToken);
        }

        internal static bool IsRecordId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 128) return false;
            foreach (var c in id)
            {
                if (c == '/' || char.IsWhiteSpace(c) || char.IsControl(c)) return false;
            }

            return true;
        }

        private async Task<PlaifulResult<JToken>> Send(string method, string path, JToken body, CancellationToken cancellationToken)
        {
            if (_game == null) return PlaifulResult<JToken>.Failure(PlayerStateErrors.Missing());
            var request = new HttpRequest(method, _game + path);
            if (body != null) request.WithJsonBody(body.ToString(Formatting.None));
            var sent = await _api.SendAsync(request, AuthMode.Required, method == "GET" ? null : WriteRetry, cancellationToken);
            if (!sent.Ok) return sent.AsFailure<JToken>();
            var text = sent.Value.Text;
            if (string.IsNullOrWhiteSpace(text)) return PlaifulResult<JToken>.Success(new JObject(), sent.Status);
            var parsed = PlayerStateJson.Parse(text);
            return parsed != null
                ? PlaifulResult<JToken>.Success(parsed, sent.Status)
                : PlaifulResult<JToken>.Failure(PlaifulError.InvalidResponse(sent.Status, "The reply from " + path + " isn't JSON."));
        }

        private static Task<PlaifulResult<JToken>> Bad(string message)
        {
            return Task.FromResult(PlaifulResult<JToken>.Failure(PlayerStateErrors.InvalidRequestError(message)));
        }
    }
}
