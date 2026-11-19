using System;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk.Editor
{
    /// <summary>The sign-in the <c>plaiful</c> CLI saved with <c>plaiful login</c>.</summary>
    internal sealed class CliCredentials
    {
        public string ApiUrl;
        public string Token;
        public string Email;
        public DateTime? ExpiresUtc;
        public bool FromEnvironment;

        /// <summary>True when the session is for <paramref name="apiUrl"/> and hasn't expired at <paramref name="nowUtc"/>.</summary>
        public bool IsValidFor(string apiUrl, DateTime nowUtc)
        {
            if (string.IsNullOrEmpty(Token)) return false;
            if (!FromEnvironment && Trim(ApiUrl) != Trim(apiUrl)) return false;
            return !ExpiresUtc.HasValue || ExpiresUtc.Value > nowUtc;
        }

        /// <summary>A marker for this login that doesn't contain the token (to remember "signed out of it here").</summary>
        public string Marker => (Email ?? string.Empty) + "|" + (ExpiresUtc.HasValue ? ExpiresUtc.Value.ToString("o", CultureInfo.InvariantCulture) : string.Empty);

        private static string Trim(string url)
        {
            return (url ?? string.Empty).Trim().TrimEnd('/');
        }
    }

    /// <summary>
    /// Reads the <c>plaiful</c> CLI's sign-in, so a person who ran <c>plaiful login</c> isn't asked to sign in again in
    /// <b>Window › Plaiful</b>. The CLI keeps it in <c>~/.plaiful/credentials</c> (or <c>$PLAIFUL_HOME/credentials</c>) as
    /// <c>{ api_url, token, email, expires_at }</c>; <c>PLAIFUL_TOKEN</c> overrides it, as in the CLI. Read-only: the
    /// editor never writes or prints it.
    /// </summary>
    internal static class CliSession
    {
        /// <summary>Where the CLI keeps its sign-in.</summary>
        public static string CredentialsPath
        {
            get
            {
                var home = System.Environment.GetEnvironmentVariable("PLAIFUL_HOME");
                if (string.IsNullOrEmpty(home)) home = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".plaiful");
                return Path.Combine(home, "credentials");
            }
        }

        /// <summary>The CLI's sign-in, or null when there is none (or it can't be read).</summary>
        public static CliCredentials Read()
        {
            var env = System.Environment.GetEnvironmentVariable("PLAIFUL_TOKEN");
            if (!string.IsNullOrEmpty(env)) return new CliCredentials { Token = env.Trim(), FromEnvironment = true, Email = "PLAIFUL_TOKEN" };
            try
            {
                var path = CredentialsPath;
                return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Reads the credentials file's JSON. Null when it isn't the CLI's shape.</summary>
        public static CliCredentials Parse(string json)
        {
            try
            {
                if (!(JToken.Parse(json ?? string.Empty) is JObject o)) return null;
                var token = o["token"]?.Type == JTokenType.String ? (string)o["token"] : null;
                if (string.IsNullOrEmpty(token)) return null;
                var c = new CliCredentials
                {
                    Token = token,
                    ApiUrl = o["api_url"]?.Type == JTokenType.String ? (string)o["api_url"] : null,
                    Email = o["email"]?.Type == JTokenType.String ? (string)o["email"] : null,
                };
                var exp = o["expires_at"];
                if (exp != null && exp.Type == JTokenType.Date) c.ExpiresUtc = ((DateTime)exp).ToUniversalTime();
                else if (exp != null && exp.Type == JTokenType.String &&
                         DateTime.TryParse((string)exp, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d))
                {
                    c.ExpiresUtc = d;
                }

                return c;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
