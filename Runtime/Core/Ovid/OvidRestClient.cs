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
        public OvidRestClient(ApiClient api, string ovidApiUrl, string product, Func<string> uid, OvidClientOptions options = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            BaseUrl = ConfigValues.CleanUrl(ovidApiUrl);
            Product = ConfigValues.Clean(product);
            _uid = uid ?? (() => null);
            _options = options ?? new OvidClientOptions();
        }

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
            var r = await SendAsync("GET", "/ovid/player/" + Uri.EscapeDataString(uid), null, true, cancellationToken);
            return Read<OvidPlayer>(r, "the player's OVID profile");
        }

        /// <summary>
        /// <c>GET /game/ovid/map?location_type=…&amp;limit=…</c>: the game's places. <paramref name="limit"/> counts
        /// every row of the map before the type filter, so set it above the total number of places.
        /// </summary>
        public async Task<PlaifulResult<OvidMap>> GetMapAsync(string locationType = null, int limit = 500, CancellationToken cancellationToken = default)
        {
            var r = await SendAsync("GET", "/game/ovid/map" + OvidRequests.MapQuery(locationType, limit), null, true, cancellationToken);
            return Read<OvidMap>(r, "the map");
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
            var r = await SendAsync("POST", "/v1/narrative", body.Value, true, cancellationToken);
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
            var r = Read<NpcOffers>(await SendAsync("POST", "/v1/npc-offers", body.Value, true, cancellationToken), "the NPC's offers");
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
            return Read<EligibleLore>(await SendAsync("POST", "/v1/lore/eligible", body.Value, true, cancellationToken), "the eligible lore");
        }

        /// <summary><c>POST /v1/codex</c>: what this player has found.</summary>
        public async Task<PlaifulResult<Codex>> GetCodexAsync(CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.Codex(Product, PlayerId);
            if (!body.Ok) return body.AsFailure<Codex>();
            return Read<Codex>(await SendAsync("POST", "/v1/codex", body.Value, true, cancellationToken), "the codex");
        }

        /// <summary><c>POST /v1/codex/world</c>: what the whole world knows (world-known snippets and community-revealed sets).</summary>
        public async Task<PlaifulResult<WorldCodex>> GetWorldCodexAsync(CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.WorldCodex(Product);
            if (!body.Ok) return body.AsFailure<WorldCodex>();
            return Read<WorldCodex>(await SendAsync("POST", "/v1/codex/world", body.Value, true, cancellationToken), "the world codex");
        }

        // ---- Writes (never retried by themselves) --------------------------------------------------------------

        /// <summary><c>POST /v1/quest-start</c>: the player accepted the quest. Each call records a new start.</summary>
        public async Task<PlaifulResult<QuestStarted>> StartQuestAsync(string questId, JObject details = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.QuestStart(questId, Product, PlayerId, details);
            if (!body.Ok) return body.AsFailure<QuestStarted>();
            return Read<QuestStarted>(await SendAsync("POST", "/v1/quest-start", body.Value, false, cancellationToken), "quest-start");
        }

        /// <summary><c>POST /v1/quest-stage</c>: a stage completed (use the stage words; interstitials are timed from these).</summary>
        public async Task<PlaifulResult<JObject>> ReportStageAsync(StageReport report, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.QuestStage(report, Product, PlayerId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await SendAsync("POST", "/v1/quest-stage", body.Value, false, cancellationToken), "quest-stage");
        }

        /// <summary>
        /// <c>POST /v1/quest-resolution</c>: the quest ended (<see cref="QuestResults"/>). Send it for every quest that
        /// ends, failures and abandons included, and to close a pushed interstitial (its <c>questId</c>).
        /// </summary>
        public async Task<PlaifulResult<JObject>> ResolveQuestAsync(string questId, string result, IEnumerable<string> keyChoices = null, long? completionTimeMs = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.QuestResolution(questId, result, Product, PlayerId, keyChoices, completionTimeMs);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await SendAsync("POST", "/v1/quest-resolution", body.Value, false, cancellationToken), "quest-resolution");
        }

        /// <summary><c>POST /v1/encounter-resolution</c>: the player's choice in a choice encounter.</summary>
        public async Task<PlaifulResult<JObject>> ResolveEncounterAsync(string encounterId, string choice, IEnumerable<string> flagsApplied = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.EncounterResolution(encounterId, choice, Product, PlayerId, flagsApplied);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await SendAsync("POST", "/v1/encounter-resolution", body.Value, false, cancellationToken), "encounter-resolution");
        }

        /// <summary><c>POST /v1/lore-discovery</c>: lore found (with the catalog ids; a repeat is a no-op).</summary>
        public async Task<PlaifulResult<JObject>> DiscoverLoreAsync(LoreDiscovery discovery, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.LoreDiscovery(discovery, Product, PlayerId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await SendAsync("POST", "/v1/lore-discovery", body.Value, false, cancellationToken), "lore-discovery");
        }

        /// <summary><c>POST /v1/vote</c>: the player's rating (1 to 5) of a quest or other content.</summary>
        public async Task<PlaifulResult<JObject>> VoteAsync(string contentId, string contentType, int rating, string feedback = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.Vote(contentId, contentType, rating, Product, PlayerId, feedback);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await SendAsync("POST", "/v1/vote", body.Value, false, cancellationToken), "vote");
        }

        /// <summary>
        /// <c>POST /v1/state-report</c>: a result only the game sees, for the world state's event triggers (one shared
        /// world; on each player's own clock it's a <c>409</c>). Quests aren't reported here.
        /// </summary>
        public async Task<PlaifulResult<JObject>> ReportWorldStateAsync(JObject report, string stateId = null, CancellationToken cancellationToken = default)
        {
            var body = OvidRequests.StateReport(report, Product, PlayerId, stateId);
            if (!body.Ok) return body.AsFailure<JObject>();
            return Read<JObject>(await SendAsync("POST", "/v1/state-report", body.Value, false, cancellationToken), "state-report");
        }

        // ---- Plumbing ------------------------------------------------------------------------------------------

        private async Task<PlaifulResult<JToken>> SendAsync(string method, string path, JObject body, bool read, CancellationToken cancellationToken)
        {
            var missing = Missing();
            if (missing != null) return PlaifulResult<JToken>.Failure(missing);
            var retry = read ? _options.ReadRetry : RetryPolicy.None;
            var r = await Once(method, path, body, retry, cancellationToken);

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

                if (!string.IsNullOrEmpty(fresh)) r = await Once(method, path, body, retry, cancellationToken);
            }

            return r;
        }

        private Task<PlaifulResult<JToken>> Once(string method, string path, JObject body, RetryPolicy retry, CancellationToken cancellationToken)
        {
            var request = new HttpRequest(method, BaseUrl + path) { TimeoutSeconds = _options.TimeoutSeconds };
            return SendJson(request, body, retry, cancellationToken);
        }

        private async Task<PlaifulResult<JToken>> SendJson(HttpRequest request, JObject body, RetryPolicy retry, CancellationToken cancellationToken)
        {
            if (body != null) request.WithJsonBody(body.ToString(Newtonsoft.Json.Formatting.None));
            var sent = await _api.SendAsync(request, AuthMode.Required, retry, cancellationToken);
            if (!sent.Ok) return sent.AsFailure<JToken>();
            var text = sent.Value.Text;
            if (string.IsNullOrWhiteSpace(text)) return PlaifulResult<JToken>.Success(JValue.CreateNull(), sent.Status);
            try
            {
                return PlaifulResult<JToken>.Success(JToken.Parse(text), sent.Status);
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return PlaifulResult<JToken>.Failure(PlaifulError.InvalidResponse(sent.Status, "OVID's reply to " + request.Method + " " + PathOf(request.Url) + " isn't JSON."));
            }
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

        private static string PathOf(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;
        }
    }
}
