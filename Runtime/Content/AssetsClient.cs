using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>How <see cref="AssetsClient.LoadTextureAsync(JObject, TextureOptions, CancellationToken)"/> builds a texture.</summary>
    public sealed class TextureOptions
    {
        /// <summary>Null for the record's image; otherwise a variant such as <c>depth</c> or <c>normal</c>.</summary>
        public string Variant { get; set; }

        /// <summary>The style's output format when known (<c>png</c>, <c>jpg</c>, <c>webp</c>); skips the guessing.</summary>
        public string Extension { get; set; }

        /// <summary>Generate mipmaps.</summary>
        public bool MipMaps { get; set; }

        /// <summary>Linear (not sRGB) colour, for data maps such as normals and depth.</summary>
        public bool Linear { get; set; }

        /// <summary>Keep a CPU copy of the pixels (for <c>GetPixels</c>); off by default to save memory.</summary>
        public bool KeepReadable { get; set; }

        /// <summary>The texture's wrap mode.</summary>
        public TextureWrapMode WrapMode { get; set; } = TextureWrapMode.Clamp;

        /// <summary>The texture's filter mode.</summary>
        public FilterMode FilterMode { get; set; } = FilterMode.Bilinear;
    }

    /// <summary>Downloaded bytes and where they came from.</summary>
    public sealed class AssetBytes
    {
        /// <summary>Creates a value.</summary>
        public AssetBytes(string url, byte[] bytes, string etag, bool fromCache)
        {
            Url = url;
            Bytes = bytes;
            ETag = etag;
            FromCache = fromCache;
        }

        /// <summary>The URL the bytes belong to.</summary>
        public string Url { get; }

        /// <summary>The file's bytes.</summary>
        public byte[] Bytes { get; }

        /// <summary>The CDN's ETag for them, or null.</summary>
        public string ETag { get; }

        /// <summary>True when the bytes were served from the disk cache (unchanged, or <c>304 Not Modified</c>).</summary>
        public bool FromCache { get; }
    }

    /// <summary>Settings for an <see cref="AssetsClient"/>.</summary>
    public sealed class AssetsClientOptions
    {
        /// <summary>The timeout for each download.</summary>
        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>When failed downloads are retried.</summary>
        public RetryPolicy Retry { get; set; } = RetryPolicy.Default;

        /// <summary>Waits between retries. Defaults to <see cref="MainThreadDispatcher.Delay"/>.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }
    }

    /// <summary>
    /// Loads a record's files from the product's CDN (<c>Plaiful.Assets</c>). URLs are built from the record's uuid
    /// (never its <c>img_url</c>), the extension is guessed <c>png</c>, <c>jpg</c>, <c>webp</c> when unknown, and
    /// downloads are kept in an ETag disk cache: an unchanged file is revalidated with <c>If-None-Match</c> and
    /// served from disk on <c>304</c>; a URL versioned by the record's content hash is served from disk directly.
    /// </summary>
    public sealed class AssetsClient
    {
        private readonly IHttp _http;
        private readonly AssetsClientOptions _options;

        /// <summary>Creates a client.</summary>
        /// <param name="http">The transport.</param>
        /// <param name="assetCdnUrl">The product's CDN for the current environment. Null leaves loads not configured.</param>
        /// <param name="cache">The disk cache; null downloads every time.</param>
        /// <param name="options">Timeouts and retries.</param>
        public AssetsClient(IHttp http, string assetCdnUrl, DiskCache cache = null, AssetsClientOptions options = null)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            CdnBaseUrl = ConfigValues.CleanUrl(assetCdnUrl);
            Cache = cache;
            _options = options ?? new AssetsClientOptions();
        }

        /// <summary>The product's CDN, without a trailing slash; null when it isn't configured.</summary>
        public string CdnBaseUrl { get; }

        /// <summary>The disk cache, or null.</summary>
        public DiskCache Cache { get; }

        /// <summary>The URLs that would be tried for one of a record's files, in order.</summary>
        public IReadOnlyList<string> GetUrls(JObject record, string variant = null, string extension = null)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            return AssetUrls.Candidates(CdnBaseUrl, record, variant, extension);
        }

        /// <summary>
        /// Loads a record's image (or a variant) as a texture. Fails with <see cref="PlaifulErrorCode.NotFound"/> when
        /// the record has no such file yet, or none of the URLs tried exists on the CDN.
        /// </summary>
        /// <param name="record">A record from <c>Plaiful.Content</c>.</param>
        /// <param name="options">Which file, and how to build the texture.</param>
        /// <param name="cancellationToken">Cancels the download.</param>
        public Task<PlaifulResult<Texture2D>> LoadTextureAsync(JObject record, TextureOptions options = null, CancellationToken cancellationToken = default)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            options = options ?? new TextureOptions();
            var uuid = AssetUrls.UuidOf(record);
            if (uuid == null)
            {
                return Task.FromResult(PlaifulResult<Texture2D>.Failure(PlaifulError.InvalidResponse(0, "The record has no uuid, so it has no files.")));
            }

            if (!AssetUrls.HasFile(record, options.Variant))
            {
                var image = string.IsNullOrEmpty(options.Variant);
                var what = image ? "an image" : "a '" + options.Variant + "' file";
                var field = (image ? "image" : options.Variant) + "_hash";
                return Task.FromResult(PlaifulResult<Texture2D>.Failure(new PlaifulError(PlaifulErrorCode.NotFound, 0, "no_file",
                    "Record " + uuid + " has no " + what + " yet (no " + field + ").")));
            }

            return LoadTextureFromUrlsAsync(uuid, AssetUrls.Candidates(CdnBaseUrl, record, options.Variant, options.Extension), options, cancellationToken);
        }

        /// <summary>
        /// Loads a record's image as a texture from a record of the game's own class (converted with Json.NET, so it
        /// needs the record's <c>uuid</c> and, ideally, <c>image_hash</c>).
        /// </summary>
        public Task<PlaifulResult<Texture2D>> LoadTextureAsync(object record, TextureOptions options = null, CancellationToken cancellationToken = default)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            return LoadTextureAsync(record as JObject ?? JObject.FromObject(record), options, cancellationToken);
        }

        /// <summary>
        /// Loads the image (or <see cref="TextureOptions.Variant"/>) of the record with <paramref name="uuid"/>,
        /// versioned by <paramref name="contentHash"/> (its <c>image_hash</c>) when known.
        /// </summary>
        public Task<PlaifulResult<Texture2D>> LoadTextureByUuidAsync(string uuid, string contentHash = null, TextureOptions options = null, CancellationToken cancellationToken = default)
        {
            if (uuid == null) throw new ArgumentNullException(nameof(uuid));
            options = options ?? new TextureOptions();
            return LoadTextureFromUrlsAsync(uuid, AssetUrls.Candidates(CdnBaseUrl, uuid, options.Variant, options.Extension, contentHash), options, cancellationToken);
        }

        /// <summary>Downloads one URL through the disk cache.</summary>
        public async Task<PlaifulResult<AssetBytes>> LoadBytesAsync(string url, CancellationToken cancellationToken = default)
        {
            if (url == null) throw new ArgumentNullException(nameof(url));
            var r = await FetchAsync(url, cancellationToken);
            if (r.Ok && !r.Value.FromCache && Cache != null) Cache.Write(url, r.Value.Bytes, r.Value.ETag);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        private async Task<PlaifulResult<Texture2D>> LoadTextureFromUrlsAsync(string uuid, IReadOnlyList<string> urls, TextureOptions options, CancellationToken cancellationToken)
        {
            if (CdnBaseUrl == null)
            {
                return PlaifulResult<Texture2D>.Failure(PlaifulError.NotConfigured("No assetCdnUrl is configured for this environment: open Window > Plaiful and write the config."));
            }

            if (urls.Count == 0)
            {
                return PlaifulResult<Texture2D>.Failure(PlaifulError.InvalidResponse(0, "'" + uuid + "' isn't a uuid an asset URL can be built from."));
            }

            var tried = new List<string>();
            foreach (var url in urls)
            {
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    var fetched = await FetchAsync(url, cancellationToken);
                    if (!fetched.Ok)
                    {
                        var missing = fetched.Error.Code == PlaifulErrorCode.NotFound || fetched.Error.Code == PlaifulErrorCode.Forbidden;
                        if (!missing)
                        {
                            await MainThreadDispatcher.SwitchToMainThread();
                            return fetched.AsFailure<Texture2D>();
                        }

                        tried.Add(url);
                        break;
                    }

                    await MainThreadDispatcher.SwitchToMainThread();
                    var texture = Decode(fetched.Value.Bytes, options, uuid);
                    if (texture != null)
                    {
                        if (!fetched.Value.FromCache && Cache != null) Cache.Write(url, fetched.Value.Bytes, fetched.Value.ETag);
                        return PlaifulResult<Texture2D>.Success(texture);
                    }

                    if (fetched.Value.FromCache && Cache != null)
                    {
                        // A damaged cached copy: drop it and download once more.
                        Cache.Remove(url);
                        continue;
                    }

                    return PlaifulResult<Texture2D>.Failure(PlaifulError.InvalidResponse(200, url + " isn't an image Unity can decode."));
                }
            }

            await MainThreadDispatcher.SwitchToMainThread();
            return PlaifulResult<Texture2D>.Failure(new PlaifulError(PlaifulErrorCode.NotFound, 404, "asset_missing",
                "No file for " + uuid + " on the CDN (tried " + string.Join(", ", tried) + ")."));
        }

        private async Task<PlaifulResult<AssetBytes>> FetchAsync(string url, CancellationToken cancellationToken)
        {
            DiskCacheEntry entry = null;
            if (Cache != null && Cache.TryGetEntry(url, out var found)) entry = found;

            // A URL versioned by the file's content hash never changes: the cached copy is the file.
            if (entry != null && IsVersioned(url))
            {
                var cached = Cache.Read(url);
                if (cached != null) return PlaifulResult<AssetBytes>.Success(new AssetBytes(url, cached, entry.ETag, true));
            }

            var request = HttpRequest.Get(url);
            request.TimeoutSeconds = _options.TimeoutSeconds;
            if (entry != null && entry.ETag != null) request.Headers["If-None-Match"] = entry.ETag;
            var sent = await SendAsync(request, cancellationToken);
            if (!sent.Ok) return sent.AsFailure<AssetBytes>();
            var response = sent.Value;

            if (response.Status == 304 && Cache != null)
            {
                var etag = response.GetHeader("ETag") ?? entry?.ETag;
                var cached = Cache.Read(url);
                if (cached != null)
                {
                    Cache.Touch(url, etag);
                    return PlaifulResult<AssetBytes>.Success(new AssetBytes(url, cached, etag, true), 304);
                }

                // The index remembered the file but the bytes are gone: download it unconditionally.
                Cache.Remove(url);
                sent = await SendAsync(HttpRequest.Get(url), cancellationToken);
                if (!sent.Ok) return sent.AsFailure<AssetBytes>();
                response = sent.Value;
            }

            if (!response.IsSuccess) return PlaifulResult<AssetBytes>.Failure(ApiClient.ErrorFrom(response));
            return PlaifulResult<AssetBytes>.Success(new AssetBytes(url, response.Body, response.GetHeader("ETag"), false), response.Status);
        }

        /// <summary>One request with retries; any HTTP status is returned as-is, only a lost request fails.</summary>
        private async Task<PlaifulResult<HttpResponse>> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var policy = _options.Retry ?? RetryPolicy.None;
            var random = new System.Random();
            for (var retries = 0; ; retries++)
            {
                HttpResponse response;
                try
                {
                    response = await _http.SendAsync(request, cancellationToken) ?? HttpResponse.Failed("no response");
                }
                catch (OperationCanceledException)
                {
                    return PlaifulResult<HttpResponse>.Failure(PlaifulError.Cancelled());
                }
                catch (Exception e)
                {
                    response = HttpResponse.Failed(e.Message);
                }

                var now = DateTimeOffset.UtcNow;
                if (!policy.ShouldRetry(request.Method, response, retries, now))
                {
                    if (!response.IsTransportFailure) return PlaifulResult<HttpResponse>.Success(response, response.Status);
                    return PlaifulResult<HttpResponse>.Failure(response.TimedOut
                        ? PlaifulError.Timeout("Downloading " + request.Url + " timed out.")
                        : PlaifulError.Network("Couldn't download " + request.Url + " (" + response.TransportError + ")."));
                }

                try
                {
                    var delay = policy.GetDelay(retries, response, now, random.NextDouble());
                    await (_options.Delay != null ? _options.Delay(delay, cancellationToken) : MainThreadDispatcher.Delay(delay, cancellationToken));
                }
                catch (OperationCanceledException)
                {
                    return PlaifulResult<HttpResponse>.Failure(PlaifulError.Cancelled());
                }
            }
        }

        private static Texture2D Decode(byte[] bytes, TextureOptions options, string name)
        {
            if (bytes == null || bytes.Length == 0) return null;
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, options.MipMaps, options.Linear) { name = name };
            if (!texture.LoadImage(bytes, !options.KeepReadable))
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(texture);
                else UnityEngine.Object.DestroyImmediate(texture);
                return null;
            }

            texture.wrapMode = options.WrapMode;
            texture.filterMode = options.FilterMode;
            return texture;
        }

        private static bool IsVersioned(string url)
        {
            return url.IndexOf("?v=", StringComparison.Ordinal) >= 0 || url.IndexOf("&v=", StringComparison.Ordinal) >= 0;
        }
    }
}
