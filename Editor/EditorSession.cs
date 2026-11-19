using System;
using System.Globalization;
using UnityEditor;

namespace PlaifulSdk.Editor
{
    /// <summary>Where the editor's Plaiful sign-in comes from.</summary>
    internal enum SessionSource
    {
        None,
        Window,
        Cli,
    }

    /// <summary>
    /// The editor's Plaiful sign-in: the window's own (kept in this machine's EditorPrefs, never in the project or a
    /// build), or else the <c>plaiful</c> CLI's from <c>plaiful login</c>, so nobody signs in twice. A session lasts
    /// 12 hours, like the CLI's.
    /// </summary>
    internal static class EditorSession
    {
        private const string Prefix = "PlaifulSdk.Session.";
        private const string ApiUrlKey = "PlaifulSdk.PartnerApiUrl";
        private const string IgnoreCliKey = "PlaifulSdk.Session.IgnoreCli";

        public static string PartnerApiUrl
        {
            get => EditorPrefs.GetString(ApiUrlKey, PartnerApi.DefaultUrl);
            set => EditorPrefs.SetString(ApiUrlKey, string.IsNullOrEmpty(value) ? PartnerApi.DefaultUrl : value.Trim().TrimEnd('/'));
        }

        /// <summary>Where the current session comes from.</summary>
        public static SessionSource Source
        {
            get
            {
                if (IsWindowSessionValid) return SessionSource.Window;
                return Cli() != null ? SessionSource.Cli : SessionSource.None;
            }
        }

        public static string Token
        {
            get
            {
                if (IsWindowSessionValid) return EditorPrefs.GetString(Prefix + "Token", null);
                return Cli()?.Token;
            }
        }

        public static string Email => IsWindowSessionValid ? EditorPrefs.GetString(Prefix + "Email", null) : Cli()?.Email;

        public static DateTime? ExpiresUtc => IsWindowSessionValid ? WindowExpiresUtc : Cli()?.ExpiresUtc;

        /// <summary>True when there is a usable session (the window's or the CLI's).</summary>
        public static bool IsValid => Source != SessionSource.None;

        private static DateTime? WindowExpiresUtc
        {
            get
            {
                var s = EditorPrefs.GetString(Prefix + "ExpiresAt", null);
                return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
                    ? d
                    : (DateTime?)null;
            }
        }

        private static bool IsWindowSessionValid
        {
            get
            {
                if (string.IsNullOrEmpty(EditorPrefs.GetString(Prefix + "Token", null))) return false;
                if (EditorPrefs.GetString(Prefix + "ApiUrl", null) != PartnerApiUrl) return false;
                var exp = WindowExpiresUtc;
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

        /// <summary>
        /// Signs this editor out: forgets its own session, and stops using the CLI's current login here (the CLI stays
        /// signed in; a new <c>plaiful login</c> is picked up again).
        /// </summary>
        public static void Clear()
        {
            var cli = CliSession.Read();
            if (Source == SessionSource.Cli && cli != null) EditorPrefs.SetString(IgnoreCliKey, cli.Marker);
            EditorPrefs.DeleteKey(Prefix + "Token");
            EditorPrefs.DeleteKey(Prefix + "Email");
            EditorPrefs.DeleteKey(Prefix + "ExpiresAt");
            EditorPrefs.DeleteKey(Prefix + "ApiUrl");
        }

        public static PartnerApi Api()
        {
            return new PartnerApi(PartnerApiUrl, Token);
        }

        private static CliCredentials Cli()
        {
            var c = CliSession.Read();
            if (c == null || !c.IsValidFor(PartnerApiUrl, DateTime.UtcNow)) return null;
            return EditorPrefs.GetString(IgnoreCliKey, null) == c.Marker ? null : c;
        }
    }
}
