using System;
using System.Globalization;
using UnityEditor;

namespace PlaifulSdk.Editor
{
    /// <summary>
    /// The editor's Plaiful sign-in, kept in this machine's EditorPrefs (never in the project, never in a build).
    /// A session lasts 12 hours, like the <c>plaiful</c> CLI's.
    /// </summary>
    internal static class EditorSession
    {
        private const string Prefix = "PlaifulSdk.Session.";
        private const string ApiUrlKey = "PlaifulSdk.PartnerApiUrl";

        public static string PartnerApiUrl
        {
            get => EditorPrefs.GetString(ApiUrlKey, PartnerApi.DefaultUrl);
            set => EditorPrefs.SetString(ApiUrlKey, string.IsNullOrEmpty(value) ? PartnerApi.DefaultUrl : value.Trim().TrimEnd('/'));
        }

        public static string Token => IsValid ? EditorPrefs.GetString(Prefix + "Token", null) : null;

        public static string Email => EditorPrefs.GetString(Prefix + "Email", null);

        public static DateTime? ExpiresUtc
        {
            get
            {
                var s = EditorPrefs.GetString(Prefix + "ExpiresAt", null);
                return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
                    ? d
                    : (DateTime?)null;
            }
        }

        /// <summary>True when a session is stored for the current partner API and hasn't expired.</summary>
        public static bool IsValid
        {
            get
            {
                if (string.IsNullOrEmpty(EditorPrefs.GetString(Prefix + "Token", null))) return false;
                if (EditorPrefs.GetString(Prefix + "ApiUrl", null) != PartnerApiUrl) return false;
                var exp = ExpiresUtc;
                return !exp.HasValue || exp.Value > DateTime.UtcNow;
            }
        }

        public static void Save(string token, string email, DateTime expiresUtc)
        {
            EditorPrefs.SetString(Prefix + "Token", token);
            EditorPrefs.SetString(Prefix + "Email", email ?? string.Empty);
            EditorPrefs.SetString(Prefix + "ExpiresAt", expiresUtc.ToString("o", CultureInfo.InvariantCulture));
            EditorPrefs.SetString(Prefix + "ApiUrl", PartnerApiUrl);
        }

        public static void Clear()
        {
            EditorPrefs.DeleteKey(Prefix + "Token");
            EditorPrefs.DeleteKey(Prefix + "Email");
            EditorPrefs.DeleteKey(Prefix + "ExpiresAt");
            EditorPrefs.DeleteKey(Prefix + "ApiUrl");
        }

        public static PartnerApi Api()
        {
            return new PartnerApi(PartnerApiUrl, Token);
        }
    }
}
