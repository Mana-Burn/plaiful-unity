using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Where a value read through the SDK's disk cache came from.</summary>
    public enum CacheSource
    {
        /// <summary>Downloaded now (and kept for next time).</summary>
        Network,

        /// <summary>The kept copy, confirmed current by the server (<c>304 Not Modified</c>, or the same data version).</summary>
        Revalidated,

        /// <summary>The kept copy, served without the server's word: offline, the server refused, cache-only, or still young.</summary>
        Cache,
    }

    /// <summary>What a result read through the disk cache says about its value (<see cref="PlaifulResult{T}.Cache"/>).</summary>
    public sealed class CacheInfo
    {
        /// <summary>Creates one.</summary>
        public CacheInfo(CacheSource source, DateTime? fetchedAtUtc, string etag, string version, bool isStale, PlaifulError refreshError)
        {
            Source = source;
            FetchedAtUtc = fetchedAtUtc;
            ETag = etag;
            Version = version;
            IsStale = isStale;
            RefreshError = refreshError;
        }

        /// <summary>Where the value came from.</summary>
        public CacheSource Source { get; }

        /// <summary>True when the value is the kept copy (<see cref="CacheSource.Revalidated"/> or <see cref="CacheSource.Cache"/>).</summary>
        public bool FromCache => Source != CacheSource.Network;

        /// <summary>
        /// True when the copy may be out of date: it couldn't be refreshed (see <see cref="RefreshError"/>), or it was
        /// served without asking the server and is older than the cache's age limit.
        /// </summary>
        public bool IsStale { get; }

        /// <summary>When the copy was downloaded (UTC), or null.</summary>
        public DateTime? FetchedAtUtc { get; }

        /// <summary>The server's <c>ETag</c> for the copy (strong or weak, as sent), or null when the server sent none.</summary>
        public string ETag { get; }

        /// <summary>The data version: <c>X-Data-Version</c>, else the ETag without its quotes; null when the server sent neither.</summary>
        public string Version { get; }

        /// <summary>Why the copy couldn't be refreshed (offline, <c>401</c>, <c>403</c>, <c>5xx</c>…), or null.</summary>
        public PlaifulError RefreshError { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            var s = Source == CacheSource.Network ? "downloaded" : Source == CacheSource.Revalidated ? "kept copy, current" : "kept copy";
            if (IsStale) s += ", stale";
            if (RefreshError != null) s += " (" + RefreshError.Code + ")";
            return s;
        }
    }

    /// <summary>How the SDK's JSON cache (records, the OVID map) decides when to ask the server.</summary>
    public sealed class ContentCacheOptions
    {
        /// <summary>
        /// How long a kept copy the server gave no <c>ETag</c> for is used without asking again (it can't be
        /// revalidated). Default 18 hours. A copy with an <c>ETag</c> is revalidated with <c>If-None-Match</c> on every
        /// read, which costs a <c>304</c> with no body when nothing changed.
        /// </summary>
        public TimeSpan MaxAgeWithoutETag { get; set; } = TimeSpan.FromHours(18);

        /// <summary>
        /// Send <c>If-None-Match</c> to revalidate a kept copy. Null (the default) means yes, except in WebGL builds,
        /// where a header the gateway's CORS rules don't allow would fail the browser's preflight (the Unity layer sets
        /// it). When it's off, every copy is refreshed by age (<see cref="MaxAgeWithoutETag"/>), ETag or not.
        /// </summary>
        public bool? SendIfNoneMatch { get; set; }

        /// <summary>The UTC clock (for tests). Defaults to <see cref="DateTime.UtcNow"/>.</summary>
        public Func<DateTime> Clock { get; set; }
    }

    /// <summary>One kept JSON value: what the server sent, its validators, and when it was downloaded.</summary>
    public sealed class CachedJson
    {
        /// <summary>Creates one.</summary>
        public CachedJson(string key, JToken body, string etag, string version, DateTime fetchedAtUtc)
        {
            Key = key;
            Body = body;
            ETag = string.IsNullOrEmpty(etag) ? null : etag;
            Version = string.IsNullOrEmpty(version) ? null : version;
            FetchedAtUtc = fetchedAtUtc;
        }

        /// <summary>The cache key (the gateway, the route and the normalized query).</summary>
        public string Key { get; }

        /// <summary>The value (for a list, <c>{ "items": [...] }</c> with every page joined).</summary>
        public JToken Body { get; }

        /// <summary>The server's <c>ETag</c>, or null.</summary>
        public string ETag { get; }

        /// <summary>The server's <c>X-Data-Version</c>, or null.</summary>
        public string Version { get; }

        /// <summary>When it was downloaded (UTC).</summary>
        public DateTime FetchedAtUtc { get; }

        /// <summary>The version a game can show or compare: <see cref="Version"/>, else the ETag without <c>W/</c> and quotes.</summary>
        public string EffectiveVersion => Version ?? JsonCache.UnquoteETag(ETag);
    }

    /// <summary>What a cache fetch got from the server.</summary>
    public sealed class FetchedJson
    {
        private FetchedJson(bool notModified, JToken body, string etag, string version, int status)
        {
            NotModified = notModified;
            Body = body;
            ETag = string.IsNullOrEmpty(etag) ? null : etag;
            Version = string.IsNullOrEmpty(version) ? null : version;
            Status = status;
        }

        /// <summary>True when the kept copy is current (a <c>304</c>, or the same data version).</summary>
        public bool NotModified { get; }

        /// <summary>The new value (null when <see cref="NotModified"/>).</summary>
        public JToken Body { get; }

        /// <summary>The answer's <c>ETag</c>, or null.</summary>
        public string ETag { get; }

        /// <summary>The answer's <c>X-Data-Version</c>, or null.</summary>
        public string Version { get; }

        /// <summary>The HTTP status (200, or 304).</summary>
        public int Status { get; }

        /// <summary>A new value.</summary>
        public static FetchedJson Fresh(JToken body, string etag, string version, int status = 200)
        {
            return new FetchedJson(false, body, etag, version, status);
        }

        /// <summary>The kept copy is current.</summary>
        public static FetchedJson Unchanged(string etag = null, string version = null, int status = 304)
        {
            return new FetchedJson(true, null, etag, version, status);
        }

        /// <summary>The <c>ETag</c> and <c>X-Data-Version</c> of a response.</summary>
        public static FetchedJson FromResponse(HttpResponse response, JToken body)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            return response.Status == 304
                ? Unchanged(response.GetHeader("ETag"), response.GetHeader(JsonCache.DataVersionHeader))
                : Fresh(body, response.GetHeader("ETag"), response.GetHeader(JsonCache.DataVersionHeader), response.Status);
        }
    }

    /// <summary>What the cache knows when it asks the server.</summary>
    public sealed class CacheValidators
    {
        /// <summary>Creates one.</summary>
        public CacheValidators(string ifNoneMatch, string knownVersion)
        {
            IfNoneMatch = ifNoneMatch;
            KnownVersion = knownVersion;
        }

        /// <summary>The value for <c>If-None-Match</c>, or null to ask unconditionally.</summary>
        public string IfNoneMatch { get; }

        /// <summary>The kept copy's data version, or null: a multi-page list may stop after its first page when it's the same.</summary>
        public string KnownVersion { get; }
    }

    /// <summary>How one cached read treats the network.</summary>
    public enum CacheReadMode
    {
        /// <summary>Revalidate (or refresh by age), and serve the kept copy when the server can't be reached.</summary>
        Default,

        /// <summary>Only the kept copy; never the network.</summary>
        CacheOnly,

        /// <summary>Download again, unconditionally; the kept copy is still served when that fails.</summary>
        Refresh,
    }

    /// <summary>
    /// JSON values kept on the SDK's disk cache (the same <see cref="DiskCache"/> as the assets), each with its
    /// <c>ETag</c>, data version and download time. A read revalidates the copy with <c>If-None-Match</c> and serves it
    /// on <c>304</c>; with no <c>ETag</c> the copy is used until it's <see cref="ContentCacheOptions.MaxAgeWithoutETag"/>
    /// old; when the server can't be reached (or refuses) the copy is served and the result says so. A file that can't
    /// be read is dropped, never thrown. Safe to use from several threads.
    /// </summary>
    public sealed class JsonCache
    {
        /// <summary>The format name written in every kept file.</summary>
        public const string Format = "plaiful-json-cache/1";

        /// <summary>The header the gateways send the data version in (the same value as the <c>ETag</c> where both are sent).</summary>
        public const string DataVersionHeader = "X-Data-Version";

        private const string KeyPrefix = "plaiful-json:";
        private readonly object _gate = new object();
        private readonly Dictionary<string, DateTime> _validated = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        /// <summary>Creates a cache over <paramref name="disk"/> (null keeps nothing: every read goes to the server).</summary>
        public JsonCache(DiskCache disk, ContentCacheOptions options = null)
        {
            Disk = disk;
            Options = options ?? new ContentCacheOptions();
        }

        /// <summary>The disk cache underneath, or null.</summary>
        public DiskCache Disk { get; }

        /// <summary>The settings.</summary>
        public ContentCacheOptions Options { get; }

        /// <summary>True when values are kept.</summary>
        public bool Enabled => Disk != null;

        private DateTime Now => Options.Clock != null ? Options.Clock() : DateTime.UtcNow;

        private bool SendIfNoneMatch => Options.SendIfNoneMatch ?? true;

        /// <summary>The kept value for <paramref name="key"/>. A file that can't be read is dropped and reported as absent.</summary>
        public bool TryRead(string key, out CachedJson entry)
        {
            entry = null;
            if (Disk == null || key == null) return false;
            var diskKey = KeyPrefix + key;
            var bytes = Disk.Read(diskKey);
            if (bytes == null) return false;
            try
            {
                JToken root;
                using (var text = new StreamReader(new MemoryStream(bytes), Encoding.UTF8))
                using (var json = new JsonTextReader(text))
                {
                    root = JToken.ReadFrom(json);
                }

                if (!(root is JObject o) || (string)o["format"] != Format || (string)o["key"] != key || o["body"] == null)
                {
                    throw new JsonSerializationException("not a " + Format + " file for this key");
                }

                entry = new CachedJson(key, o["body"], Str(o["etag"]), Str(o["version"]), ReadDate(o["fetched_at"]));
                return true;
            }
            catch (Exception e) when (e is JsonException || e is IOException || e is FormatException || e is InvalidCastException || e is ArgumentException)
            {
                PlaifulLog.Warning("A kept copy in the Plaiful cache couldn't be read and was dropped (" + e.Message + ").");
                Disk.Remove(diskKey);
                return false;
            }
        }

        /// <summary>Keeps <paramref name="body"/> for <paramref name="key"/>.</summary>
        public bool Write(string key, JToken body, string etag, string version, DateTime fetchedAtUtc)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (body == null) throw new ArgumentNullException(nameof(body));
            if (Disk == null) return false;
            var root = new JObject
            {
                ["format"] = Format,
                ["key"] = key,
                ["etag"] = string.IsNullOrEmpty(etag) ? null : etag,
                ["version"] = string.IsNullOrEmpty(version) ? null : version,
                ["fetched_at"] = fetchedAtUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                ["body"] = body,
            };
            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                using (var text = new StreamWriter(stream, new UTF8Encoding(false), 64 * 1024, true))
                using (var json = new JsonTextWriter(text))
                {
                    root.WriteTo(json);
                }

                bytes = stream.ToArray();
            }

            lock (_gate) _validated.Remove(key);
            return Disk.Write(KeyPrefix + key, bytes, etag);
        }

        /// <summary>Drops the kept value for <paramref name="key"/>.</summary>
        public bool Remove(string key)
        {
            if (Disk == null || key == null) return false;
            lock (_gate) _validated.Remove(key);
            return Disk.Remove(KeyPrefix + key);
        }

        /// <summary>
        /// The cache information for a kept copy served without a request now: stale when it's older (since it was
        /// downloaded or last confirmed this session) than <see cref="ContentCacheOptions.MaxAgeWithoutETag"/>.
        /// </summary>
        public CacheInfo Describe(CachedJson entry, PlaifulError refreshError = null, CacheSource source = CacheSource.Cache)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            var stale = refreshError != null || Now - LastConfirmed(entry) > Options.MaxAgeWithoutETag;
            return new CacheInfo(source, entry.FetchedAtUtc, entry.ETag, entry.EffectiveVersion, stale, refreshError);
        }

        /// <summary>
        /// Reads <paramref name="key"/> the cache's way: the kept copy, revalidated or refreshed through
        /// <paramref name="fetch"/> as <paramref name="mode"/> says, and served when the server can't be reached. A
        /// failure is returned only when there's no kept copy (or the read was cancelled).
        /// </summary>
        /// <param name="key">The cache key.</param>
        /// <param name="mode">How to treat the network.</param>
        /// <param name="what">What's read, for messages (<c>the 'monsters' records</c>).</param>
        /// <param name="fetch">Asks the server, with the validators to send; answers the new value or "unchanged".</param>
        /// <param name="keepOnFailure">Whether a failure still serves the kept copy (default: every failure but a cancellation).</param>
        /// <param name="cancellationToken">Cancels the request.</param>
        public async Task<PlaifulResult<CachedJson>> ReadAsync(
            string key,
            CacheReadMode mode,
            string what,
            Func<CacheValidators, CancellationToken, Task<PlaifulResult<FetchedJson>>> fetch,
            Func<PlaifulError, bool> keepOnFailure = null,
            CancellationToken cancellationToken = default)
        {
            if (fetch == null) throw new ArgumentNullException(nameof(fetch));
            TryRead(key, out var kept);

            if (mode == CacheReadMode.CacheOnly)
            {
                return kept != null
                    ? PlaifulResult<CachedJson>.Success(kept, 0, Describe(kept))
                    : PlaifulResult<CachedJson>.Failure(new PlaifulError(PlaifulErrorCode.NotFound, 0, "not_cached", "There's no kept copy of " + what + " on this device yet."));
            }

            // No ETag (or If-None-Match is off): the copy can't be revalidated, so it's used until it's old.
            var canRevalidate = kept != null && kept.ETag != null && SendIfNoneMatch;
            if (mode == CacheReadMode.Default && kept != null && !canRevalidate && Now - LastConfirmed(kept) <= Options.MaxAgeWithoutETag)
            {
                return PlaifulResult<CachedJson>.Success(kept, 0, Describe(kept));
            }

            CacheValidators validators;
            if (mode == CacheReadMode.Refresh || kept == null) validators = new CacheValidators(null, null);
            else validators = new CacheValidators(SendIfNoneMatch ? kept.ETag ?? QuoteETag(kept.Version) : null, kept.Version ?? UnquoteETag(kept.ETag));

            var fetched = await fetch(validators, cancellationToken);
            if (fetched.Ok && fetched.Value != null && fetched.Value.NotModified && kept == null)
            {
                // Unchanged, but there's nothing kept to serve: ask once more without conditions.
                fetched = await fetch(new CacheValidators(null, null), cancellationToken);
            }

            if (fetched.Ok && fetched.Value != null)
            {
                var f = fetched.Value;
                if (f.NotModified)
                {
                    var now = Now;
                    if (f.ETag != null && f.ETag != kept.ETag)
                    {
                        // The server confirmed the copy under a new ETag: keep it with the copy from now on.
                        var renewed = new CachedJson(key, kept.Body, f.ETag, f.Version ?? kept.Version, now);
                        Write(key, renewed.Body, renewed.ETag, renewed.Version, renewed.FetchedAtUtc);
                        kept = renewed;
                    }
                    else
                    {
                        lock (_gate) _validated[key] = now;
                    }

                    return PlaifulResult<CachedJson>.Success(kept, f.Status, new CacheInfo(CacheSource.Revalidated, kept.FetchedAtUtc, kept.ETag, kept.EffectiveVersion, false, null));
                }

                var entry = new CachedJson(key, f.Body, f.ETag, f.Version, Now);
                Write(key, entry.Body, entry.ETag, entry.Version, entry.FetchedAtUtc);
                return PlaifulResult<CachedJson>.Success(entry, f.Status, new CacheInfo(CacheSource.Network, entry.FetchedAtUtc, entry.ETag, entry.EffectiveVersion, false, null));
            }

            var error = fetched.Ok ? PlaifulError.InvalidResponse(fetched.Status, "No value for " + what + ".") : fetched.Error;
            if (kept != null && error.Code != PlaifulErrorCode.Cancelled && (keepOnFailure == null || keepOnFailure(error)))
            {
                PlaifulLog.Info("Using the kept copy of " + what + ": " + error.Message);
                return PlaifulResult<CachedJson>.Success(kept, error.Status, Describe(kept, error));
            }

            return PlaifulResult<CachedJson>.Failure(error);
        }

        /// <summary>An ETag without <c>W/</c> and its quotes (<c>W/"v7"</c> is <c>v7</c>); null stays null.</summary>
        public static string UnquoteETag(string etag)
        {
            if (string.IsNullOrEmpty(etag)) return null;
            var s = etag.Trim();
            if (s.StartsWith("W/", StringComparison.Ordinal)) s = s.Substring(2);
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"') s = s.Substring(1, s.Length - 2);
            return s.Length == 0 ? null : s;
        }

        /// <summary>A data version as a strong ETag (<c>v7</c> is <c>"v7"</c>); null stays null.</summary>
        public static string QuoteETag(string version)
        {
            if (string.IsNullOrEmpty(version)) return null;
            return version.IndexOf('"') >= 0 ? null : "\"" + version + "\"";
        }

        private DateTime LastConfirmed(CachedJson entry)
        {
            lock (_gate)
            {
                return _validated.TryGetValue(entry.Key, out var at) && at > entry.FetchedAtUtc ? at : entry.FetchedAtUtc;
            }
        }

        private static string Str(JToken t)
        {
            return t != null && t.Type == JTokenType.String ? (string)t : null;
        }

        private static DateTime ReadDate(JToken t)
        {
            if (t == null) throw new FormatException("no fetched_at");
            if (t.Type == JTokenType.Date) return ((DateTime)t).ToUniversalTime();
            if (t.Type == JTokenType.String) return DateTime.Parse((string)t, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            throw new FormatException("fetched_at isn't a date");
        }
    }
}
