using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The pieces of Google's OAuth 2.0 installed-app flow with PKCE (RFC 7636) and a loopback redirect: the verifier
    /// and challenge, the consent URL, the code exchange, and reading the redirect. The Unity layer runs the browser
    /// and the loopback listener.
    /// </summary>
    public static class GoogleOAuth
    {
        /// <summary>Google's consent page.</summary>
        public const string AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";

        /// <summary>Google's token endpoint.</summary>
        public const string TokenEndpoint = "https://oauth2.googleapis.com/token";

        /// <summary>The scopes asked for: an ID token with the email and name.</summary>
        public const string Scopes = "openid email profile";

        /// <summary>A new PKCE code verifier: 32 random bytes, base64url (43 characters).</summary>
        public static string NewVerifier()
        {
            return IdTokenClaims.Base64UrlEncode(RandomBytes(32));
        }

        /// <summary>A random <c>state</c> value for the consent request.</summary>
        public static string NewState()
        {
            return IdTokenClaims.Base64UrlEncode(RandomBytes(16));
        }

        /// <summary>The S256 challenge for a verifier: base64url(SHA-256(verifier)).</summary>
        public static string Challenge(string verifier)
        {
            if (string.IsNullOrEmpty(verifier)) throw new ArgumentNullException(nameof(verifier));
            using (var sha = SHA256.Create())
            {
                return IdTokenClaims.Base64UrlEncode(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            }
        }

        /// <summary>The consent URL to open in the player's browser.</summary>
        public static string AuthorizationUrl(string clientId, string redirectUri, string challenge, string state, string loginHint = null)
        {
            if (string.IsNullOrEmpty(clientId)) throw new ArgumentNullException(nameof(clientId));
            if (string.IsNullOrEmpty(redirectUri)) throw new ArgumentNullException(nameof(redirectUri));
            var q = new List<string>
            {
                "client_id=" + Uri.EscapeDataString(clientId),
                "redirect_uri=" + Uri.EscapeDataString(redirectUri),
                "response_type=code",
                "scope=" + Uri.EscapeDataString(Scopes),
                "code_challenge=" + Uri.EscapeDataString(challenge),
                "code_challenge_method=S256",
                "state=" + Uri.EscapeDataString(state),
                "prompt=select_account",
            };
            if (!string.IsNullOrEmpty(loginHint)) q.Add("login_hint=" + Uri.EscapeDataString(loginHint));
            return AuthorizationEndpoint + "?" + string.Join("&", q);
        }

        /// <summary>The form body that exchanges the authorization code for tokens.</summary>
        /// <param name="code">The code from the redirect.</param>
        /// <param name="clientId">The OAuth client id.</param>
        /// <param name="clientSecret">The installed-app client's secret (Google requires it for Desktop clients; it isn't confidential), or null.</param>
        /// <param name="redirectUri">The same redirect URI the consent used.</param>
        /// <param name="verifier">The PKCE verifier.</param>
        public static string TokenRequestBody(string code, string clientId, string clientSecret, string redirectUri, string verifier)
        {
            var parts = new List<string>
            {
                "code=" + Uri.EscapeDataString(code ?? string.Empty),
                "client_id=" + Uri.EscapeDataString(clientId ?? string.Empty),
                "redirect_uri=" + Uri.EscapeDataString(redirectUri ?? string.Empty),
                "grant_type=authorization_code",
                "code_verifier=" + Uri.EscapeDataString(verifier ?? string.Empty),
            };
            if (!string.IsNullOrEmpty(clientSecret)) parts.Insert(2, "client_secret=" + Uri.EscapeDataString(clientSecret));
            return string.Join("&", parts);
        }

        /// <summary>
        /// Reads the loopback redirect's query: the code when <c>state</c> matches, otherwise the failure.
        /// </summary>
        /// <param name="query">The query string, with or without the leading <c>?</c>.</param>
        /// <param name="expectedState">The state sent with the consent request.</param>
        public static PlaifulResult<string> ReadRedirect(string query, string expectedState)
        {
            var values = ParseQuery(query);
            values.TryGetValue("error", out var error);
            values.TryGetValue("code", out var code);
            values.TryGetValue("state", out var state);
            if (!string.IsNullOrEmpty(error))
            {
                return PlaifulResult<string>.Failure(error == "access_denied"
                    ? PlaifulError.Cancelled()
                    : new PlaifulError(PlaifulErrorCode.BadRequest, 0, error, "Google sign-in failed: " + error + "."));
            }

            if (state != expectedState)
            {
                return PlaifulResult<string>.Failure(new PlaifulError(PlaifulErrorCode.BadRequest, 0, "state_mismatch", "The sign-in's reply didn't match the request; try again."));
            }

            return string.IsNullOrEmpty(code)
                ? PlaifulResult<string>.Failure(new PlaifulError(PlaifulErrorCode.InvalidResponse, 0, "no_code", "Google's redirect had no authorization code."))
                : PlaifulResult<string>.Success(code, 0);
        }

        /// <summary>Reads the ID token from the token endpoint's JSON reply.</summary>
        public static PlaifulResult<IdpCredential> ReadTokenResponse(HttpResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            if (response.IsTransportFailure) return PlaifulResult<IdpCredential>.Failure(PlaifulError.Network("Couldn't reach Google (" + response.TransportError + ")."));
            JObject o = null;
            try
            {
                o = JToken.Parse(response.Text) as JObject;
            }
            catch (JsonException)
            {
                // handled below
            }

            if (!response.IsSuccess)
            {
                var code = o?["error"]?.Type == JTokenType.String ? (string)o["error"] : null;
                var detail = o?["error_description"]?.Type == JTokenType.String ? (string)o["error_description"] : null;
                var hint = code == "invalid_client" || code == "unauthorized_client"
                    ? " Check the Google OAuth client id and secret in the Plaiful config (a Desktop app client of the game's Google Cloud project)."
                    : string.Empty;
                return PlaifulResult<IdpCredential>.Failure(new PlaifulError(PlaifulError.CodeForStatus(response.Status), response.Status, code,
                    "Google refused the sign-in" + (detail != null ? ": " + detail : code != null ? ": " + code : string.Empty) + "." + hint));
            }

            var idToken = o?["id_token"]?.Type == JTokenType.String ? (string)o["id_token"] : null;
            var access = o?["access_token"]?.Type == JTokenType.String ? (string)o["access_token"] : null;
            if (string.IsNullOrEmpty(idToken)) return PlaifulResult<IdpCredential>.Failure(PlaifulError.InvalidResponse(response.Status, "Google returned no ID token."));
            return PlaifulResult<IdpCredential>.Success(IdpCredential.Google(idToken, access), response.Status);
        }

        /// <summary>Parses <c>a=1&amp;b=2</c> into a dictionary (values URL-decoded).</summary>
        public static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(query)) return result;
            var q = query[0] == '?' ? query.Substring(1) : query;
            foreach (var pair in q.Split('&'))
            {
                if (pair.Length == 0) continue;
                var eq = pair.IndexOf('=');
                var key = Uri.UnescapeDataString((eq < 0 ? pair : pair.Substring(0, eq)).Replace('+', ' '));
                var value = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                result[key] = value;
            }

            return result;
        }

        private static byte[] RandomBytes(int count)
        {
            var bytes = new byte[count];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return bytes;
        }
    }
}
