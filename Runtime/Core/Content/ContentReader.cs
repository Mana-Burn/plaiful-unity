using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Settings for a <see cref="ContentReader"/>.</summary>
    public sealed class ContentReaderOptions
    {
        /// <summary>The largest page the SDK asks for.</summary>
        public const int MaxPageSize = 1000;

        /// <summary>
        /// Records asked for per page (<c>?limit=</c>), from 1 to <see cref="MaxPageSize"/>; 1000 by default (the
        /// server's own default is 100). A page can hold fewer (the server's scan stops at 1 MB), so paging with
        /// <c>last_key</c> always continues until a page has none.
        /// </summary>
        public int PageSize { get; set; } = MaxPageSize;

        /// <summary>The most pages one list reads; a safety stop for a cursor that never ends.</summary>
        public int MaxPages { get; set; } = 100;

        /// <summary>When a kept copy is revalidated or refreshed (lists and single records alike).</summary>
        public ContentCacheOptions Cache { get; set; }
    }

    /// <summary>
    /// Reads an agent's records from the product's own gateway: <c>GET {apiBaseUrl}/game/{agent}</c>, walking
    /// <c>last_key</c> through every page. The route takes the bare agent name; the product comes from the gateway.
    /// With a <see cref="DiskCache"/>, every list (per agent and query) and every record read by uuid is kept on disk
    /// with its <c>ETag</c>: the next read revalidates it with <c>If-None-Match</c> and serves it on <c>304</c>; with no
    /// <c>ETag</c> it's used until it's 18 hours old; offline, or when the server refuses, it's served and the result's
    /// <see cref="PlaifulResult{T}.Cache"/> says so.
    /// </summary>
    public sealed class ContentReader
    {
        private static readonly Regex AgentName = new Regex("^[A-Za-z0-9][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant);
        private readonly ApiClient _api;
        private readonly ContentReaderOptions _options;

        /// <summary>Creates a reader.</summary>
        /// <param name="api">Sends the requests (with the player's token).</param>
        /// <param name="apiBaseUrl">The product's gateway, from the client configuration. Null leaves every call not configured.</param>
        /// <param name="options">Paging and cache settings.</param>
        /// <param name="cache">The disk cache lists and records are kept on (the assets' cache); null keeps nothing.</param>
        public ContentReader(ApiClient api, string apiBaseUrl, ContentReaderOptions options = null, DiskCache cache = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            ApiBaseUrl = ConfigValues.CleanUrl(apiBaseUrl);
            _options = options ?? new ContentReaderOptions();
            Cache = new JsonCache(cache, _options.Cache);
        }

        /// <summary>The product's gateway, without a trailing slash; null when not configured.</summary>
        public string ApiBaseUrl { get; }

        /// <summary>The kept lists and records.</summary>
        public JsonCache Cache { get; }

        /// <summary>True for a bare agent name such as <c>npc-portraits</c> (no slashes, no product prefix).</summary>
        public static bool IsAgentName(string agent)
        {
            return agent != null && AgentName.IsMatch(agent);
        }

        /// <summary>Every record of <paramref name="agent"/>, read page by page (through the cache).</summary>
        /// <exception cref="ArgumentNullException"><paramref name="agent"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="agent"/> isn't a bare agent name.</exception>
        public Task<PlaifulResult<IReadOnlyList<JObject>>> ListAsync(string agent, CancellationToken cancellationToken)
        {
            return ListAsync(agent, null, cancellationToken);
        }

        /// <summary>
        /// Every record of <paramref name="agent"/> that <paramref name="query"/> asks for, read page by page and kept
        /// on disk. The kept copy is revalidated (<c>If-None-Match</c>; a <c>304</c> serves it), refreshed by age when
        /// the server sends no <c>ETag</c>, and served when the server can't be reached or refuses: the result is then
        /// <see cref="PlaifulResult{T}.FromCache"/> with <see cref="CacheInfo.IsStale"/> and the reason in
        /// <see cref="CacheInfo.RefreshError"/>. A failure means there's no copy to serve.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="agent"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="agent"/> isn't a bare agent name, or a query parameter isn't allowed.</exception>
        public async Task<PlaifulResult<IReadOnlyList<JObject>>> ListAsync(string agent, ContentQuery query = null, CancellationToken cancellationToken = default)
        {
            CheckAgent(agent);
            var queryString = (query ?? new ContentQuery()).ToQueryString();
            if (ApiBaseUrl == null) return PlaifulResult<IReadOnlyList<JObject>>.Failure(MissingGateway());

            var what = "the '" + agent + "' records" + (queryString.Length > 0 ? " (" + queryString + ")" : string.Empty);
            var r = await Cache.ReadAsync(ListKey(agent, queryString), query?.Mode ?? CacheReadMode.Default, what,
                (validators, ct) => FetchListAsync(agent, queryString, validators, ct), null, cancellationToken);
            if (!r.Ok) return r.AsFailure<IReadOnlyList<JObject>>();
            return PlaifulResult<IReadOnlyList<JObject>>.Success(Records(r.Value.Body), r.Status, r.Cache);
        }

        /// <summary>Every record of <paramref name="agent"/>, converted to <typeparamref name="T"/>.</summary>
        public Task<PlaifulResult<IReadOnlyList<T>>> ListAsync<T>(string agent, JsonSerializer serializer = null, CancellationToken cancellationToken = default)
        {
            return ListAsync<T>(agent, null, serializer, cancellationToken);
        }

        /// <summary>The records <paramref name="query"/> asks for, converted to <typeparamref name="T"/> (with <paramref name="serializer"/> when given).</summary>
        public async Task<PlaifulResult<IReadOnlyList<T>>> ListAsync<T>(string agent, ContentQuery query, JsonSerializer serializer = null, CancellationToken cancellationToken = default)
        {
            var list = await ListAsync(agent, query, cancellationToken);
            if (!list.Ok) return list.AsFailure<IReadOnlyList<T>>();
            var converted = new List<T>(list.Value.Count);
            foreach (var record in list.Value)
            {
                if (!TryConvert(record, serializer, out T value, out var error))
                {
                    return PlaifulResult<IReadOnlyList<T>>.Failure(PlaifulError.InvalidResponse(list.Status,
                        "A '" + agent + "' record doesn't fit " + typeof(T).Name + ": " + error));
                }

                converted.Add(value);
            }

            return PlaifulResult<IReadOnlyList<T>>.Success(converted, list.Status, list.Cache);
        }

        /// <summary>
        /// The kept copy of <paramref name="agent"/>'s list for <paramref name="query"/>, read from disk now with no
        /// network (so a game can boot from it). False when there's none. The copy may be stale.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="agent"/> isn't a bare agent name, or a query parameter isn't allowed.</exception>
        public bool TryGetCached(string agent, out IReadOnlyList<JObject> items, ContentQuery query = null)
        {
            CheckAgent(agent);
            var queryString = (query ?? new ContentQuery()).ToQueryString();
            items = null;
            if (ApiBaseUrl == null || !Cache.TryRead(ListKey(agent, queryString), out var kept)) return false;
            items = Records(kept.Body);
            return true;
        }

        /// <summary>The kept copy of one record (read by uuid, or found in the agent's kept full list), with no network.</summary>
        public bool TryGetCached(string agent, string uuid, out JObject record)
        {
            CheckAgent(agent);
            CheckUuid(uuid);
            record = null;
            if (ApiBaseUrl == null) return false;
            if (Cache.TryRead(RecordKey(agent, uuid), out var kept) && kept.Body is JObject o)
            {
                record = o;
                return true;
            }

            record = FindInList(agent, uuid);
            return record != null;
        }

        /// <summary>
        /// One record: <c>GET /game/{agent}/{uuid}</c>, kept on disk by uuid and revalidated like a list. A missing
        /// record is a <see cref="PlaifulErrorCode.NotFound"/> failure (and its kept copy is dropped). When the server
        /// can't be reached, the kept copy is served, or else the record from the agent's kept full list.
        /// </summary>
        public async Task<PlaifulResult<JObject>> GetAsync(string agent, string uuid, CancellationToken cancellationToken = default)
        {
            CheckAgent(agent);
            CheckUuid(uuid);
            if (ApiBaseUrl == null) return PlaifulResult<JObject>.Failure(MissingGateway());

            var key = RecordKey(agent, uuid);
            var what = "the '" + agent + "' record " + uuid;
            var r = await Cache.ReadAsync(key, CacheReadMode.Default, what,
                (validators, ct) => FetchRecordAsync(agent, uuid, validators, ct),
                e => e.Code != PlaifulErrorCode.NotFound, cancellationToken);
            if (r.Ok)
            {
                return r.Value.Body is JObject record
                    ? PlaifulResult<JObject>.Success(record, r.Status, r.Cache)
                    : PlaifulResult<JObject>.Failure(PlaifulError.InvalidResponse(r.Status, "The '" + agent + "' record isn't a JSON object."));
            }

            if (r.Error.Code == PlaifulErrorCode.NotFound)
            {
                Cache.Remove(key);
                return r.AsFailure<JObject>();
            }

            if (r.Error.Code == PlaifulErrorCode.Cancelled) return r.AsFailure<JObject>();
            var listed = FindInList(agent, uuid);
            if (listed == null) return r.AsFailure<JObject>();
            PlaifulLog.Info("Using " + what + " from the kept list: " + r.Error.Message);
            return PlaifulResult<JObject>.Success(listed, r.Error.Status, new CacheInfo(CacheSource.Cache, null, null, null, true, r.Error));
        }

        /// <summary>One record, converted to <typeparamref name="T"/>.</summary>
        public async Task<PlaifulResult<T>> GetAsync<T>(string agent, string uuid, JsonSerializer serializer = null, CancellationToken cancellationToken = default)
        {
            var r = await GetAsync(agent, uuid, cancellationToken);
            if (!r.Ok) return r.AsFailure<T>();
            return TryConvert(r.Value, serializer, out T value, out var error)
                ? PlaifulResult<T>.Success(value, r.Status, r.Cache)
                : PlaifulResult<T>.Failure(PlaifulError.InvalidResponse(r.Status, "The '" + agent + "' record doesn't fit " + typeof(T).Name + ": " + error));
        }

        /// <summary>
        /// The records of a list reply: the <c>items</c> of <c>{ items, count, last_key }</c>, a bare array, or the
        /// one <c>item</c> of <c>{ item }</c>. Null for any other shape.
        /// </summary>
        public static JArray UnwrapItems(JToken root)
        {
            if (root is JArray array) return array;
            if (root is JObject o)
            {
                if (o["items"] is JArray items) return items;
                if (o["item"] is JObject item) return new JArray(item);
            }

            return null;
        }

        /// <summary>
        /// The cursor for the next page: the reply's <c>last_key</c> (a bare string; anything else as compact JSON),
        /// or null when there are no more pages.
        /// </summary>
        public static string LastKeyOf(JToken root)
        {
            if (!(root is JObject o)) return null;
            var key = o["last_key"];
            if (key == null || key.Type == JTokenType.Null || key.Type == JTokenType.Undefined) return null;
            var s = key.Type == JTokenType.String ? (string)key : key.ToString(Formatting.None);
            return string.IsNullOrEmpty(s) ? null : s;
        }

        /// <summary>
        /// The pages of a list, joined. The first page asks with <paramref name="validators"/>: a <c>304</c> means the
        /// kept copy is current, and so does a first page whose data version is the kept one's when more pages follow.
        /// </summary>
        private async Task<PlaifulResult<FetchedJson>> FetchListAsync(string agent, string queryString, CacheValidators validators, CancellationToken cancellationToken)
        {
            var records = new JArray();
            var baseUrl = ApiBaseUrl + "/game/" + Uri.EscapeDataString(agent) + "?limit=" + Math.Min(ContentReaderOptions.MaxPageSize, Math.Max(1, _options.PageSize)) +
                          (queryString.Length > 0 ? "&" + queryString : string.Empty);
            string cursor = null;
            string etag = null;
            string version = null;
            var pages = 0;
            var status = 0;
            while (true)
            {
                var url = cursor == null ? baseUrl : baseUrl + "&last_key=" + Uri.EscapeDataString(cursor);
                var request = HttpRequest.Get(url);
                if (pages == 0 && validators.IfNoneMatch != null) request.Headers["If-None-Match"] = validators.IfNoneMatch;
                var sent = await _api.SendAsync(request, AuthMode.Required, cancellationToken);
                if (!sent.Ok) return sent.AsFailure<FetchedJson>();
                var response = sent.Value;
                status = response.Status;
                if (pages == 0 && status == 304) return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(response, null), 304);

                var page = Parse(response, agent);
                if (!page.Ok) return page.AsFailure<FetchedJson>();
                var items = UnwrapItems(page.Value);
                if (items == null)
                {
                    return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(status,
                        "The list of '" + agent + "' isn't { items } or an array."));
                }

                var next = LastKeyOf(page.Value);
                if (pages == 0)
                {
                    etag = response.GetHeader("ETag");
                    version = response.GetHeader(JsonCache.DataVersionHeader);

                    // More pages to come, and the first one is the kept data version: the kept copy is current.
                    var current = version ?? JsonCache.UnquoteETag(etag);
                    if (next != null && validators.KnownVersion != null && current == validators.KnownVersion)
                    {
                        return PlaifulResult<FetchedJson>.Success(FetchedJson.Unchanged(etag, version, status), status);
                    }
                }

                foreach (var item in items)
                {
                    if (item is JObject record) records.Add(record);
                }

                pages++;
                if (next == null) break;
                if (pages >= _options.MaxPages)
                {
                    PlaifulLog.Warning("Listing '" + agent + "' stopped at the page cap (" + _options.MaxPages + " pages, " + records.Count + " records); more remain.");
                    break;
                }

                if (next == cursor)
                {
                    PlaifulLog.Warning("Listing '" + agent + "' stopped: the server returned the same last_key twice (" + records.Count + " records read).");
                    break;
                }

                cursor = next;
            }

            return PlaifulResult<FetchedJson>.Success(FetchedJson.Fresh(new JObject { ["items"] = records }, etag, version, status), status);
        }

        private async Task<PlaifulResult<FetchedJson>> FetchRecordAsync(string agent, string uuid, CacheValidators validators, CancellationToken cancellationToken)
        {
            var request = HttpRequest.Get(ApiBaseUrl + "/game/" + Uri.EscapeDataString(agent) + "/" + Uri.EscapeDataString(uuid));
            if (validators.IfNoneMatch != null) request.Headers["If-None-Match"] = validators.IfNoneMatch;
            var sent = await _api.SendAsync(request, AuthMode.Required, cancellationToken);
            if (!sent.Ok) return sent.AsFailure<FetchedJson>();
            if (sent.Value.Status == 304) return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(sent.Value, null), 304);
            var parsed = Parse(sent.Value, agent);
            if (!parsed.Ok) return parsed.AsFailure<FetchedJson>();
            var record = parsed.Value is JObject o ? (o["item"] as JObject ?? o) : null;
            if (record == null) return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(sent.Status, "The '" + agent + "' record isn't a JSON object."));
            return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(sent.Value, record), sent.Status);
        }

        private static PlaifulResult<JToken> Parse(HttpResponse response, string agent)
        {
            var text = response.Text;
            if (string.IsNullOrWhiteSpace(text)) return PlaifulResult<JToken>.Success(JValue.CreateNull(), response.Status);
            try
            {
                return PlaifulResult<JToken>.Success(JToken.Parse(text), response.Status);
            }
            catch (JsonException)
            {
                return PlaifulResult<JToken>.Failure(PlaifulError.InvalidResponse(response.Status, "The reply for '" + agent + "' isn't JSON."));
            }
        }

        private JObject FindInList(string agent, string uuid)
        {
            if (!Cache.TryRead(ListKey(agent, string.Empty), out var list)) return null;
            foreach (var record in Records(list.Body))
            {
                if (record["uuid"]?.Type == JTokenType.String && (string)record["uuid"] == uuid) return record;
            }

            return null;
        }

        private static IReadOnlyList<JObject> Records(JToken body)
        {
            var list = new List<JObject>();
            var items = UnwrapItems(body);
            if (items == null) return list;
            foreach (var item in items)
            {
                if (item is JObject record) list.Add(record);
            }

            return list;
        }

        // The keys name the gateway (so environments and products never mix), the agent and the sorted query; never
        // the page size or a cursor.
        private string ListKey(string agent, string queryString)
        {
            return ApiBaseUrl + "/game/" + agent + (queryString.Length > 0 ? "?" + queryString : string.Empty);
        }

        private string RecordKey(string agent, string uuid)
        {
            return ApiBaseUrl + "/game/" + agent + "/" + Uri.EscapeDataString(uuid);
        }

        private static void CheckAgent(string agent)
        {
            if (agent == null) throw new ArgumentNullException(nameof(agent));
            if (!IsAgentName(agent))
            {
                throw new ArgumentException("'" + agent + "' isn't a bare agent name (letters, digits, '-' and '_'; no product prefix, no slashes).", nameof(agent));
            }
        }

        private static void CheckUuid(string uuid)
        {
            if (uuid == null) throw new ArgumentNullException(nameof(uuid));
            if (uuid.Length == 0) throw new ArgumentException("A record uuid can't be empty.", nameof(uuid));
        }

        private static PlaifulError MissingGateway()
        {
            return PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config.");
        }

        private static bool TryConvert<T>(JObject record, JsonSerializer serializer, out T value, out string error)
        {
            try
            {
                value = serializer != null ? record.ToObject<T>(serializer) : record.ToObject<T>();
                error = null;
                return true;
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is FormatException || e is InvalidCastException)
            {
                value = default;
                error = e.Message;
                return false;
            }
        }
    }
}
