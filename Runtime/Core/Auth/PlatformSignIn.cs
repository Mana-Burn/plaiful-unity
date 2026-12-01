using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// A sign-in provider that can sign a player in with a Firebase custom token (the platform's Apple and Play Games
    /// sign-in hand one back). The REST provider and the Firebase Unity SDK provider implement it.
    /// </summary>
    public interface ICustomTokenAuth
    {
        /// <summary>
        /// Signs in with <paramref name="customToken"/> (<c>accounts:signInWithCustomToken</c>), replacing the current player
        /// when the token is for another uid. <paramref name="providerId"/> (for example <c>apple.com</c>) is recorded on
        /// the player, since a custom-token sign-in doesn't name the provider itself.
        /// </summary>
        Task<PlaifulResult<PlaifulUser>> SignInWithCustomTokenAsync(string customToken, string providerId, CancellationToken cancellationToken = default);
    }

    /// <summary>The platform's answer to an Apple or Play Games sign-in.</summary>
    public sealed class PlatformSignInResult
    {
        /// <summary>The player's Firebase uid in the game's project.</summary>
        public string Uid { get; set; }

        /// <summary>The Firebase custom token to sign in with (good for an hour).</summary>
        public string CustomToken { get; set; }

        /// <summary><c>apple.com</c> or <c>playgames.google.com</c>.</summary>
        public string Provider { get; set; }

        /// <summary>True when the platform made a new account for this identity.</summary>
        public bool NewUser { get; set; }

        /// <summary>True when the identity was linked to an account just now (for example to the play-first player).</summary>
        public bool Linked { get; set; }

        /// <summary>
        /// The player signed in before, when the identity already belonged to another account: the game is now that
        /// account's, and the play-first player's progress stays with <see cref="PreviousUid"/>. Null otherwise.
        /// </summary>
        public string PreviousUid { get; set; }
    }

    /// <summary>
    /// The platform's Apple and Play Games sign-in for every game (<c>POST /game/auth/apple</c>,
    /// <c>POST /game/auth/play-games</c> on the product's gateway): the platform's token becomes a Firebase custom token
    /// for the game's own project. Sent with the signed-in player's ID token, a first sign-in links the identity to that
    /// player, so a play-first player keeps their uid.
    /// </summary>
    public sealed class PlatformSignInClient
    {
        /// <summary>The Apple route.</summary>
        public const string AppleRoute = "/game/auth/apple";

        /// <summary>The Play Games route.</summary>
        public const string PlayGamesRoute = "/game/auth/play-games";

        private readonly ApiClient _api;
        private readonly string _apiBaseUrl;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends the signed-in player's token when there is one.</param>
        /// <param name="apiBaseUrl">The product's gateway (<c>apiBaseUrl</c> in the config).</param>
        public PlatformSignInClient(ApiClient api, string apiBaseUrl)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _apiBaseUrl = ConfigValues.CleanUrl(apiBaseUrl);
        }

        /// <summary>Turns a Sign in with Apple identity token (and the raw nonce it was asked with) into a custom token.</summary>
        public Task<PlaifulResult<PlatformSignInResult>> ExchangeAppleAsync(string identityToken, string rawNonce, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(identityToken)) throw new ArgumentNullException(nameof(identityToken));
            var body = new JObject { ["identity_token"] = identityToken };
            if (!string.IsNullOrEmpty(rawNonce)) body["nonce"] = rawNonce;
            return Exchange(AppleRoute, body, cancellationToken);
        }

        /// <summary>Turns a Play Games server auth code (<c>RequestServerSideAccess</c>) into a custom token.</summary>
        public Task<PlaifulResult<PlatformSignInResult>> ExchangePlayGamesAsync(string serverAuthCode, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(serverAuthCode)) throw new ArgumentNullException(nameof(serverAuthCode));
            return Exchange(PlayGamesRoute, new JObject { ["server_auth_code"] = serverAuthCode }, cancellationToken);
        }

        private async Task<PlaifulResult<PlatformSignInResult>> Exchange(string route, JObject body, CancellationToken cancellationToken)
        {
            if (_apiBaseUrl == null) return PlaifulResult<PlatformSignInResult>.Failure(PlaifulError.NotConfigured("The config has no apiBaseUrl: the platform's sign-in is on the product's gateway."));

            // With a signed-in player, their token goes along (a first sign-in links to them); with none, no token.
            var auth = _api.Tokens != null && !string.IsNullOrEmpty(_api.Tokens.Uid) ? AuthMode.Required : AuthMode.None;

            // Never retried on its own: a Play Games code works once, and a retry after a lost answer would fail anyway.
            var r = await _api.SendJsonAsync("POST", _apiBaseUrl + route, body, auth, RetryPolicy.None, cancellationToken);
            if (!r.Ok)
            {
                // A 503 naming a missing setting (sign_in_not_configured, apple_not_configured, …) is the game's setup, not an outage.
                var e = r.Error;
                if (e.Status == 503 && e.ServerCode != null && (e.ServerCode.EndsWith("_not_configured", StringComparison.Ordinal) || e.ServerCode == "sign_in_misconfigured"))
                {
                    return PlaifulResult<PlatformSignInResult>.Failure(new PlaifulError(PlaifulErrorCode.NotConfigured, e.Status, e.ServerCode, e.Message));
                }

                return r.AsFailure<PlatformSignInResult>();
            }
            var o = r.Value as JObject;
            var result = new PlatformSignInResult
            {
                Uid = Str(o?["uid"]),
                CustomToken = Str(o?["custom_token"]),
                Provider = Str(o?["provider"]),
                NewUser = o?["new_user"]?.Type == JTokenType.Boolean && (bool)o["new_user"],
                Linked = o?["linked"]?.Type == JTokenType.Boolean && (bool)o["linked"],
                PreviousUid = Str(o?["previous_uid"]),
            };
            if (result.Uid == null || result.CustomToken == null)
            {
                return PlaifulResult<PlatformSignInResult>.Failure(PlaifulError.InvalidResponse(r.Status, "The platform's sign-in answer had no uid or custom_token."));
            }

            return PlaifulResult<PlatformSignInResult>.Success(result, r.Status);
        }

        private static string Str(JToken t)
        {
            return t != null && t.Type == JTokenType.String && ((string)t).Length > 0 ? (string)t : null;
        }
    }

    /// <summary>Signing a player in through the platform: the exchange, then the custom-token sign-in.</summary>
    public static class PlatformSignIn
    {
        /// <summary>The Firebase provider id for Play Games.</summary>
        public const string PlayGamesProviderId = "playgames.google.com";

        /// <summary>
        /// Runs <paramref name="exchange"/> and signs <paramref name="auth"/> in with the custom token it gets back. The
        /// uid stays the player's when the identity was new (linked to them); otherwise the player becomes the identity's
        /// account (<see cref="PlatformSignInResult.PreviousUid"/>, kept in <paramref name="onExchanged"/>).
        /// </summary>
        public static async Task<PlaifulResult<PlaifulUser>> RunAsync(
            ICustomTokenAuth auth,
            Func<CancellationToken, Task<PlaifulResult<PlatformSignInResult>>> exchange,
            string providerId,
            Action<PlatformSignInResult> onExchanged = null,
            CancellationToken cancellationToken = default)
        {
            if (auth == null) throw new ArgumentNullException(nameof(auth));
            if (exchange == null) throw new ArgumentNullException(nameof(exchange));
            var r = await exchange(cancellationToken);
            if (!r.Ok) return r.AsFailure<PlaifulUser>();
            if (r.Value.PreviousUid != null)
            {
                PlaifulLog.Warning("That " + providerId + " account is already another player's (" + r.Value.Uid + "): signed in as them; the player before (" + r.Value.PreviousUid + ") is left behind.");
            }

            onExchanged?.Invoke(r.Value);
            var signedIn = await auth.SignInWithCustomTokenAsync(r.Value.CustomToken, r.Value.Provider ?? providerId, cancellationToken);
            if (signedIn.Ok && signedIn.Value.Uid != r.Value.Uid)
            {
                return PlaifulResult<PlaifulUser>.Failure(PlaifulError.InvalidResponse(signedIn.Status,
                    "Firebase signed in " + signedIn.Value.Uid + ", not the platform's " + r.Value.Uid + "."));
            }

            return signedIn;
        }
    }
}
