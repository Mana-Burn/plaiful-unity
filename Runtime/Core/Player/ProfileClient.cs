using System;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>What a <see cref="ProfileSaver"/> needs from the profile service.</summary>
    public interface IProfileStore
    {
        /// <summary>Reads the server's copy.</summary>
        Task<PlaifulResult<PlayerProfile>> LoadAsync(CancellationToken cancellationToken = default);

        /// <summary>Saves <paramref name="fields"/> against <paramref name="expectedVersion"/>.</summary>
        Task<PlaifulResult<PlayerProfile>> SaveAsync(long expectedVersion, ProfileFields fields, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// The player's profile on the product's own gateway (<c>GET</c>, <c>POST</c> and <c>PATCH {apiBaseUrl}/game/player-profile</c>,
    /// PLAYER_SERVICE_API.md). A <c>401</c> refreshes the token once; reads (and the create, which never overwrites)
    /// back off on <c>429</c>; a save is never retried automatically. <c>403 not_approved</c> is
    /// <see cref="PlaifulError.IsNotApproved"/>; <c>409 profile_version_conflict</c> is <see cref="PlaifulErrorCode.Conflict"/>.
    /// </summary>
    public sealed class ProfileClient : IProfileStore
    {
        /// <summary>The server code for a profile that doesn't exist yet.</summary>
        public const string NotFoundCode = "profile_not_found";

        /// <summary>The server code for a save that lost to another.</summary>
        public const string ConflictCode = "profile_version_conflict";

        private static readonly RetryPolicy CreateRetry = new RetryPolicy { RetryWrites = true };
        private readonly ApiClient _api;
        private readonly string _endpoint;
        private readonly Func<string> _uid;
        private readonly string _product;
        private readonly string _authProjectId;

        /// <summary>Creates a client.</summary>
        /// <param name="api">Sends the requests with the player's token.</param>
        /// <param name="apiBaseUrl">The product's gateway; null leaves every call not configured.</param>
        /// <param name="uid">The signed-in uid, checked against the reply's <c>player_id</c>; null skips the check.</param>
        /// <param name="product">The product id, checked against the reply; null skips.</param>
        /// <param name="authProjectId">The game's Firebase project, checked against the reply; null skips.</param>
        public ProfileClient(ApiClient api, string apiBaseUrl, Func<string> uid = null, string product = null, string authProjectId = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            var b = ConfigValues.CleanUrl(apiBaseUrl);
            _endpoint = b == null ? null : b + "/game/player-profile";
            _uid = uid;
            _product = ConfigValues.Clean(product);
            _authProjectId = ConfigValues.Clean(authProjectId);
        }

        /// <summary>The profile route, or null when not configured.</summary>
        public string Endpoint => _endpoint;

        /// <summary><c>GET</c>: the player's profile. A first-time player is <see cref="PlaifulErrorCode.NotFound"/> (<see cref="NotFoundCode"/>).</summary>
        public Task<PlaifulResult<PlayerProfile>> LoadAsync(CancellationToken cancellationToken = default)
        {
            return Call("GET", null, null, cancellationToken);
        }

        /// <summary><c>POST</c>: creates the profile (with optional initial fields), or returns it if it already exists.</summary>
        public Task<PlaifulResult<PlayerProfile>> CreateAsync(ProfileFields initial = null, CancellationToken cancellationToken = default)
        {
            return Call("POST", (initial ?? new ProfileFields()).ToJson(), CreateRetry, cancellationToken);
        }

        /// <summary>Loads the profile, creating it once only when the server says <c>404 profile_not_found</c>.</summary>
        public async Task<PlaifulResult<PlayerProfile>> LoadOrCreateAsync(ProfileFields initial = null, CancellationToken cancellationToken = default)
        {
            var r = await LoadAsync(cancellationToken);
            if (!r.Ok && IsMissingProfile(r.Error)) return await CreateAsync(initial, cancellationToken);
            return r;
        }

        /// <summary>
        /// <c>PATCH</c> with <c>expected_version</c>. A conflict (<c>409</c>) means another save won: reload, don't
        /// overwrite. A timeout's outcome is unknown: reload before saving again.
        /// </summary>
        public Task<PlaifulResult<PlayerProfile>> SaveAsync(long expectedVersion, ProfileFields fields, CancellationToken cancellationToken = default)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            if (fields.IsEmpty) throw new ArgumentException("A save needs at least one field.", nameof(fields));
            return Call("PATCH", fields.ToJson(expectedVersion), null, cancellationToken);
        }

        /// <summary>True for the server's "no profile yet" (and only that: a missing route is a different 404).</summary>
        public static bool IsMissingProfile(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.NotFound && error.ServerCode == NotFoundCode;
        }

        private async Task<PlaifulResult<PlayerProfile>> Call(string method, Newtonsoft.Json.Linq.JToken body, RetryPolicy retry, CancellationToken cancellationToken)
        {
            if (_endpoint == null)
            {
                return PlaifulResult<PlayerProfile>.Failure(PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config."));
            }

            var r = await _api.SendJsonAsync(method, _endpoint, body, AuthMode.Required, retry, cancellationToken);
            if (!r.Ok) return r.AsFailure<PlayerProfile>();
            var profile = PlayerProfile.Read(r.Value, _uid?.Invoke(), _product, _authProjectId);
            return profile != null
                ? PlaifulResult<PlayerProfile>.Success(profile, r.Status)
                : PlaifulResult<PlayerProfile>.Failure(new PlaifulError(PlaifulErrorCode.InvalidResponse, r.Status, "invalid_profile_response",
                    "The profile reply didn't match this player, product or schema."));
        }
    }
}
