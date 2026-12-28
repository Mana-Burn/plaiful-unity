using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The player's session lease (one device at a time) on the product's own gateway (provision v24 and later), with
    /// the player's Firebase ID token; the player is the token's, never sent. Each call is safe to send twice (a device
    /// reclaiming its own lease isn't a takeover), so one retry covers a dropped connection or a <c>5xx</c>; a
    /// <c>429</c> with <c>Retry-After</c> is reported, never waited for. <see cref="SessionKeeper"/> runs the heartbeat.
    /// </summary>
    public sealed class SessionRestClient
    {
        private static readonly RetryPolicy Retry = new RetryPolicy { RetryWrites = true, MaxRetries = 1, MaxRetryAfter = TimeSpan.Zero };
        private readonly ApiClient _api;
        private readonly string _root;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="apiBaseUrl">The product's gateway; null leaves every call not configured.</param>
        public SessionRestClient(ApiClient api, string apiBaseUrl)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            var b = ConfigValues.CleanUrl(apiBaseUrl);
            _root = b == null ? null : b + "/game/session";
        }

        /// <summary>The route (<c>{apiBaseUrl}/game/session</c>), or null when not configured.</summary>
        public string Endpoint => _root;

        /// <summary>
        /// <c>POST /game/session/claim</c>. <c>409 session_already_active</c> (<see cref="SessionErrors.LastSeenSeconds"/>):
        /// another device plays; claim again with <paramref name="takeover"/> to play here. <c>429
        /// session_takeover_rate_limited</c> (<see cref="SessionErrors.RetryAfterSeconds"/>).
        /// </summary>
        /// <param name="deviceId">This install's id (<see cref="SessionDeviceIds"/>). A credential: send it only here.</param>
        /// <param name="clientVersion">The game's version (64 characters kept), or null.</param>
        /// <param name="takeover">Move the lease from another device to this one.</param>
        /// <param name="cancellationToken">Cancels the call.</param>
        public async Task<PlaifulResult<SessionLease>> ClaimAsync(string deviceId, string clientVersion, bool takeover, CancellationToken cancellationToken = default)
        {
            if (!SessionDeviceIds.IsValid(deviceId))
            {
                return PlaifulResult<SessionLease>.Failure(new PlaifulError(PlaifulErrorCode.BadRequest, 0, SessionErrors.InvalidRequest, "device_id: 8 to 128 printable characters, no spaces."));
            }

            var body = new JObject { ["device_id"] = deviceId };
            if (!string.IsNullOrEmpty(clientVersion)) body["client_version"] = clientVersion.Length > 64 ? clientVersion.Substring(0, 64) : clientVersion;
            body["takeover"] = takeover;
            var r = await Send("POST", "/claim", body, cancellationToken);
            if (!r.Ok) return r.AsFailure<SessionLease>();
            var lease = SessionLease.Read(r.Value, takeover);
            if (string.IsNullOrEmpty(lease.SessionId)) return PlaifulResult<SessionLease>.Failure(PlaifulError.InvalidResponse(r.Status, "The claim's reply has no session_id."));
            return PlaifulResult<SessionLease>.Success(lease, r.Status);
        }

        /// <summary>
        /// <c>POST /game/session/heartbeat</c>. <c>409 session_superseded</c>: another device took the lease;
        /// <c>404 session_not_found</c>: no lease, claim again.
        /// </summary>
        public async Task<PlaifulResult<SessionHeartbeat>> HeartbeatAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(sessionId)) return PlaifulResult<SessionHeartbeat>.Failure(new PlaifulError(PlaifulErrorCode.BadRequest, 0, SessionErrors.InvalidRequest, "No session_id: claim first."));
            var r = await Send("POST", "/heartbeat", new JObject { ["session_id"] = sessionId }, cancellationToken);
            return r.Ok ? PlaifulResult<SessionHeartbeat>.Success(SessionHeartbeat.Read(r.Value), r.Status) : r.AsFailure<SessionHeartbeat>();
        }

        /// <summary><c>POST /game/session/release</c>: gives the lease back (ok also when this device no longer holds it).</summary>
        public async Task<PlaifulResult<bool>> ReleaseAsync(string sessionId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(sessionId)) return PlaifulResult<bool>.Success(true, 0);
            var r = await Send("POST", "/release", new JObject { ["session_id"] = sessionId }, cancellationToken);
            return r.Ok ? PlaifulResult<bool>.Success(true, r.Status) : r.AsFailure<bool>();
        }

        /// <summary><c>GET /game/session</c>: the player's lease as the server has it (<paramref name="deviceId"/> sets <see cref="SessionStatus.IsThisDevice"/>; it isn't sent).</summary>
        public async Task<PlaifulResult<SessionStatus>> StatusAsync(string deviceId = null, CancellationToken cancellationToken = default)
        {
            var r = await Send("GET", string.Empty, null, cancellationToken);
            return r.Ok ? PlaifulResult<SessionStatus>.Success(SessionStatus.Read(r.Value, deviceId), r.Status) : r.AsFailure<SessionStatus>();
        }

        private Task<PlaifulResult<JToken>> Send(string method, string path, JToken body, CancellationToken cancellationToken)
        {
            if (_root == null)
            {
                return Task.FromResult(PlaifulResult<JToken>.Failure(PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config.")));
            }

            return _api.SendJsonAsync(method, _root + path, body, AuthMode.Required, method == "GET" ? null : Retry, cancellationToken);
        }
    }
}
