using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>The error codes Firebase Auth's REST API answers with that the SDK acts on (<see cref="PlaifulError.ServerCode"/>).</summary>
    public static class FirebaseAuthErrors
    {
        /// <summary>The credential already belongs to another account: linking would merge two players.</summary>
        public const string CredentialInUse = "FEDERATED_USER_ID_ALREADY_LINKED";

        /// <summary>An account with the credential's email exists under another sign-in method.</summary>
        public const string EmailExists = "EMAIL_EXISTS";

        /// <summary>The sign-in method is turned off in the Firebase project (Authentication › Sign-in method).</summary>
        public const string OperationNotAllowed = "OPERATION_NOT_ALLOWED";

        /// <summary>Anonymous sign-up is off for clients (newer projects answer this instead of <see cref="OperationNotAllowed"/>).</summary>
        public const string AdminOnlyOperation = "ADMIN_ONLY_OPERATION";

        /// <summary>True for an error that means "turn this sign-in method on in the Firebase console".</summary>
        public static bool IsMethodDisabled(PlaifulError error)
        {
            return error != null && (error.ServerCode == OperationNotAllowed || error.ServerCode == AdminOnlyOperation);
        }

        /// <summary>True when Firebase rejected a refresh token for good (expired, revoked, the user deleted or disabled).</summary>
        public static bool IsSessionRevoked(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.Unauthorized && IsSessionRevokedCode(error.ServerCode);
        }

        /// <summary>True for a Firebase error code that means the session is gone for good.</summary>
        public static bool IsSessionRevokedCode(string code)
        {
            switch (code)
            {
                case "TOKEN_EXPIRED":
                case "USER_DISABLED":
                case "USER_NOT_FOUND":
                case "INVALID_REFRESH_TOKEN":
                case "INVALID_GRANT_TYPE":
                case "MISSING_REFRESH_TOKEN":
                case "INVALID_ID_TOKEN":
                    return true;
                default:
                    return false;
            }
        }
    }

    /// <summary>The tokens and account fields a Firebase sign-in, link or refresh returns.</summary>
    public sealed class FirebaseTokens
    {
        /// <summary>The Firebase ID token (sent to Plaiful as <c>Authorization: Bearer</c>).</summary>
        public string IdToken { get; set; }

        /// <summary>The refresh token (kept on the device).</summary>
        public string RefreshToken { get; set; }

        /// <summary>The ID token's lifetime in seconds (usually 3600).</summary>
        public int ExpiresInSeconds { get; set; }

        /// <summary>The uid (<c>localId</c>, or <c>user_id</c> on refresh).</summary>
        public string Uid { get; set; }

        /// <summary>The account's email, or null.</summary>
        public string Email { get; set; }

        /// <summary>Whether the provider verified the email.</summary>
        public bool EmailVerified { get; set; }

        /// <summary>The provider's display name, or null.</summary>
        public string DisplayName { get; set; }

        /// <summary>The provider of a sign-in or link (for example <c>google.com</c>), or null.</summary>
        public string ProviderId { get; set; }
    }

    /// <summary>Endpoints and options for <see cref="FirebaseAuthApi"/>.</summary>
    public sealed class FirebaseAuthApiOptions
    {
        /// <summary>Identity Toolkit's base (override for the Firebase emulator or tests).</summary>
        public string IdentityToolkitUrl { get; set; } = "https://identitytoolkit.googleapis.com/v1";

        /// <summary>Secure Token's base (override for the Firebase emulator or tests).</summary>
        public string SecureTokenUrl { get; set; } = "https://securetoken.googleapis.com/v1";

        /// <summary>
        /// A <c>Referer</c> to send, for a web API key restricted to websites (its referrer allowlist must hold it,
        /// for example <c>https://{authDomain}/</c>). Null sends none, which an unrestricted key needs.
        /// </summary>
        public string Referer { get; set; }

        /// <summary>The timeout per request.</summary>
        public int TimeoutSeconds { get; set; } = 20;

        /// <summary>The <c>requestUri</c> sent with <c>signInWithIdp</c> (any URI the project accepts).</summary>
        public string RequestUri { get; set; } = "http://localhost";
    }

    /// <summary>
    /// Firebase Auth over its REST API, for one project's web API key: anonymous sign-up, token refresh, sign-in and
    /// linking with an identity provider's credential, and account lookup. No retries: the caller decides.
    /// </summary>
    public sealed class FirebaseAuthApi
    {
        private readonly IHttp _http;
        private readonly string _key;
        private readonly FirebaseAuthApiOptions _options;

        /// <summary>Creates a client.</summary>
        /// <param name="http">The transport.</param>
        /// <param name="webApiKey">The project's web API key (public).</param>
        /// <param name="options">Endpoints and the optional referer.</param>
        public FirebaseAuthApi(IHttp http, string webApiKey, FirebaseAuthApiOptions options = null)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            if (string.IsNullOrEmpty(webApiKey)) throw new ArgumentNullException(nameof(webApiKey));
            _key = webApiKey;
            _options = options ?? new FirebaseAuthApiOptions();
        }

        /// <summary><c>accounts:signUp</c> with no email: a new anonymous account.</summary>
        public Task<PlaifulResult<FirebaseTokens>> SignUpAnonymousAsync(CancellationToken cancellationToken = default)
        {
            var body = new JObject { ["returnSecureToken"] = true };
            return SendAsync(Json(Toolkit("accounts:signUp"), body), ReadSignIn, cancellationToken);
        }

        /// <summary>Exchanges a refresh token for a new ID token (<c>securetoken.googleapis.com/v1/token</c>).</summary>
        public Task<PlaifulResult<FirebaseTokens>> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(refreshToken)) throw new ArgumentNullException(nameof(refreshToken));
            var request = new HttpRequest("POST", ConfigValues.StripSlash(_options.SecureTokenUrl) + "/token?key=" + Uri.EscapeDataString(_key))
            {
                Body = Encoding.UTF8.GetBytes("grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(refreshToken)),
            };
            request.Headers["Content-Type"] = "application/x-www-form-urlencoded";
            return SendAsync(request, ReadRefresh, cancellationToken);
        }

        /// <summary>
        /// <c>accounts:signInWithIdp</c>. With <paramref name="linkToIdToken"/> (the signed-in player's Firebase ID
        /// token) the credential is linked to that account and its uid is kept; without it, the credential's own
        /// account is signed in (created if new).
        /// </summary>
        public Task<PlaifulResult<FirebaseTokens>> SignInWithIdpAsync(IdpCredential credential, string linkToIdToken = null, CancellationToken cancellationToken = default)
        {
            return SendAsync(Json(Toolkit("accounts:signInWithIdp"), BuildSignInWithIdpBody(credential, linkToIdToken, _options.RequestUri)), ReadSignIn, cancellationToken);
        }

        /// <summary>
        /// <c>accounts:signInWithCustomToken</c>: signs in the uid a Firebase custom token names (the platform's Apple
        /// and Play Games sign-in, <see cref="PlatformSignInClient"/>, hand one back).
        /// </summary>
        public Task<PlaifulResult<FirebaseTokens>> SignInWithCustomTokenAsync(string customToken, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(customToken)) throw new ArgumentNullException(nameof(customToken));
            var body = new JObject { ["token"] = customToken, ["returnSecureToken"] = true };
            return SendAsync(Json(Toolkit("accounts:signInWithCustomToken"), body), ReadSignIn, cancellationToken);
        }

        /// <summary><c>accounts:lookup</c>: the account behind an ID token (its <c>users[0]</c>).</summary>
        public Task<PlaifulResult<JObject>> LookupAsync(string idToken, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(idToken)) throw new ArgumentNullException(nameof(idToken));
            return SendAsync(Json(Toolkit("accounts:lookup"), new JObject { ["idToken"] = idToken }), (o, status) =>
            {
                var user = (o["users"] as JArray)?[0] as JObject;
                return user != null
                    ? PlaifulResult<JObject>.Success(user, status)
                    : PlaifulResult<JObject>.Failure(PlaifulError.InvalidResponse(status, "Firebase's lookup reply had no user."));
            }, cancellationToken);
        }

        /// <summary>The JSON body of <c>accounts:signInWithIdp</c>, for a sign-in or (with <paramref name="linkToIdToken"/>) a link.</summary>
        public static JObject BuildSignInWithIdpBody(IdpCredential credential, string linkToIdToken, string requestUri = "http://localhost")
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            var body = new JObject
            {
                ["postBody"] = credential.ToPostBody(),
                ["requestUri"] = requestUri,
                ["returnSecureToken"] = true,
                ["returnIdpCredential"] = true,
            };
            if (!string.IsNullOrEmpty(linkToIdToken)) body["idToken"] = linkToIdToken;
            return body;
        }

        /// <summary>
        /// The error for a Firebase Auth failure. Firebase answers <c>{ "error": { "code": 400, "message": "CODE : detail" } }</c>;
        /// the code becomes <see cref="PlaifulError.ServerCode"/>.
        /// </summary>
        public static PlaifulError ErrorFrom(HttpResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            string message = null;
            try
            {
                if (JToken.Parse(response.Text) is JObject o)
                {
                    if (o["error"] is JObject e && e["message"]?.Type == JTokenType.String) message = (string)e["message"];
                    else if (o["error"]?.Type == JTokenType.String) message = (string)o["error"];
                }
            }
            catch (JsonException)
            {
                // Not JSON: keep the status alone.
            }

            return FromFirebaseMessage(response.Status, message);
        }

        /// <summary>Maps a Firebase error message such as <c>OPERATION_NOT_ALLOWED : ...</c> to an error.</summary>
        public static PlaifulError FromFirebaseMessage(int status, string message)
        {
            string code = null;
            string detail = null;
            if (!string.IsNullOrEmpty(message))
            {
                var colon = message.IndexOf(" : ", StringComparison.Ordinal);
                code = (colon > 0 ? message.Substring(0, colon) : message).Trim();
                detail = colon > 0 ? message.Substring(colon + 3).Trim() : null;
                if (code.IndexOf(' ') >= 0)
                {
                    // A sentence, not a code (for example "Requests from referer <empty> are blocked.").
                    detail = message;
                    code = null;
                }
            }

            switch (code)
            {
                case FirebaseAuthErrors.OperationNotAllowed:
                case FirebaseAuthErrors.AdminOnlyOperation:
                    return new PlaifulError(PlaifulErrorCode.NotConfigured, status, code,
                        "This sign-in method is turned off in the game's Firebase project: turn it on in the Firebase console (Authentication > Sign-in method).");
                case FirebaseAuthErrors.CredentialInUse:
                case "CREDENTIAL_ALREADY_IN_USE":
                    return new PlaifulError(PlaifulErrorCode.Conflict, status, FirebaseAuthErrors.CredentialInUse,
                        "That account already belongs to another player of this game: sign in with it instead (SignInWithCredentialAsync), or link a different one.");
                case FirebaseAuthErrors.EmailExists:
                    return new PlaifulError(PlaifulErrorCode.Conflict, status, code, "An account with that email already exists under another sign-in method.");
                case "TOO_MANY_ATTEMPTS_TRY_LATER":
                    return new PlaifulError(PlaifulErrorCode.Throttled, status, code, "Firebase is throttling sign-ins from this device; try again later.");
                case "INVALID_API_KEY":
                case "API_KEY_INVALID":
                case "PROJECT_NOT_FOUND":
                    return new PlaifulError(PlaifulErrorCode.NotConfigured, status, code, "Firebase refused the web API key: check firebase.webApiKey in the Plaiful config.");
                case "CONFIGURATION_NOT_FOUND":
                    return new PlaifulError(PlaifulErrorCode.NotConfigured, status, code, "Firebase Authentication isn't set up in the game's Firebase project (open Authentication in the console once).");
            }

            if (FirebaseAuthErrors.IsSessionRevokedCode(code))
            {
                return new PlaifulError(PlaifulErrorCode.Unauthorized, status, code, "The player's sign-in is no longer valid (" + code + "): sign in again.");
            }

            if (status == 403 && detail != null && detail.IndexOf("referer", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return new PlaifulError(PlaifulErrorCode.Forbidden, status, "referer_blocked",
                    "The web API key only accepts requests from websites (" + detail + "). Allow the game's platforms on the key in Google Cloud, or set FirebaseAuthApiOptions.Referer to an allowed site.");
            }

            var text = detail != null && code != null ? code + ": " + detail : detail ?? code;
            var kind = status == 400 ? PlaifulErrorCode.BadRequest : PlaifulError.CodeForStatus(status);
            return new PlaifulError(kind, status, code, text != null ? "Firebase: " + text : null);
        }

        private string Toolkit(string method)
        {
            return ConfigValues.StripSlash(_options.IdentityToolkitUrl) + "/" + method + "?key=" + Uri.EscapeDataString(_key);
        }

        private static HttpRequest Json(string url, JObject body)
        {
            return new HttpRequest("POST", url).WithJsonBody(body.ToString(Formatting.None));
        }

        private async Task<PlaifulResult<T>> SendAsync<T>(HttpRequest request, Func<JObject, int, PlaifulResult<T>> read, CancellationToken cancellationToken)
        {
            request.TimeoutSeconds = _options.TimeoutSeconds;
            request.Headers["Accept"] = "application/json";
            if (!string.IsNullOrEmpty(_options.Referer)) request.Headers["Referer"] = _options.Referer;
            HttpResponse response;
            try
            {
                response = await _http.SendAsync(request, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return PlaifulResult<T>.Failure(PlaifulError.Cancelled());
            }
            catch (Exception e)
            {
                response = HttpResponse.Failed(e.Message);
            }

            response = response ?? HttpResponse.Failed("no response");
            if (response.IsTransportFailure)
            {
                return PlaifulResult<T>.Failure(response.TimedOut
                    ? PlaifulError.Timeout("Firebase Auth didn't answer in time.")
                    : PlaifulError.Network("Couldn't reach Firebase Auth (" + response.TransportError + ")."));
            }

            if (!response.IsSuccess) return PlaifulResult<T>.Failure(ErrorFrom(response));
            JObject o;
            try
            {
                o = JToken.Parse(response.Text) as JObject;
            }
            catch (JsonException)
            {
                o = null;
            }

            if (o == null) return PlaifulResult<T>.Failure(PlaifulError.InvalidResponse(response.Status, "Firebase Auth's reply isn't JSON."));

            // With returnIdpCredential, a credential that belongs to another account comes back as 200 + errorMessage.
            var inlineError = o["errorMessage"]?.Type == JTokenType.String ? (string)o["errorMessage"] : null;
            if (inlineError != null) return PlaifulResult<T>.Failure(FromFirebaseMessage(409, inlineError));
            if (o["needConfirmation"]?.Type == JTokenType.Boolean && (bool)o["needConfirmation"])
            {
                return PlaifulResult<T>.Failure(new PlaifulError(PlaifulErrorCode.Conflict, 409, FirebaseAuthErrors.EmailExists,
                    "An account with that email already exists under another sign-in method."));
            }

            return read(o, response.Status);
        }

        private static PlaifulResult<FirebaseTokens> ReadSignIn(JObject o, int status)
        {
            var tokens = new FirebaseTokens
            {
                IdToken = Str(o["idToken"]),
                RefreshToken = Str(o["refreshToken"]),
                ExpiresInSeconds = Seconds(o["expiresIn"]),
                Uid = Str(o["localId"]),
                Email = Str(o["email"]),
                EmailVerified = o["emailVerified"]?.Type == JTokenType.Boolean && (bool)o["emailVerified"],
                DisplayName = Str(o["displayName"]) ?? Str(o["fullName"]),
                ProviderId = Str(o["providerId"]),
            };
            return Check(tokens, status);
        }

        private static PlaifulResult<FirebaseTokens> ReadRefresh(JObject o, int status)
        {
            var tokens = new FirebaseTokens
            {
                IdToken = Str(o["id_token"]),
                RefreshToken = Str(o["refresh_token"]),
                ExpiresInSeconds = Seconds(o["expires_in"]),
                Uid = Str(o["user_id"]),
            };
            return Check(tokens, status);
        }

        private static PlaifulResult<FirebaseTokens> Check(FirebaseTokens tokens, int status)
        {
            if (tokens.IdToken == null || tokens.RefreshToken == null)
            {
                return PlaifulResult<FirebaseTokens>.Failure(PlaifulError.InvalidResponse(status, "Firebase Auth's reply had no tokens."));
            }

            tokens.Uid = tokens.Uid ?? IdTokenClaims.Parse(tokens.IdToken)?.Subject;
            if (tokens.Uid == null) return PlaifulResult<FirebaseTokens>.Failure(PlaifulError.InvalidResponse(status, "Firebase Auth's reply had no uid."));
            if (tokens.ExpiresInSeconds <= 0) tokens.ExpiresInSeconds = 3600;
            return PlaifulResult<FirebaseTokens>.Success(tokens, status);
        }

        private static string Str(JToken token)
        {
            return token != null && token.Type == JTokenType.String && ((string)token).Length > 0 ? (string)token : null;
        }

        private static int Seconds(JToken token)
        {
            if (token == null) return 0;
            if (token.Type == JTokenType.Integer) return (int)token;
            return token.Type == JTokenType.String && int.TryParse((string)token, out var s) ? s : 0;
        }
    }
}
