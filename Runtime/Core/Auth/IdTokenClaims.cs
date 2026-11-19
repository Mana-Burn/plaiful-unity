using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The claims of a Firebase ID token, read without checking its signature (the server checks it; the client
    /// only needs the uid, the expiry and the sign-in method).
    /// </summary>
    public sealed class IdTokenClaims
    {
        private IdTokenClaims()
        {
        }

        /// <summary>The uid (<c>sub</c>).</summary>
        public string Subject { get; private set; }

        /// <summary>The Firebase project the token is for (<c>aud</c>).</summary>
        public string Audience { get; private set; }

        /// <summary>The issuer (<c>iss</c>).</summary>
        public string Issuer { get; private set; }

        /// <summary>When the token expires (<c>exp</c>), or null.</summary>
        public DateTimeOffset? ExpiresAt { get; private set; }

        /// <summary>The method of the last sign-in (<c>firebase.sign_in_provider</c>): <c>anonymous</c>, <c>google.com</c>, ...</summary>
        public string SignInProvider { get; private set; }

        /// <summary>The linked providers (the keys of <c>firebase.identities</c>). Empty for an anonymous account.</summary>
        public IReadOnlyList<string> Identities { get; private set; } = Array.Empty<string>();

        /// <summary>The email, or null.</summary>
        public string Email { get; private set; }

        /// <summary>The <c>email_verified</c> claim.</summary>
        public bool EmailVerified { get; private set; }

        /// <summary>The <c>name</c> claim, or null.</summary>
        public string Name { get; private set; }

        /// <summary>True for an anonymous account: signed in anonymously, with no identity linked.</summary>
        public bool IsAnonymous => Identities.Count == 0 && (SignInProvider == null || SignInProvider == "anonymous");

        /// <summary>Reads a JWT's claims. Null when it isn't a JWT with a JSON payload and a <c>sub</c>.</summary>
        public static IdTokenClaims Parse(string jwt)
        {
            if (string.IsNullOrEmpty(jwt)) return null;
            var parts = jwt.Split('.');
            if (parts.Length != 3) return null;
            JObject payload;
            try
            {
                payload = JObject.Parse(Encoding.UTF8.GetString(Base64UrlDecode(parts[1])));
            }
            catch (Exception e) when (e is FormatException || e is JsonException || e is ArgumentException)
            {
                return null;
            }

            var sub = Str(payload["sub"]) ?? Str(payload["user_id"]);
            if (sub == null) return null;
            var claims = new IdTokenClaims
            {
                Subject = sub,
                Audience = Str(payload["aud"]),
                Issuer = Str(payload["iss"]),
                Email = Str(payload["email"]),
                EmailVerified = payload["email_verified"]?.Type == JTokenType.Boolean && (bool)payload["email_verified"],
                Name = Str(payload["name"]),
            };
            var exp = payload["exp"];
            if (exp != null && (exp.Type == JTokenType.Integer || exp.Type == JTokenType.Float))
            {
                claims.ExpiresAt = DateTimeOffset.FromUnixTimeSeconds((long)(double)exp);
            }

            if (payload["firebase"] is JObject firebase)
            {
                claims.SignInProvider = Str(firebase["sign_in_provider"]);
                if (firebase["identities"] is JObject identities)
                {
                    var list = new List<string>();
                    foreach (var p in identities.Properties()) list.Add(p.Name);

                    claims.Identities = list;
                }
            }

            return claims;
        }

        /// <summary>Decodes base64url (RFC 4648 §5), padding optional.</summary>
        public static byte[] Base64UrlDecode(string value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            var s = value.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
                case 1: throw new FormatException("Not base64url.");
            }

            return Convert.FromBase64String(s);
        }

        /// <summary>Encodes base64url without padding.</summary>
        public static string Base64UrlEncode(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string Str(JToken token)
        {
            return token != null && token.Type == JTokenType.String && ((string)token).Length > 0 ? (string)token : null;
        }
    }

    /// <summary>When a Firebase ID token should be refreshed.</summary>
    public static class TokenTiming
    {
        /// <summary>How long before expiry the SDK refreshes a token: 5 minutes.</summary>
        public static readonly TimeSpan DefaultMargin = TimeSpan.FromMinutes(5);

        /// <summary>
        /// True when a token expiring at <paramref name="expiresAt"/> should be refreshed at <paramref name="now"/>:
        /// it is unknown, expired, or within <paramref name="margin"/> of expiring.
        /// </summary>
        public static bool NeedsRefresh(DateTimeOffset now, DateTimeOffset? expiresAt, TimeSpan margin)
        {
            if (!expiresAt.HasValue) return true;
            return now >= expiresAt.Value - margin;
        }

        /// <summary>True while a token expiring at <paramref name="expiresAt"/> may still be sent.</summary>
        public static bool IsUsable(DateTimeOffset now, DateTimeOffset? expiresAt)
        {
            return expiresAt.HasValue && now < expiresAt.Value - TimeSpan.FromSeconds(10);
        }
    }
}
