using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace PlaifulSdk
{
    /// <summary>
    /// The product's game Firebase web configuration (public values: they ship in every build).
    /// </summary>
    [Serializable]
    public sealed class FirebaseWebConfig
    {
        /// <summary>The Firebase project id, for example <c>ironheads-c8183</c>.</summary>
        public string projectId;

        /// <summary>The project's web API key (a public client key, not a secret).</summary>
        public string webApiKey;

        /// <summary>The auth domain, usually <c>{projectId}.firebaseapp.com</c>.</summary>
        public string authDomain;

        /// <summary>
        /// The game's Android app in its Firebase project (registered at product setup from the game's sign-in
        /// settings), or empty. Public values.
        /// </summary>
        public FirebaseAppConfig android = new FirebaseAppConfig();

        /// <summary>The game's iOS app in its Firebase project, or empty. Its bundle id is what Apple sign-in checks.</summary>
        public FirebaseAppConfig ios = new FirebaseAppConfig();

        /// <summary>True when all three values are set.</summary>
        public bool IsComplete =>
            !string.IsNullOrEmpty(projectId) && !string.IsNullOrEmpty(webApiKey) && !string.IsNullOrEmpty(authDomain);

        /// <summary>A copy of these values.</summary>
        public FirebaseWebConfig Clone()
        {
            return new FirebaseWebConfig
            {
                projectId = projectId, webApiKey = webApiKey, authDomain = authDomain,
                android = (android ?? new FirebaseAppConfig()).Clone(), ios = (ios ?? new FirebaseAppConfig()).Clone(),
            };
        }
    }

    /// <summary>
    /// One of the game's mobile apps in its Firebase project (the client config's <c>firebase.apps.android</c> or
    /// <c>firebase.apps.ios</c>): public values that ship in every build.
    /// </summary>
    [Serializable]
    public sealed class FirebaseAppConfig
    {
        /// <summary>The Firebase app id, for example <c>1:123:ios:abc</c>.</summary>
        public string appId;

        /// <summary>The Android package name or the iOS bundle id the app is registered with.</summary>
        public string bundleId;

        /// <summary>The app's own API key (public), or empty.</summary>
        public string apiKey;

        /// <summary>True when the app is registered.</summary>
        public bool IsRegistered => ConfigValues.Clean(appId) != null;

        /// <summary>A copy.</summary>
        public FirebaseAppConfig Clone()
        {
            return new FirebaseAppConfig { appId = appId, bundleId = bundleId, apiKey = apiKey };
        }

        /// <summary>A cleaned copy (values trimmed, placeholders removed).</summary>
        public FirebaseAppConfig Normalized()
        {
            return new FirebaseAppConfig { appId = ConfigValues.Clean(appId), bundleId = ConfigValues.Clean(bundleId), apiKey = ConfigValues.Clean(apiKey) };
        }
    }

    /// <summary>
    /// The Google OAuth client the game's desktop and editor builds use to link (or sign in with) a Google account:
    /// a "Desktop app" OAuth client in the Google Cloud project behind the game's Firebase project. Public values
    /// (Google treats an installed app's client secret as not confidential); WebGL and the Firebase Unity SDK don't
    /// use it.
    /// </summary>
    [Serializable]
    public sealed class GoogleSignInConfig
    {
        /// <summary>The OAuth client id, <c>….apps.googleusercontent.com</c>.</summary>
        public string desktopClientId;

        /// <summary>The Desktop client's secret (Google requires it for the code exchange), or empty.</summary>
        public string desktopClientSecret;

        /// <summary>True when a client id is set.</summary>
        public bool IsConfigured => ConfigValues.Clean(desktopClientId) != null;

        /// <summary>A copy.</summary>
        public GoogleSignInConfig Clone()
        {
            return new GoogleSignInConfig { desktopClientId = desktopClientId, desktopClientSecret = desktopClientSecret };
        }
    }

    /// <summary>
    /// One environment's client configuration: the same values as the product's <c>client-config.md</c>
    /// (the field names match its JSON block), plus the analytics ingest key.
    /// </summary>
    [Serializable]
    public sealed class EnvironmentConfig
    {
        /// <summary>The product's id (its lowercase slug), for example <c>ironheads</c>.</summary>
        public string productId;

        /// <summary>The product's own gateway (<c>/game/*</c> routes). Records always come from here.</summary>
        public string apiBaseUrl;

        /// <summary>The product's asset CDN. Asset URLs are built from this and a record's uuid.</summary>
        public string assetCdnUrl;

        /// <summary>The shared OVID REST address for this environment, or empty where it isn't deployed.</summary>
        public string ovidApiUrl;

        /// <summary>The shared live socket (PRISM WebSocket) address, or empty where it isn't deployed.</summary>
        public string prismWsUrl;

        /// <summary>The analytics ingest URL (already ending in <c>/{product}/events</c>), or empty.</summary>
        public string analyticsIngestUrl;

        /// <summary>The product's analytics ingest key for this environment: write-only, made to ship in builds.</summary>
        public string analyticsIngestKey;

        /// <summary>The product's game Firebase project.</summary>
        public FirebaseWebConfig firebase = new FirebaseWebConfig();

        /// <summary>
        /// The names of the settings that are missing for the services given, for example
        /// <c>apiBaseUrl</c> or <c>firebase.projectId</c>. Empty when the environment is complete.
        /// </summary>
        public IReadOnlyList<string> Missing(PlaifulServices services = PlaifulServices.None)
        {
            var missing = new List<string>();
            void Require(string name, string value)
            {
                if (ConfigValues.Clean(value) == null) missing.Add(name);
            }

            Require("productId", productId);
            Require("apiBaseUrl", apiBaseUrl);
            Require("assetCdnUrl", assetCdnUrl);
            var fb = firebase ?? new FirebaseWebConfig();
            Require("firebase.projectId", fb.projectId);
            Require("firebase.webApiKey", fb.webApiKey);
            Require("firebase.authDomain", fb.authDomain);
            if ((services & PlaifulServices.Ovid) != 0) Require("ovidApiUrl", ovidApiUrl);
            if ((services & PlaifulServices.Live) != 0) Require("prismWsUrl", prismWsUrl);
            if ((services & PlaifulServices.Analytics) != 0)
            {
                Require("analyticsIngestUrl", analyticsIngestUrl);
                Require("analyticsIngestKey", analyticsIngestKey);
            }

            return missing;
        }

        /// <summary>True when nothing required for <paramref name="services"/> is missing.</summary>
        public bool IsComplete(PlaifulServices services = PlaifulServices.None)
        {
            return Missing(services).Count == 0;
        }

        /// <summary>True when the product has a game Firebase project in this environment.</summary>
        public bool HasGameFirebase => firebase != null && ConfigValues.Clean(firebase.projectId) != null;

        /// <summary>
        /// A cleaned copy: values trimmed, placeholders such as <c>(pending)</c> removed, and URLs without a
        /// trailing slash.
        /// </summary>
        public EnvironmentConfig Normalized()
        {
            var fb = firebase ?? new FirebaseWebConfig();
            return new EnvironmentConfig
            {
                productId = ConfigValues.Clean(productId),
                apiBaseUrl = ConfigValues.CleanUrl(apiBaseUrl),
                assetCdnUrl = ConfigValues.CleanUrl(assetCdnUrl),
                ovidApiUrl = ConfigValues.CleanUrl(ovidApiUrl),
                prismWsUrl = ConfigValues.CleanUrl(prismWsUrl),
                analyticsIngestUrl = ConfigValues.CleanUrl(analyticsIngestUrl),
                analyticsIngestKey = ConfigValues.Clean(analyticsIngestKey),
                firebase = new FirebaseWebConfig
                {
                    projectId = ConfigValues.Clean(fb.projectId),
                    webApiKey = ConfigValues.Clean(fb.webApiKey),
                    authDomain = ConfigValues.Clean(fb.authDomain),
                    android = (fb.android ?? new FirebaseAppConfig()).Normalized(),
                    ios = (fb.ios ?? new FirebaseAppConfig()).Normalized(),
                },
            };
        }

        /// <summary>A copy of these values.</summary>
        public EnvironmentConfig Clone()
        {
            return new EnvironmentConfig
            {
                productId = productId,
                apiBaseUrl = apiBaseUrl,
                assetCdnUrl = assetCdnUrl,
                ovidApiUrl = ovidApiUrl,
                prismWsUrl = prismWsUrl,
                analyticsIngestUrl = analyticsIngestUrl,
                analyticsIngestKey = analyticsIngestKey,
                firebase = (firebase ?? new FirebaseWebConfig()).Clone(),
            };
        }
    }

    /// <summary>Cleans configuration values the way the platform's tools do.</summary>
    public static class ConfigValues
    {
        // What the CMS writes for a value that doesn't exist yet: "(pending)", "_(pending — ...)_",
        // "(not deployed in this environment ...)", "(not captured ...)", "<placeholder>".
        private static readonly Regex Placeholder = new Regex(
            @"^\(?_?\(?(pending|not deployed|not captured|not configured)|^<.*>$|\(pending|\(not deployed|\(not captured",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The trimmed value, or null when it's empty or a CMS placeholder.</summary>
        public static string Clean(string value)
        {
            if (value == null) return null;
            var t = value.Trim();
            if (t.Length == 0 || Placeholder.IsMatch(t)) return null;
            return t;
        }

        /// <summary>Like <see cref="Clean"/>, and without trailing slashes.</summary>
        public static string CleanUrl(string value)
        {
            var t = Clean(value);
            return t == null ? null : StripSlash(t);
        }

        /// <summary>The URL without trailing slashes.</summary>
        public static string StripSlash(string url)
        {
            return url == null ? null : url.TrimEnd('/');
        }
    }
}
