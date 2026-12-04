using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Settings for OVID's REST client. Every one is optional.</summary>
    public sealed class OvidClientOptions
    {
        /// <summary>The timeout of each OVID request. Default 30 s (a narrative request can be slow).</summary>
        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>
        /// How OVID's reads (<c>/v1/narrative</c>, <c>npc-offers</c>, <c>lore/eligible</c>, the codex, the map) are
        /// retried: they're POSTs but safe to repeat (a <c>503</c> recorded nothing). Default: twice, with backoff.
        /// Writes are never retried by themselves.
        /// </summary>
        public RetryPolicy ReadRetry { get; set; } = new RetryPolicy { MaxRetries = 2, RetryWrites = true };

        /// <summary>The checks on delivered quests (<see cref="NarrativeValidator"/>); the product is always the config's.</summary>
        public NarrativeValidationOptions Validation { get; set; }

        /// <summary>Where OVID's traffic is reported, or null.</summary>
        public INarrativeTelemetry Telemetry { get; set; }

        /// <summary>When the kept copy of the map is revalidated or refreshed (as for records: ETag, else 18 hours).</summary>
        public ContentCacheOptions MapCache { get; set; }
    }

    /// <summary>
    /// OVID's REST API for one product (<c>ovidApiUrl</c>): the session reads, <c>/v1/narrative</c>, the progress
    /// reports, lore and the codex. Every call sends the player's Firebase ID token; the gateway takes the product and
    /// the player from it. Bodies name the configured <c>product</c> and the token's uid as <c>player_id</c>. A
    /// <c>403</c> with no code (a rejected token) refreshes the token once and retries once. Never throws for network,
    /// configuration or sign-in failures. Lifted from Mana Burn's <c>NarrativeClientService</c>, with the uid in place
    /// of the email and the product from the config.
    /// </summary>
    public sealed class OvidRestClient
    {
        private readonly ApiClient _api;
        private readonly Func<string> _uid;
        private readonly OvidClientOptions _options;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="ovidApiUrl">The shared OVID REST address for the environment.</param>
        /// <param name="product">The product id from the config.</param>
        /// <param name="uid">The signed-in player's Firebase uid.</param>
        /// <param name="options">Timeouts, retries, validation, telemetry.</param>
        /// <param name="cache">The disk cache the map is kept on (the assets' cache); null keeps nothing.</param>
        public OvidRestClient(ApiClient api, string ovidApiUrl, string product, Func<string> uid, OvidClientOptions options = null, DiskCache cache = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            BaseUrl = ConfigValues.CleanUrl(ovidApiUrl);
            Product = ConfigValues.Clean(product);
            _uid = uid ?? (() => null);
            _options = options ?? new OvidClientOptions();
            MapCache = new JsonCache(cache, _options.MapCache);
        }

        /// <summary>The kept copies of the map.</summary>
        public JsonCache MapCache { get; }

        /// <summary>The OVID REST address, or null when the environment has none.</summary>
        public string BaseUrl { get; }

        /// <summary>The product every call names.</summary>
        public string Product { get; }

        /// <summary>The player calls are made for (the token's uid), or null.</summary>
        public string PlayerId => _uid();

        // ---- Session start -------------------------------------------------------------------------------------

        /// <summary><c>GET /ovid/player/{uid}</c>: the player's OVID profile (for example its archetype).</summary>
        public async Task<PlaifulResult<OvidPlayer>> GetPlayerAsync(CancellationToken cancellationToken = default)
        {
            var uid = PlayerId;
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<OvidPlayer>.Failure(NotSignedIn());
            var r = await CallAsync("GET", "/ovid/player/" + Uri.EscapeDataString(uid), null, true, cancellationToken);
            return Read<OvidPlayer>(r, "the player's OVID profile");
        }

        /// <summary>
        /// <c>GET /game/ovid/map?location_type=…&amp;limit=…</c>: the game's places. <paramref name="limit"/> counts
        /// every row of the map before the type filter, so set it above the total number of places. The reply is kept
        /// on disk per location type (and product) and revalidated like records: <c>If-None-Match</c> and a
        /// <c>304</c>; with no <c>ETag</c>, refreshed after 18 hours; offline, or refused, the kept copy is served and
        /// the result's <see cref="PlaifulResult{T}.Cache"/> says so.
        /// </summary>
        public Task<PlaifulResult<OvidMap>> GetMapAsync(string locationType = null, int limit = 500, CancellationToken cancellationToken = default)
        {
            return GetMapAsync(locationType, limit, CacheReadMode.Default, cancellationToken);
        }

        /// <summary><c>GET /game/ovid/map</c>, reading the kept copy as <paramref name="mode"/> says (only it, or a fresh download).</summary>
        public async Task<PlaifulResult<OvidMap>> GetMapAsync(string locationType, int limit, CacheReadMode mode, CancellationToken cancellationToken = default)
        {
            var missing = Missing();
            if (missing != null) return PlaifulResult<OvidMap>.Failure(missing);
            var path = "/game/ovid/map" + OvidRequests.MapQuery(locationType, limit);
            var what = "the map" + (string.IsNullOrEmpty(locationType) ? string.Empty : " (" + locationType + ")");
            var r = await MapCache.ReadAsync(MapKey(locationType), mode, what, async (validators, ct) =>
            {
                var sent = await CallHttpAsync("GET", path, null, true, validators.IfNoneMatch, ct);
                if (!sent.Ok) return sent.AsFailure<FetchedJson>();
                if (sent.Value.Status == 304) return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(sent.Value, null), 304);
                var parsed = ParseJson(sent.Value, "GET", path);
                if (!parsed.Ok) return parsed.AsFailure<FetchedJson>();
                var check = Read<OvidMap>(parsed, what);
                if (!check.Ok) return check.AsFailure<FetchedJson>();
                return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(sent.Value, parsed.Value), sent.Status);
            }, null, cancellationToken);
            if (!r.Ok) return r.AsFailure<OvidMap>();
            var map = OvidJson.ToObject<OvidMap>(r.Value.Body);
            return map != null
                ? PlaifulResult<OvidMap>.Success(map, r.Status, r.Cache)
                : PlaifulResult<OvidMap>.Failure(PlaifulError.InvalidResponse(r.Status, "The kept map isn't the expected shape."));
        }

        /// <summary>The kept copy of the map for <paramref name="locationType"/>, read from disk now with no network. False when there's none.</summary>
        public bool TryGetCachedMap(string locationType, out OvidMap map)
        {
            map = null;
            if (BaseUrl == null || Product == null || !MapCache.TryRead(MapKey(locationType), out var kept)) return false;
            map = OvidJson.ToObject<OvidMap>(kept.Body);
            return map != null;
        }

        /// <summary>
        /// <c>GET /ovid/public/{category}?product=…</c>, without sign-in: reviewed flavor content (<c>missions</c>,
        /// <c>mission-briefing</c>, <c>lore-fragment</c>, <c>faction-flavor</c>).
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="category"/> isn't one of the public categories.</exception>
        public async Task<PlaifulResult<JToken>> GetPublicAsync(string category, CancellationToken cancellationToken = default)
        {
            var ok = false;
            foreach (var c in OvidRequests.PublicCategories) ok |= c == category;
            if (!ok) throw new ArgumentException("The public categories are " + string.Join(", ", OvidRequests.PublicCategories) + ".", nameof(category));
            var missing = Missing();
            if (missing != null) return PlaifulResult<JToken>.Failure(missing);
            return await _api.SendJsonAsync("GET", BaseUrl + "/ovid/public/" + category + "?product=" + Uri.EscapeDataString(Product), null, AuthMode.None, _options.ReadRetry, cancellationToken);
        }

        // ---- Reads ---------------------------------------------------------------------------------------------

        /// <summary>
        /// <c>POST /v1/narrative</c>: the quests, choice encounters, lore and ambient content for the player now. Call it
        /// when the player enters a settlement and after each quest resolves. Quests that fail the SDK's checks move to
        /// <see cref="NarrativeResponse.Rejected"/>.
        /// </summary>
        public async Task<PlaifulResult<NarrativeResponse>> GetNarrativeAsync(NarrativeRequest request, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.Narrative(request, Product, PlayerId);
            if (!body.Ok) return body.AsFailure<NarrativeResponse>();
            var started = Stopwatch.StartNew();
            Track("ovid_request_sent", new Dictionary<string, object>
            {
                ["request_type"] = request.RequestType,
                ["macro"] = request.TemporalContext?.Macro ?? 0,
                ["meso"] = request.TemporalContext?.Meso ?? 0,
                ["week"] = request.TemporalContext?.Week ?? 0,
            });
            var r = await CallAsync("POST", "/v1/narrative", body.Value, true, cancellationToken);
            var read = Read<NarrativeResponse>(r, "the narrative");
            if (!read.Ok)
            {
                TrackError("ovid_request_failed", read.Error, started);
                return read;
            }

            var response = NarrativeValidator.Validate(read.Value, ValidationOptions());
            LogRejected(response.Rejected, "/v1/narrative");
            Track("ovid_response_received", new Dictionary<string, object>
            {
                ["status_code"] = read.Status,
                ["latency_ms"] = started.ElapsedMilliseconds,
                ["response_id"] = response.ResponseId ?? "unknown",
                ["quest_count"] = response.Quests.Count,
                ["encounter_count"] = response.Encounters.Count,
                ["rejected_count"] = response.Rejected.Count,
            });
            return PlaifulResult<NarrativeResponse>.Success(response, read.Status);
        }

        /// <summary>
        /// <c>POST /v1/npc-offers</c>: what one NPC offers the player (its quests, lore and shop). Nothing is recorded.
        /// <c>404</c> carries <c>unknown_npc</c>, <c>unknown_location</c> or <c>not_at_location</c> as the error's server code.
        /// </summary>
        public async Task<PlaifulResult<NpcOffers>> GetNpcOffersAsync(NpcOffersRequest request, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.NpcOffers(request, Product, PlayerId);
            if (!body.Ok) return body.AsFailure<NpcOffers>();
            var r = Read<NpcOffers>(await CallAsync("POST", "/v1/npc-offers", body.Value, true, cancellationToken), "the NPC's offers");
            if (!r.Ok) return r;
            var offers = NarrativeValidator.Validate(r.Value, ValidationOptions());
            LogRejected(offers.Rejected, "/v1/npc-offers");
            return PlaifulResult<NpcOffers>.Success(offers, r.Status);
        }

        /// <summary><c>POST /v1/lore/eligible</c>: snippets this player could find now (pick from them if the pool is client-owned).</summary>
        public async Task<PlaifulResult<EligibleLore>> GetEligibleLoreAsync(string region = null, int? limit = null, string npc = null, TemporalContext temporalContext = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.LoreEligible(Product, PlayerId, region, limit, npc, temporalContext);
            if (!body.Ok) return body.AsFailure<EligibleLore>();
            return Read<EligibleLore>(await CallAsync("POST", "/v1/lore/eligible", body.Value, true, cancellationToken), "the eligible lore");
        }

        /// <summary><c>POST /v1/codex</c>: what this player has found.</summary>
        public async Task<PlaifulResult<Codex>> GetCodexAsync(CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.Codex(Product, PlayerId);
            if (!body.Ok) return body.AsFailure<Codex>();
            return Read<Codex>(await CallAsync("POST", "/v1/codex", body.Value, true, cancellationToken), "the codex");
        }

        /// <summary><c>POST /v1/codex/world</c>: what the whole world knows (world-known snippets and community-revealed sets).</summary>
        public async Task<PlaifulResult<WorldCodex>> GetWorldCodexAsync(CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.WorldCodex(Product);
            if (!body.Ok) return body.AsFailure<WorldCodex>();
            return Read<WorldCodex>(await CallAsync("POST", "/v1/codex/world", body.Value, true, cancellationToken), "the world codex");
        }

        /// <summary>
        /// The quests this player can take now, as a pool to preview (a settlement's board, a debug list):
        /// <c>POST /v1/narrative</c> with <c>request_type: "QUEST"</c>, whatever <paramref name="request"/> says, and its
        /// quests after the SDK's checks (each keeps its <see cref="OvidQuest.Raw"/>; the dropped ones are logged with
        /// their reasons). Nothing is accepted until <see cref="StartQuestAsync"/>. Set
        /// <see cref="NarrativeRequest.Settlement"/> for one place, and <see cref="NarrativeRequest.ForceRefresh"/> to
        /// see quests already delivered this window. (The older <c>GET /ovid/quests</c> is a staff route a game's token
        /// can't use.)
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        public async Task<PlaifulResult<IReadOnlyList<OvidQuest>>> GetQuestPoolAsync(NarrativeRequest request, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var r = await GetNarrativeAsync(new NarrativeRequest
            {
                RequestType = NarrativeRequestTypes.Quest,
                TemporalContext = request.TemporalContext,
                PlayerContext = request.PlayerContext,
                Settlement = request.Settlement,
                Cursor = request.Cursor,
                ForceRefresh = request.ForceRefresh,
            }, cancellationToken);
            return r.Ok ? PlaifulResult<IReadOnlyList<OvidQuest>>.Success(r.Value.Quests, r.Status) : r.AsFailure<IReadOnlyList<OvidQuest>>();
        }

        // ---- Resets (debug and "new game"; never retried by themselves) ----------------------------------------

        /// <summary>
        /// <c>POST /v1/reset-series</c> (<c>{ product, player_id, series_id }</c>): the player's progress through one
        /// series starts over. Call <see cref="ResetDeliveryAsync"/> afterwards so its quests are delivered again.
        /// </summary>
        public async Task<PlaifulResult<JObject>> ResetSeriesAsync(string seriesId, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.ResetSeries(seriesId, Product, PlayerId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/reset-series", body.Value, false, cancellationToken), "reset-series");
        }

        /// <summary>
        /// <c>POST /v1/reset-progress</c> (<c>{ product, player_id }</c>): every quest's progress for the player is
        /// wiped. Clear the game's own quest log too (the narrative request sends it), then call
        /// <see cref="ResetDeliveryAsync"/>.
        /// </summary>
        public async Task<PlaifulResult<JObject>> ResetProgressAsync(CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.PlayerOnly(Product, PlayerId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/reset-progress", body.Value, false, cancellationToken), "reset-progress");
        }

        /// <summary>
        /// <c>POST /v1/reset-delivery</c> (<c>{ product, player_id }</c>): the server forgets what it delivered this
        /// window, so the next <c>/v1/narrative</c> delivers again.
        /// </summary>
        public async Task<PlaifulResult<JObject>> ResetDeliveryAsync(CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.PlayerOnly(Product, PlayerId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/reset-delivery", body.Value, false, cancellationToken), "reset-delivery");
        }

        // ---- Any other route -----------------------------------------------------------------------------------

        /// <summary>
        /// Calls an OVID route the SDK has no method for, with the SDK's rules: the player's token (a bare <c>403</c>
        /// refreshes it once), retries for a <c>GET</c> (writes are never retried), errors in the result. A body
        /// (<c>POST</c>, <c>PUT</c>, <c>PATCH</c>) gets <c>product</c> and <c>player_id</c> set to the configured
        /// product and the signed-in uid; a <c>GET</c> or <c>DELETE</c> gets <c>?product=</c> unless its query names one.
        /// </summary>
        /// <param name="method"><c>GET</c>, <c>POST</c>, <c>PUT</c>, <c>PATCH</c> or <c>DELETE</c>.</param>
        /// <param name="path">The route on the OVID host, such as <c>/v1/my-route</c> (a query is allowed); see <see cref="OvidRequests.CheckPath"/>.</param>
        /// <param name="body">The JSON body for a write, or null.</param>
        /// <param name="cancellationToken">Cancels the request.</param>
        /// <exception cref="ArgumentException">The method isn't one of those, the path isn't relative and clean, or a GET or DELETE has a body.</exception>
        public async Task<PlaifulResult<JToken>> SendAsync(string method, string path, JObject body = null, CancellationToken cancellationToken = default)
        {
            if (method == null) throw new ArgumentNullException(nameof(method));
            var m = method.ToUpperInvariant();
            var route = OvidRequests.CheckPath(path);
            var write = m == "POST" || m == "PUT" || m == "PATCH";
            if (!write && m != "GET" && m != "DELETE") throw new ArgumentException("The method must be GET, POST, PUT, PATCH or DELETE.", nameof(method));
            if (!write && body != null) throw new ArgumentException(m + " can't carry a body: put the values in the path's query.", nameof(body));
            var missing = Missing();
            if (missing != null) return PlaifulResult<JToken>.Failure(missing);

            JObject sent = null;
            if (write)
            {
                var b = OvidRequests.WithIdentity(body, Product, PlayerId);
                if (!b.Ok) return b.AsFailure<JToken>();
                sent = b.Value;
            }
            else if (!HasQueryParam(route, "product"))
            {
                route += (route.IndexOf('?') >= 0 ? "&" : "?") + "product=" + Uri.EscapeDataString(Product);
            }

            return await CallAsync(m, route, sent, m == "GET", cancellationToken);
        }

        // ---- Writes (never retried by themselves) --------------------------------------------------------------

        /// <summary><c>POST /v1/quest-start</c>: the player accepted the quest. Each call records a new start.</summary>
        public async Task<PlaifulResult<QuestStarted>> StartQuestAsync(string questId, JObject details = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.QuestStart(questId, Product, PlayerId, details);
            if (!body.Ok) return body.AsFailure<QuestStarted>();
            return Read<QuestStarted>(await CallAsync("POST", "/v1/quest-start", body.Value, false, cancellationToken), "quest-start");
        }

        /// <summary><c>POST /v1/quest-stage</c>: a stage completed (use the stage words; interstitials are timed from these).</summary>
        public async Task<PlaifulResult<JObject>> ReportStageAsync(StageReport report, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.QuestStage(report, Product, PlayerId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/quest-stage", body.Value, false, cancellationToken), "quest-stage");
        }

        /// <summary>
        /// <c>POST /v1/quest-resolution</c>: the quest ended (<see cref="QuestResults"/>). Send it for every quest that
        /// ends, failures and abandons included, and to close a pushed interstitial (its <c>questId</c>).
        /// </summary>
        public async Task<PlaifulResult<JObject>> ResolveQuestAsync(string questId, string result, IEnumerable<string> keyChoices = null, long? completionTimeMs = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.QuestResolution(questId, result, Product, PlayerId, keyChoices, completionTimeMs);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/quest-resolution", body.Value, false, cancellationToken), "quest-resolution");
        }

        /// <summary><c>POST /v1/encounter-resolution</c>: the player's choice in a choice encounter.</summary>
        public async Task<PlaifulResult<JObject>> ResolveEncounterAsync(string encounterId, string choice, IEnumerable<string> flagsApplied = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.EncounterResolution(encounterId, choice, Product, PlayerId, flagsApplied);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/encounter-resolution", body.Value, false, cancellationToken), "encounter-resolution");
        }

        /// <summary><c>POST /v1/lore-discovery</c>: lore found (with the catalog ids; a repeat is a no-op).</summary>
        public async Task<PlaifulResult<JObject>> DiscoverLoreAsync(LoreDiscovery discovery, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.LoreDiscovery(discovery, Product, PlayerId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/lore-discovery", body.Value, false, cancellationToken), "lore-discovery");
        }

        /// <summary><c>POST /v1/vote</c>: the player's rating (1 to 5) of a quest or other content.</summary>
        public async Task<PlaifulResult<JObject>> VoteAsync(string contentId, string contentType, int rating, string feedback = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.Vote(contentId, contentType, rating, Product, PlayerId, feedback);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/vote", body.Value, false, cancellationToken), "vote");
        }

        /// <summary>
        /// <c>POST /v1/state-report</c>: a result only the game sees, for the world state's event triggers (one shared
        /// world; on each player's own clock it's a <c>409</c>). Quests aren't reported here.
        /// </summary>
        public async Task<PlaifulResult<JObject>> ReportWorldStateAsync(JObject report, string stateId = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.StateReport(report, Product, PlayerId, stateId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await CallAsync("POST", "/v1/state-report", body.Value, false, cancellationToken), "state-report");
        }

        // ---- Plumbing ------------------------------------------------------------------------------------------

        private async Task<PlaifulResult<JToken>> CallAsync(string method, string path, JObject body, bool read, CancellationToken cancellationToken)
        {
            var sent = await CallHttpAsync(method, path, body, read, null, cancellationToken);
            return sent.Ok ? ParseJson(sent.Value, method, path) : sent.AsFailure<JToken>();
        }

        private async Task<PlaifulResult<HttpResponse>> CallHttpAsync(string method, string path, JObject body, bool read, string ifNoneMatch, CancellationToken cancellationToken)
        {
            var missing = Missing();
            if (missing != null) return PlaifulResult<HttpResponse>.Failure(missing);
            var retry = read ? _options.ReadRetry : RetryPolicy.None;
            var r = await Once(method, path, body, retry, ifNoneMatch, cancellationToken);

            // OVID's gateway answers a rejected token with a bare 403 ("Forbidden", no code). Refresh it once and retry
            // once; a 403 with a code (product_mismatch, player_mismatch, not_in_npc_scope) is the request's own fault.
            if (!r.Ok && r.Error.Code == PlaifulErrorCode.Forbidden && r.Error.ServerCode == null && _api.Tokens != null)
            {
                string fresh;
                try
                {
                    fresh = await _api.Tokens.GetTokenAsync(true);
                }
                catch (Exception)
                {
                    fresh = null;
                }

                if (!string.IsNullOrEmpty(fresh)) r = await Once(method, path, body, retry, ifNoneMatch, cancellationToken);
            }

            return r;
        }

        private Task<PlaifulResult<HttpResponse>> Once(string method, string path, JObject body, RetryPolicy retry, string ifNoneMatch, CancellationToken cancellationToken)
        {
            var request = new HttpRequest(method, BaseUrl + path) { TimeoutSeconds = _options.TimeoutSeconds };
            if (body != null) request.WithJsonBody(body.ToString(Newtonsoft.Json.Formatting.None));
            if (ifNoneMatch != null) request.Headers["If-None-Match"] = ifNoneMatch;
            return _api.SendAsync(request, AuthMode.Required, retry, cancellationToken);
        }

        private static PlaifulResult<JToken> ParseJson(HttpResponse response, string method, string path)
        {
            var text = response.Text;
            if (string.IsNullOrWhiteSpace(text)) return PlaifulResult<JToken>.Success(JValue.CreateNull(), response.Status);
            try
            {
                return PlaifulResult<JToken>.Success(JToken.Parse(text), response.Status);
            }
            catch (Newtonsoft.Json.JsonException)
            {
                var q = path.IndexOf('?');
                return PlaifulResult<JToken>.Failure(PlaifulError.InvalidResponse(response.Status, "OVID's reply to " + method + " " + (q >= 0 ? path.Substring(0, q) : path) + " isn't JSON."));
            }
        }

        private string MapKey(string locationType)
        {
            return BaseUrl + "/game/ovid/map?location_type=" + Uri.EscapeDataString(locationType ?? string.Empty) + "&product=" + Uri.EscapeDataString(Product ?? string.Empty);
        }

        private static bool HasQueryParam(string path, string name)
        {
            var q = path.IndexOf('?');
            if (q < 0) return false;
            foreach (var pair in path.Substring(q + 1).Split('&'))
            {
                var eq = pair.IndexOf('=');
                if ((eq < 0 ? pair : pair.Substring(0, eq)) == name) return true;
            }

            return false;
        }

        private static PlaifulResult<T> Read<T>(PlaifulResult<JToken> r, string what)
            where T : class
        {
            if (!r.Ok) return r.AsFailure<T>();
            if (typeof(T) == typeof(JObject))
            {
                return r.Value is JObject jo
                    ? PlaifulResult<T>.Success(jo as T, r.Status)
                    : PlaifulResult<T>.Success(new JObject() as T, r.Status);
            }

            var problems = new List<string>();
            var value = OvidJson.ToObject<T>(r.Value, problems);
            if (value == null) return PlaifulResult<T>.Failure(PlaifulError.InvalidResponse(r.Status, "OVID's reply for " + what + " isn't the expected shape" + (problems.Count > 0 ? ": " + problems[0] : ".")));
            if (problems.Count > 0) PlaifulLog.Warning("OVID's reply for " + what + " had " + problems.Count + " field(s) the SDK skipped, the first: " + problems[0]);
            return PlaifulResult<T>.Success(value, r.Status);
        }

        private PlaifulError Missing()
        {
            if (BaseUrl == null) return PlaifulError.NotConfigured("No ovidApiUrl for this environment: OVID isn't deployed there, or the config needs writing (Window > Plaiful).");
            if (Product == null) return PlaifulError.NotConfigured("No productId in the config.");
            return null;
        }

        private NarrativeValidationOptions ValidationOptions()
        {
            var v = _options.Validation;
            return new NarrativeValidationOptions
            {
                Product = Product,
                PlayableAtoms = v?.PlayableAtoms,
                RequireGraph = v?.RequireGraph ?? false,
            };
        }

        private static void LogRejected(List<RejectedQuest> rejected, string route)
        {
            if (rejected == null || rejected.Count == 0) return;
            PlaifulLog.Warning(rejected.Count + " quest(s) from " + route + " were dropped: " + string.Join("; ", rejected.ConvertAll(r => r.ToString())));
        }

        private static PlaifulError NotSignedIn()
        {
            return new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in: OVID calls are the signed-in player's.");
        }

        private void Track(string name, IDictionary<string, object> props)
        {
            var t = _options.Telemetry;
            if (t == null) return;
            try
            {
                t.Track(name, props);
            }
            catch (Exception e)
            {
                PlaifulLog.Warning("OVID telemetry failed: " + e.Message);
            }
        }

        private void TrackError(string name, PlaifulError error, Stopwatch started)
        {
            var t = _options.Telemetry;
            if (t == null) return;
            try
            {
                t.TrackError(name, error.Message, new Dictionary<string, object>
                {
                    ["status_code"] = error.Status,
                    ["error"] = error.Code,
                    ["latency_ms"] = started.ElapsedMilliseconds,
                });
            }
            catch (Exception e)
            {
                PlaifulLog.Warning("OVID telemetry failed: " + e.Message);
            }
        }

    }
}
