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
        /// <summary>Records asked for per page (<c>?limit=</c>). The server's own default is 100.</summary>
        public int PageSize { get; set; } = 500;

        /// <summary>The most pages one list reads; a safety stop for a cursor that never ends.</summary>
        public int MaxPages { get; set; } = 100;
    }

    /// <summary>
    /// Reads an agent's records from the product's own gateway: <c>GET {apiBaseUrl}/game/{agent}</c>, walking
    /// <c>last_key</c> through every page. The route takes the bare agent name; the product comes from the gateway.
    /// </summary>
    public sealed class ContentReader
    {
        private static readonly Regex AgentName = new Regex("^[A-Za-z0-9][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant);
        private readonly ApiClient _api;
        private readonly ContentReaderOptions _options;

        /// <summary>Creates a reader.</summary>
        /// <param name="api">Sends the requests (with the player's token).</param>
        /// <param name="apiBaseUrl">The product's gateway, from the client configuration. Null leaves every call not configured.</param>
        /// <param name="options">Paging settings.</param>
        public ContentReader(ApiClient api, string apiBaseUrl, ContentReaderOptions options = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            ApiBaseUrl = ConfigValues.CleanUrl(apiBaseUrl);
            _options = options ?? new ContentReaderOptions();
        }

        /// <summary>The product's gateway, without a trailing slash; null when not configured.</summary>
        public string ApiBaseUrl { get; }

        /// <summary>True for a bare agent name such as <c>npc-portraits</c> (no slashes, no product prefix).</summary>
        public static bool IsAgentName(string agent)
        {
            return agent != null && AgentName.IsMatch(agent);
        }

        /// <summary>Every record of <paramref name="agent"/>, read page by page.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="agent"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="agent"/> isn't a bare agent name.</exception>
        public async Task<PlaifulResult<IReadOnlyList<JObject>>> ListAsync(string agent, CancellationToken cancellationToken = default)
        {
            CheckAgent(agent);
            if (ApiBaseUrl == null) return PlaifulResult<IReadOnlyList<JObject>>.Failure(MissingGateway());

            var records = new List<JObject>();
            var baseUrl = ApiBaseUrl + "/game/" + Uri.EscapeDataString(agent) + "?limit=" + Math.Max(1, _options.PageSize);
            string cursor = null;
            var pages = 0;
            var status = 0;
            while (true)
            {
                var url = cursor == null ? baseUrl : baseUrl + "&last_key=" + Uri.EscapeDataString(cursor);
                var page = await _api.GetJsonAsync(url, AuthMode.Required, cancellationToken);
                if (!page.Ok) return page.AsFailure<IReadOnlyList<JObject>>();
                status = page.Status;

                var items = UnwrapItems(page.Value);
                if (items == null)
                {
                    return PlaifulResult<IReadOnlyList<JObject>>.Failure(PlaifulError.InvalidResponse(page.Status,
                        "The list of '" + agent + "' isn't { items } or an array."));
                }

                foreach (var item in items)
                {
                    if (item is JObject record) records.Add(record);
                }

                pages++;
                var next = LastKeyOf(page.Value);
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

            return PlaifulResult<IReadOnlyList<JObject>>.Success(records, status);
        }

        /// <summary>Every record of <paramref name="agent"/>, converted to <typeparamref name="T"/>.</summary>
        public async Task<PlaifulResult<IReadOnlyList<T>>> ListAsync<T>(string agent, JsonSerializer serializer = null, CancellationToken cancellationToken = default)
        {
            var list = await ListAsync(agent, cancellationToken);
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

            return PlaifulResult<IReadOnlyList<T>>.Success(converted, list.Status);
        }

        /// <summary>One record: <c>GET /game/{agent}/{uuid}</c>. A missing record is a <see cref="PlaifulErrorCode.NotFound"/> failure.</summary>
        public async Task<PlaifulResult<JObject>> GetAsync(string agent, string uuid, CancellationToken cancellationToken = default)
        {
            CheckAgent(agent);
            if (uuid == null) throw new ArgumentNullException(nameof(uuid));
            if (uuid.Length == 0) throw new ArgumentException("A record uuid can't be empty.", nameof(uuid));
            if (ApiBaseUrl == null) return PlaifulResult<JObject>.Failure(MissingGateway());

            var url = ApiBaseUrl + "/game/" + Uri.EscapeDataString(agent) + "/" + Uri.EscapeDataString(uuid);
            var r = await _api.GetJsonAsync(url, AuthMode.Required, cancellationToken);
            if (!r.Ok) return r.AsFailure<JObject>();
            var record = r.Value is JObject o ? (o["item"] as JObject ?? o) : null;
            return record != null
                ? PlaifulResult<JObject>.Success(record, r.Status)
                : PlaifulResult<JObject>.Failure(PlaifulError.InvalidResponse(r.Status, "The '" + agent + "' record isn't a JSON object."));
        }

        /// <summary>One record, converted to <typeparamref name="T"/>.</summary>
        public async Task<PlaifulResult<T>> GetAsync<T>(string agent, string uuid, JsonSerializer serializer = null, CancellationToken cancellationToken = default)
        {
            var r = await GetAsync(agent, uuid, cancellationToken);
            if (!r.Ok) return r.AsFailure<T>();
            return TryConvert(r.Value, serializer, out T value, out var error)
                ? PlaifulResult<T>.Success(value, r.Status)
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

        private static void CheckAgent(string agent)
        {
            if (agent == null) throw new ArgumentNullException(nameof(agent));
            if (!IsAgentName(agent))
            {
                throw new ArgumentException("'" + agent + "' isn't a bare agent name (letters, digits, '-' and '_'; no product prefix, no slashes).", nameof(agent));
            }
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
