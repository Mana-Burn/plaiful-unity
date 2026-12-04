using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// <c>Plaiful.Ovid</c>: OVID's quests, encounters and lore for the signed-in player, over OVID's REST API
    /// (<c>ovidApiUrl</c>), with pushed interstitials from <c>Plaiful.Live</c>. Every call completes on the main
    /// thread and reports failures in its result. The product is the config's and the player is the Firebase uid.
    /// </summary>
    /// <example>
    /// <code>
    /// var offer = await Plaiful.Ovid.GetNarrativeAsync(new NarrativeRequest { TemporalContext = new TemporalContext(1, 1, 1) });
    /// var quest = offer.Value.Quests[0];
    /// await Plaiful.Ovid.StartQuestAsync(quest.QuestId);
    /// await Plaiful.Ovid.ReportStageAsync(new StageReport(quest.QuestId, QuestStages.Arrival));
    /// await Plaiful.Ovid.ResolveQuestAsync(quest.QuestId, QuestResults.Success);
    /// </code>
    /// </example>
    public sealed class OvidClient
    {
        private readonly LiveClient _live;

        /// <summary>Creates the client.</summary>
        /// <param name="rest">The REST client underneath.</param>
        /// <param name="live">The live socket (for interstitials), or null.</param>
        public OvidClient(OvidRestClient rest, LiveClient live = null)
        {
            Rest = rest ?? throw new ArgumentNullException(nameof(rest));
            _live = live;
        }

        /// <summary>The REST client underneath (its calls complete on whatever thread the network did).</summary>
        public OvidRestClient Rest { get; }

        /// <summary>The OVID address in use, or null when this environment has none.</summary>
        public string BaseUrl => Rest.BaseUrl;

        /// <summary><c>GET /ovid/player/{uid}</c>: the player's OVID profile (session start).</summary>
        public Task<PlaifulResult<OvidPlayer>> GetPlayerAsync(CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetPlayerAsync(cancellationToken));
        }

        /// <summary>
        /// <c>GET /game/ovid/map</c>: the game's places (session start). Set <paramref name="limit"/> above the number of
        /// places. Kept on disk per location type, revalidated with its <c>ETag</c>, and served offline or when the
        /// server refuses (see <see cref="PlaifulResult{T}.Cache"/>).
        /// </summary>
        public Task<PlaifulResult<OvidMap>> GetMapAsync(string locationType = null, int limit = 500, CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetMapAsync(locationType, limit, cancellationToken));
        }

        /// <summary><c>GET /game/ovid/map</c>, reading the kept copy as <paramref name="mode"/> says (only it, or a fresh download).</summary>
        public Task<PlaifulResult<OvidMap>> GetMapAsync(string locationType, int limit, CacheReadMode mode, CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetMapAsync(locationType, limit, mode, cancellationToken));
        }

        /// <summary>The kept copy of the map for <paramref name="locationType"/>, read from disk now with no network. False when there's none.</summary>
        public bool TryGetCachedMap(string locationType, out OvidMap map)
        {
            return Rest.TryGetCachedMap(locationType, out map);
        }

        /// <summary>
        /// The quests this player can take now, to preview (<c>POST /v1/narrative</c>, <c>request_type: "QUEST"</c>),
        /// after the SDK's checks. Nothing is accepted until <see cref="StartQuestAsync"/>.
        /// </summary>
        public Task<PlaifulResult<IReadOnlyList<OvidQuest>>> GetQuestPoolAsync(NarrativeRequest request, CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetQuestPoolAsync(request, cancellationToken));
        }

        /// <summary><c>POST /v1/reset-series</c>: the player's progress through one series starts over (then <see cref="ResetDeliveryAsync"/>).</summary>
        public Task<PlaifulResult<JObject>> ResetSeriesAsync(string seriesId, CancellationToken cancellationToken = default)
        {
            return Main(Rest.ResetSeriesAsync(seriesId, cancellationToken));
        }

        /// <summary><c>POST /v1/reset-progress</c>: every quest's progress for the player is wiped (clear your quest log too; then <see cref="ResetDeliveryAsync"/>).</summary>
        public Task<PlaifulResult<JObject>> ResetProgressAsync(CancellationToken cancellationToken = default)
        {
            return Main(Rest.ResetProgressAsync(cancellationToken));
        }

        /// <summary><c>POST /v1/reset-delivery</c>: the server forgets what it delivered this window.</summary>
        public Task<PlaifulResult<JObject>> ResetDeliveryAsync(CancellationToken cancellationToken = default)
        {
            return Main(Rest.ResetDeliveryAsync(cancellationToken));
        }

        /// <summary>
        /// Calls an OVID route the SDK has no method for: the player's token, <c>product</c> (and <c>player_id</c> in a
        /// body), retries for a GET, the result on the main thread. The path is relative (<c>/v1/my-route</c>).
        /// </summary>
        /// <exception cref="ArgumentException">The method or path isn't one the SDK will send.</exception>
        public Task<PlaifulResult<JToken>> SendAsync(string method, string path, JObject body = null, CancellationToken cancellationToken = default)
        {
            return Main(Rest.SendAsync(method, path, body, cancellationToken));
        }

        /// <summary><c>GET /ovid/public/{category}</c>: reviewed flavor content, no sign-in needed.</summary>
        public Task<PlaifulResult<JToken>> GetPublicAsync(string category, CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetPublicAsync(category, cancellationToken));
        }

        /// <summary><c>POST /v1/narrative</c>: what the player can take now (entering a settlement, after each resolution).</summary>
        public Task<PlaifulResult<NarrativeResponse>> GetNarrativeAsync(NarrativeRequest request, CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetNarrativeAsync(request, cancellationToken));
        }

        /// <summary><c>POST /v1/npc-offers</c>: what one NPC offers the player.</summary>
        public Task<PlaifulResult<NpcOffers>> GetNpcOffersAsync(NpcOffersRequest request, CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetNpcOffersAsync(request, cancellationToken));
        }

        /// <summary><c>POST /v1/quest-start</c>: the player accepted.</summary>
        public Task<PlaifulResult<QuestStarted>> StartQuestAsync(string questId, JObject details = null, CancellationToken cancellationToken = default)
        {
            return Main(Rest.StartQuestAsync(questId, details, cancellationToken));
        }

        /// <summary><c>POST /v1/quest-stage</c>: a stage completed.</summary>
        public Task<PlaifulResult<JObject>> ReportStageAsync(StageReport report, CancellationToken cancellationToken = default)
        {
            return Main(Rest.ReportStageAsync(report, cancellationToken));
        }

        /// <summary><c>POST /v1/quest-resolution</c>: the quest ended (always: success, fail or abandoned).</summary>
        public async Task<PlaifulResult<JObject>> ResolveQuestAsync(string questId, string result, IEnumerable<string> keyChoices = null, long? completionTimeMs = null, CancellationToken cancellationToken = default)
        {
            var r = await Main(Rest.ResolveQuestAsync(questId, result, keyChoices, completionTimeMs, cancellationToken));
            if (r.Ok) _live?.ForgetPush(questId);
            return r;
        }

        /// <summary>
        /// Closes a pushed interstitial: <c>/v1/quest-resolution</c> on its <c>questId</c>. That's what marks it done;
        /// until then it's sent again on the next connection.
        /// </summary>
        public Task<PlaifulResult<JObject>> ResolveInterstitialAsync(EncounterPush push, string result, IEnumerable<string> keyChoices = null, CancellationToken cancellationToken = default)
        {
            if (push == null) throw new ArgumentNullException(nameof(push));
            return ResolveQuestAsync(push.QuestId, result, keyChoices, null, cancellationToken);
        }

        /// <summary><c>POST /v1/encounter-resolution</c>: the player's choice in a choice encounter.</summary>
        public Task<PlaifulResult<JObject>> ResolveEncounterAsync(string encounterId, string choice, IEnumerable<string> flagsApplied = null, CancellationToken cancellationToken = default)
        {
            return Main(Rest.ResolveEncounterAsync(encounterId, choice, flagsApplied, cancellationToken));
        }

        /// <summary><c>POST /v1/lore-discovery</c>: lore found.</summary>
        public Task<PlaifulResult<JObject>> DiscoverLoreAsync(LoreDiscovery discovery, CancellationToken cancellationToken = default)
        {
            return Main(Rest.DiscoverLoreAsync(discovery, cancellationToken));
        }

        /// <summary><c>POST /v1/lore/eligible</c>: snippets the player could find now.</summary>
        public Task<PlaifulResult<EligibleLore>> GetEligibleLoreAsync(string region = null, int? limit = null, string npc = null, TemporalContext temporalContext = null, CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetEligibleLoreAsync(region, limit, npc, temporalContext, cancellationToken));
        }

        /// <summary><c>POST /v1/codex</c>: what the player has found.</summary>
        public Task<PlaifulResult<Codex>> GetCodexAsync(CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetCodexAsync(cancellationToken));
        }

        /// <summary><c>POST /v1/codex/world</c>: what the whole world knows.</summary>
        public Task<PlaifulResult<WorldCodex>> GetWorldCodexAsync(CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetWorldCodexAsync(cancellationToken));
        }

        /// <summary><c>POST /v1/vote</c>: the player's rating (1 to 5).</summary>
        public Task<PlaifulResult<JObject>> VoteAsync(string contentId, string contentType, int rating, string feedback = null, CancellationToken cancellationToken = default)
        {
            return Main(Rest.VoteAsync(contentId, contentType, rating, feedback, cancellationToken));
        }

        /// <summary><c>POST /v1/state-report</c>: a result only the game sees, for the world state's event triggers.</summary>
        public Task<PlaifulResult<JObject>> ReportWorldStateAsync(JObject report, string stateId = null, CancellationToken cancellationToken = default)
        {
            return Main(Rest.ReportWorldStateAsync(report, stateId, cancellationToken));
        }

        private static async Task<T> Main<T>(Task<T> task)
        {
            var r = await task;
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }
    }
}
