using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>A creation without its data, as a list returns it.</summary>
    [Preserve]
    public class CreationSummary
    {
        /// <summary>The creation's id (client-generated, <c>[A-Za-z0-9_-]{8,64}</c>).</summary>
        [JsonProperty("creation_id")] public string CreationId { get; set; }

        /// <summary>The collection it's in.</summary>
        [JsonProperty("collection")] public string Collection { get; set; }

        /// <summary>The version: send it as <c>expected_version</c> to replace or delete.</summary>
        [JsonProperty("creation_version")] public long CreationVersion { get; set; }

        /// <summary>The player's name for it (render as text).</summary>
        [JsonProperty("name")] public string Name { get; set; }

        /// <summary>The game's small metadata object (at most 2 KiB; keep your format version here).</summary>
        [JsonProperty("meta")] public JObject Meta { get; set; }

        /// <summary>The stored data's size in UTF-8 bytes.</summary>
        [JsonProperty("size_bytes")] public long SizeBytes { get; set; }

        /// <summary>When it was created (UTC).</summary>
        [JsonProperty("created_at")] public string CreatedAt { get; set; }

        /// <summary>When it was last replaced (UTC).</summary>
        [JsonProperty("updated_at")] public string UpdatedAt { get; set; }
    }

    /// <summary>A creation with its data.</summary>
    [Preserve]
    public sealed class Creation : CreationSummary
    {
        /// <summary>The game's data (its own format; untrusted player data).</summary>
        [JsonProperty("data")] public JObject Data { get; set; }
    }

    /// <summary>What a create or replace sends: the whole creation.</summary>
    public sealed class CreationBody
    {
        /// <summary>Creates a body.</summary>
        public CreationBody(string name, JObject meta, JObject data)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Meta = meta ?? new JObject();
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        /// <summary>The name (1 to 64 characters).</summary>
        public string Name { get; }

        /// <summary>The metadata object.</summary>
        public JObject Meta { get; }

        /// <summary>The data object.</summary>
        public JObject Data { get; }

        /// <summary>The JSON body, with <c>expected_version</c> for a replace.</summary>
        public JObject ToJson(long? expectedVersion = null)
        {
            var o = new JObject { ["name"] = Name, ["meta"] = Meta.DeepClone(), ["data"] = Data.DeepClone() };
            if (expectedVersion.HasValue) o["expected_version"] = expectedVersion.Value;
            return o;
        }
    }

    /// <summary>
    /// A player's private creations in one collection (<c>/game/player-creations/{collection}</c>,
    /// PLAYER_CREATIONS_API.md): designs, levels, decks. Reads back off on <c>429</c>; writes are never retried, and
    /// every write is versioned. A collection must be enabled for the product, or its routes answer <c>404</c>.
    /// </summary>
    public sealed class CreationsClient
    {
        private static readonly Regex CollectionName = new Regex("^[a-z][a-z0-9-]{0,31}$", RegexOptions.CultureInvariant);
        private static readonly Regex CreationIdPattern = new Regex("^[A-Za-z0-9_-]{8,64}$", RegexOptions.CultureInvariant);
        private const int MaxPages = 20;
        private readonly ApiClient _api;
        private readonly string _root;

        /// <summary>Creates a client for one collection.</summary>
        /// <exception cref="ArgumentException"><paramref name="collection"/> isn't a valid collection name.</exception>
        public CreationsClient(ApiClient api, string apiBaseUrl, string collection)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            if (collection == null) throw new ArgumentNullException(nameof(collection));
            if (!IsCollectionName(collection))
            {
                throw new ArgumentException("'" + collection + "' isn't a collection name (a lowercase letter, then up to 31 lowercase letters, digits or '-').", nameof(collection));
            }

            Collection = collection;
            var b = ConfigValues.CleanUrl(apiBaseUrl);
            _root = b == null ? null : b + "/game/player-creations/" + collection;
        }

        /// <summary>The collection's name.</summary>
        public string Collection { get; }

        /// <summary>True for a valid collection name.</summary>
        public static bool IsCollectionName(string name)
        {
            return name != null && CollectionName.IsMatch(name) && name != "random";
        }

        /// <summary>True for a valid creation id.</summary>
        public static bool IsCreationId(string id)
        {
            return id != null && CreationIdPattern.IsMatch(id);
        }

        /// <summary>A new creation id: <paramref name="prefix"/>, the time, and randomness (matches <c>[A-Za-z0-9_-]{8,64}</c>).</summary>
        public static string NewId(string prefix = "c_")
        {
            var bytes = new byte[10];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var time = Convert.ToString(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 16);
            var id = (prefix ?? string.Empty) + time + IdTokenClaims.Base64UrlEncode(bytes);
            return id.Length > 64 ? id.Substring(0, 64) : id;
        }

        /// <summary>Every summary in the collection, newest first, following the server's cursor.</summary>
        public async Task<PlaifulResult<IReadOnlyList<CreationSummary>>> ListAsync(CancellationToken cancellationToken = default)
        {
            if (_root == null) return PlaifulResult<IReadOnlyList<CreationSummary>>.Failure(MissingGateway());
            var all = new List<CreationSummary>();
            string cursor = null;
            var status = 0;
            for (var page = 0; page < MaxPages; page++)
            {
                var url = cursor == null ? _root : _root + "?cursor=" + Uri.EscapeDataString(cursor);
                var r = await _api.GetJsonAsync(url, AuthMode.Required, cancellationToken);
                if (!r.Ok) return r.AsFailure<IReadOnlyList<CreationSummary>>();
                status = r.Status;
                if (r.Value is JObject o && o["creations"] is JArray items)
                {
                    foreach (var item in items)
                    {
                        if (!(item is JObject c)) continue;
                        try
                        {
                            all.Add(c.ToObject<CreationSummary>());
                        }
                        catch (JsonException)
                        {
                            return PlaifulResult<IReadOnlyList<CreationSummary>>.Failure(PlaifulError.InvalidResponse(r.Status, "A creation summary couldn't be read."));
                        }
                    }

                    var next = o["cursor"]?.Type == JTokenType.String ? (string)o["cursor"] : null;
                    if (string.IsNullOrEmpty(next) || next == cursor) break;
                    cursor = next;
                }
                else
                {
                    return PlaifulResult<IReadOnlyList<CreationSummary>>.Failure(PlaifulError.InvalidResponse(r.Status, "The creations list isn't { creations }."));
                }
            }

            return PlaifulResult<IReadOnlyList<CreationSummary>>.Success(all, status);
        }

        /// <summary>One creation with its data. A missing one is <see cref="PlaifulErrorCode.NotFound"/> (<c>creation_not_found</c>).</summary>
        public Task<PlaifulResult<Creation>> GetAsync(string creationId, CancellationToken cancellationToken = default)
        {
            CheckId(creationId);
            return One("GET", "/" + creationId, null, cancellationToken);
        }

        /// <summary>
        /// Creates a creation (<c>PUT</c> without <c>expected_version</c>). <c>409 creation_exists</c> after a timeout
        /// means the first try probably landed: GET it to confirm. <c>409 collection_full</c>: ask the player to delete one.
        /// </summary>
        public Task<PlaifulResult<Creation>> CreateAsync(string creationId, CreationBody body, CancellationToken cancellationToken = default)
        {
            CheckId(creationId);
            if (body == null) throw new ArgumentNullException(nameof(body));
            return One("PUT", "/" + creationId, body.ToJson(), cancellationToken);
        }

        /// <summary>Replaces a creation whole. <c>409 creation_version_conflict</c>: reload; never blind-retry.</summary>
        public Task<PlaifulResult<Creation>> ReplaceAsync(string creationId, long expectedVersion, CreationBody body, CancellationToken cancellationToken = default)
        {
            CheckId(creationId);
            if (body == null) throw new ArgumentNullException(nameof(body));
            return One("PUT", "/" + creationId, body.ToJson(expectedVersion), cancellationToken);
        }

        /// <summary>Deletes a creation at <paramref name="expectedVersion"/>.</summary>
        public async Task<PlaifulResult<bool>> DeleteAsync(string creationId, long expectedVersion, CancellationToken cancellationToken = default)
        {
            CheckId(creationId);
            if (_root == null) return PlaifulResult<bool>.Failure(MissingGateway());
            var r = await _api.SendAsync(new HttpRequest("DELETE", _root + "/" + creationId + "?expected_version=" + expectedVersion), AuthMode.Required, cancellationToken);
            return r.Ok ? PlaifulResult<bool>.Success(true, r.Status) : r.AsFailure<bool>();
        }

        private async Task<PlaifulResult<Creation>> One(string method, string path, JObject body, CancellationToken cancellationToken)
        {
            if (_root == null) return PlaifulResult<Creation>.Failure(MissingGateway());
            var r = await _api.SendJsonAsync(method, _root + path, body, AuthMode.Required, cancellationToken);
            if (!r.Ok) return r.AsFailure<Creation>();
            if (r.Value is JObject o && o["creation"] is JObject c)
            {
                try
                {
                    return PlaifulResult<Creation>.Success(c.ToObject<Creation>(), r.Status);
                }
                catch (JsonException)
                {
                    // fall through
                }
            }

            return PlaifulResult<Creation>.Failure(PlaifulError.InvalidResponse(r.Status, "The reply isn't { creation }."));
        }

        private static void CheckId(string creationId)
        {
            if (creationId == null) throw new ArgumentNullException(nameof(creationId));
            if (!IsCreationId(creationId)) throw new ArgumentException("'" + creationId + "' isn't a creation id ([A-Za-z0-9_-], 8 to 64 characters).", nameof(creationId));
        }

        private static PlaifulError MissingGateway()
        {
            return PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config.");
        }
    }
}
