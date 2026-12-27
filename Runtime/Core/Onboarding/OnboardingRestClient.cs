using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Settings for onboarding's launch read. Every one is optional.</summary>
    public sealed class OnboardingClientOptions
    {
        /// <summary>The read's timeout. Default 10 s: it's read at launch, before the first step.</summary>
        public int TimeoutSeconds { get; set; } = 10;

        /// <summary>How the read is retried. Default once, with backoff (<c>429</c>, <c>5xx</c>, network).</summary>
        public RetryPolicy Retry { get; set; } = new RetryPolicy { MaxRetries = 1 };

        /// <summary>
        /// The kept copy's settings. By default a copy is revalidated on every read (<c>If-None-Match</c>; a
        /// <c>304</c> serves it), and a copy without an <c>ETag</c> is downloaded again (age limit 0), so an edit reaches
        /// the device on its next launch.
        /// </summary>
        public ContentCacheOptions Cache { get; set; }
    }

    /// <summary>
    /// The game's onboarding read, <c>GET {apiBaseUrl}/game/onboarding?build=</c> on the product's own gateway, with
    /// the player's token: the config version, the server's rows and the player's cohort. The reply is kept on the
    /// device per player and build, with its <c>ETag</c> (<c>"v{version}-{cohort_id}"</c>), and revalidated on the next
    /// read. <see cref="LoadAsync"/> never fails for the network or the server: it falls back to the kept copy, then to
    /// built-in steps only (<see cref="OnboardingSource.BuiltInOnly"/>). A <c>404</c> (the game has no onboarding table
    /// yet) is built-in only and drops the kept copy.
    /// </summary>
    public sealed class OnboardingRestClient
    {
        private readonly ApiClient _api;
        private readonly string _product;
        private readonly Func<string> _uid;
        private readonly OnboardingClientOptions _options;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="apiBaseUrl">The product's gateway; null leaves the read not configured (built-in only).</param>
        /// <param name="product">The product id, checked against the reply and part of the cache key; null skips the check.</param>
        /// <param name="uid">The signed-in uid (the cohort is the player's, so copies are kept per player).</param>
        /// <param name="options">Timeout, retries, cache.</param>
        /// <param name="cache">The disk cache the reply is kept on (the assets' cache); null keeps nothing.</param>
        public OnboardingRestClient(ApiClient api, string apiBaseUrl, string product, Func<string> uid, OnboardingClientOptions options = null, DiskCache cache = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            var b = ConfigValues.CleanUrl(apiBaseUrl);
            Endpoint = b == null ? null : b + "/game/onboarding";
            _product = ConfigValues.Clean(product);
            _uid = uid ?? (() => null);
            _options = options ?? new OnboardingClientOptions();
            Cache = new JsonCache(cache, _options.Cache ?? new ContentCacheOptions { MaxAgeWithoutETag = TimeSpan.Zero });
        }

        /// <summary>The route (<c>{apiBaseUrl}/game/onboarding</c>), or null when not configured.</summary>
        public string Endpoint { get; }

        /// <summary>The kept copies.</summary>
        public JsonCache Cache { get; }

        /// <summary>
        /// Reads the game's onboarding for <paramref name="build"/> (the client's build, as published with
        /// <c>plaiful onboarding builtin publish --build</c>): the server's config, else the kept copy, else built-in
        /// only, each said by <see cref="OnboardingConfig.Source"/>, with <see cref="OnboardingConfig.Error"/> saying why
        /// it isn't current. Only a cancellation fails.
        /// </summary>
        public async Task<PlaifulResult<OnboardingConfig>> LoadAsync(string build, CancellationToken cancellationToken = default)
        {
            if (Endpoint == null)
            {
                return Ok(OnboardingConfig.BuiltInOnly(PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config.")));
            }

            var uid = _uid();
            if (string.IsNullOrEmpty(uid) || _api.Tokens == null)
            {
                return Ok(OnboardingConfig.BuiltInOnly(PlaifulError.NotConfigured("Nobody is signed in: onboarding is read with the player's token (and the cohort is the player's).")));
            }

            var key = Key(uid, build);
            var url = Endpoint + (string.IsNullOrEmpty(build) ? string.Empty : "?build=" + Uri.EscapeDataString(build));
            var r = await Cache.ReadAsync(key, CacheReadMode.Default, "the onboarding steps", (validators, ct) => FetchAsync(url, validators, ct),
                error => error.Code != PlaifulErrorCode.NotFound, cancellationToken);

            if (!r.Ok)
            {
                if (r.Error.Code == PlaifulErrorCode.Cancelled) return r.AsFailure<OnboardingConfig>();
                if (r.Error.Code == PlaifulErrorCode.NotFound)
                {
                    Cache.Remove(key);
                    PlaifulLog.Info("This game has no server onboarding here (404): running the built-in steps.");
                    return Ok(OnboardingConfig.BuiltInOnly(r.Error, OnboardingCohort.ControlId));
                }

                PlaifulLog.Warning("Onboarding couldn't be read and none is kept: running the built-in steps (" + r.Error.Message + ").");
                return Ok(OnboardingConfig.BuiltInOnly(r.Error));
            }

            var config = OnboardingConfig.Parse(Body(r.Value.Body), out var problem);
            if (config == null)
            {
                // Only a kept copy can get here (a download is checked before it's kept): drop it.
                Cache.Remove(key);
                PlaifulLog.Warning("The kept onboarding couldn't be read (" + problem + ") and was dropped: running the built-in steps.");
                return Ok(OnboardingConfig.BuiltInOnly(PlaifulError.InvalidResponse(r.Status, "The kept onboarding couldn't be read: " + problem + ".")));
            }

            var info = r.Cache;
            config.Source = info == null || info.Source == CacheSource.Network ? OnboardingSource.Network : OnboardingSource.Cache;
            config.IsCurrent = info == null || info.Source != CacheSource.Cache;
            config.ETag = info?.ETag ?? r.Value.ETag;
            config.FetchedAtUtc = info?.FetchedAtUtc ?? r.Value.FetchedAtUtc;
            config.Error = info?.RefreshError;
            foreach (var p in config.Problems) PlaifulLog.Warning("Onboarding: " + p);
            return PlaifulResult<OnboardingConfig>.Success(config, r.Status, info);
        }

        /// <summary>The kept copy for <paramref name="build"/> and the signed-in player, read from disk now with no network. False when there's none.</summary>
        public bool TryGetCached(string build, out OnboardingConfig config)
        {
            config = null;
            var uid = _uid();
            if (Endpoint == null || string.IsNullOrEmpty(uid) || !Cache.TryRead(Key(uid, build), out var kept)) return false;
            config = OnboardingConfig.Parse(Body(kept.Body), out _);
            if (config == null) return false;
            config.Source = OnboardingSource.Cache;
            config.ETag = kept.ETag;
            config.FetchedAtUtc = kept.FetchedAtUtc;
            return true;
        }

        private async Task<PlaifulResult<FetchedJson>> FetchAsync(string url, CacheValidators validators, CancellationToken cancellationToken)
        {
            var request = new HttpRequest("GET", url) { TimeoutSeconds = _options.TimeoutSeconds };
            if (validators.IfNoneMatch != null) request.Headers["If-None-Match"] = validators.IfNoneMatch;
            var sent = await _api.SendAsync(request, AuthMode.Required, _options.Retry, cancellationToken);
            if (!sent.Ok) return sent.AsFailure<FetchedJson>();
            if (sent.Value.Status == 304) return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(sent.Value, null), 304);

            var raw = sent.Value.Text ?? string.Empty;
            var body = Body(new JValue(raw));
            if (body == null) return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(sent.Status, "The onboarding reply isn't JSON."));

            var config = OnboardingConfig.Parse(body, out var problem);
            if (config == null) return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(sent.Status, "The onboarding reply isn't the expected shape: " + problem + "."));
            if (_product != null && config.Product != null && config.Product != _product)
            {
                return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(sent.Status, "The onboarding reply is for " + config.Product + ", not " + _product + "."));
            }

            // Kept as the reply's text, so nothing in it (a dialogue line that looks like a date) is read as anything else.
            return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(sent.Value, new JValue(raw)), sent.Status);
        }

        /// <summary>The kept body: the reply's text, read with dates left as text (or, from an older copy, the JSON itself).</summary>
        private static JToken Body(JToken kept)
        {
            if (kept == null || kept.Type != JTokenType.String) return kept;
            try
            {
                using (var text = new StringReader((string)kept))
                using (var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double })
                {
                    var t = JToken.ReadFrom(reader);
                    return reader.Read() ? null : t; // trailing content isn't JSON
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private string Key(string uid, string build)
        {
            return Endpoint + "?product=" + Uri.EscapeDataString(_product ?? string.Empty) + "&uid=" + Uri.EscapeDataString(uid) + "&build=" + Uri.EscapeDataString(build ?? string.Empty);
        }

        private static PlaifulResult<OnboardingConfig> Ok(OnboardingConfig config)
        {
            return PlaifulResult<OnboardingConfig>.Success(config, config.Error?.Status ?? 0);
        }
    }
}
