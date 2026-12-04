using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>The <c>request_type</c> values of <c>/v1/narrative</c>.</summary>
    public static class NarrativeRequestTypes
    {
        /// <summary>Every eligible quest.</summary>
        public const string Quest = "QUEST";

        /// <summary>A daily slot set (up to 10 picks).</summary>
        public const string Daily = "DAILY";

        /// <summary>A weekly slot set (an alias of <see cref="Daily"/>'s rules).</summary>
        public const string Weekly = "WEEKLY";

        /// <summary>A chain.</summary>
        public const string Chain = "CHAIN";

        /// <summary>Encounters.</summary>
        public const string Encounter = "ENCOUNTER";

        /// <summary>Flavor.</summary>
        public const string Flavor = "FLAVOR";

        /// <summary>Every value the server accepts.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Daily, Weekly, Quest, Chain, Encounter, Flavor };
    }

    /// <summary>The <c>result</c> of <c>/v1/quest-resolution</c>.</summary>
    public static class QuestResults
    {
        /// <summary>The quest succeeded.</summary>
        public const string Success = "success";

        /// <summary>The quest failed.</summary>
        public const string Fail = "fail";

        /// <summary>The player abandoned it.</summary>
        public const string Abandoned = "abandoned";

        /// <summary>Every value the server accepts.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Success, Fail, Abandoned };
    }

    /// <summary>The <c>context</c> of <c>/v1/lore-discovery</c>.</summary>
    public static class LoreContexts
    {
        /// <summary>A quest's lore reward.</summary>
        public const string Quest = "quest";

        /// <summary>Found in an encounter.</summary>
        public const string Encounter = "encounter";

        /// <summary>Found exploring.</summary>
        public const string Exploration = "exploration";

        /// <summary>Overheard.</summary>
        public const string Ambient = "ambient";

        /// <summary>Told or unlocked by an NPC (send <see cref="LoreDiscovery.Npc"/> too).</summary>
        public const string Npc = "npc";

        /// <summary>Every value the server accepts.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Quest, Encounter, Exploration, Ambient, Npc };
    }

    /// <summary>The player's quest log, as OVID reads it.</summary>
    public sealed class QuestLog
    {
        /// <summary>Active quest ids.</summary>
        public IList<string> Active { get; set; } = new List<string>();

        /// <summary>Completed quest ids.</summary>
        public IList<string> Completed { get; set; } = new List<string>();

        /// <summary>Failed quest ids (kept for the game's own use; OVID reads active and completed).</summary>
        public IList<string> Failed { get; set; } = new List<string>();
    }

    /// <summary>
    /// <c>player_context</c>: what OVID reads about the player (<c>quest_log</c>, <c>tags</c>, <c>level</c>, and when
    /// the game declares them, <c>factions</c> and <c>unlocked</c>). Nothing else is read.
    /// </summary>
    public sealed class PlayerContext
    {
        /// <summary>The quest log.</summary>
        public QuestLog QuestLog { get; set; } = new QuestLog();

        /// <summary>Tags such as <c>stealthy</c>.</summary>
        public IList<string> Tags { get; set; } = new List<string>();

        /// <summary>The player's level, or null.</summary>
        public int? Level { get; set; }

        /// <summary>The factions the player belongs to (only when the game declares factions), or null.</summary>
        public IList<string> Factions { get; set; }

        /// <summary>The action flags the player has unlocked (only when the game declares unlocks), or null.</summary>
        public IList<string> Unlocked { get; set; }

        /// <summary>Any other fields to send (OVID ignores what it doesn't read).</summary>
        public JObject Extra { get; set; }
    }

    /// <summary>A <c>POST /v1/narrative</c> request. The SDK adds <c>product</c> and <c>player_id</c>.</summary>
    public sealed class NarrativeRequest
    {
        /// <summary>One of <see cref="NarrativeRequestTypes"/>. Default <c>QUEST</c>.</summary>
        public string RequestType { get; set; } = NarrativeRequestTypes.Quest;

        /// <summary>The player's position in the tiers. Required.</summary>
        public TemporalContext TemporalContext { get; set; } = new TemporalContext();

        /// <summary>What OVID reads about the player.</summary>
        public PlayerContext PlayerContext { get; set; } = new PlayerContext();

        /// <summary>Narrows quests to one settlement (its name), or null.</summary>
        public string Settlement { get; set; }

        /// <summary>The client-owned cursor (<c>playerState: "client"</c> only): <c>{ v: 1, series, clock: { micro } }</c>.</summary>
        public JObject Cursor { get; set; }

        /// <summary>Bypass the server's delivery dedupe (testing).</summary>
        public bool ForceRefresh { get; set; }
    }

    /// <summary>A <c>POST /v1/npc-offers</c> request: a narrative request plus the NPC and where the player meets it.</summary>
    public sealed class NpcOffersRequest
    {
        /// <summary>The NPC's uuid. Required.</summary>
        public string Npc { get; set; }

        /// <summary>Where the player meets it (the place's <c>source_uuid</c> or <c>location_id</c>), or null.</summary>
        public string Location { get; set; }

        /// <summary>The player's position in the tiers. Required.</summary>
        public TemporalContext TemporalContext { get; set; } = new TemporalContext();

        /// <summary>What OVID reads about the player.</summary>
        public PlayerContext PlayerContext { get; set; } = new PlayerContext();

        /// <summary>The client-owned cursor, or null.</summary>
        public JObject Cursor { get; set; }
    }

    /// <summary>A <c>POST /v1/quest-stage</c> report.</summary>
    public sealed class StageReport
    {
        /// <summary>Creates a report.</summary>
        public StageReport(string questId, string stageType, int stageIndex = 0, bool objectiveSatisfied = false)
        {
            QuestId = questId;
            StageType = stageType;
            StageIndex = stageIndex;
            ObjectiveSatisfied = objectiveSatisfied;
        }

        /// <summary>The quest's id.</summary>
        public string QuestId { get; set; }

        /// <summary>One of <see cref="QuestStages"/> (use the stage words even when playing the graph).</summary>
        public string StageType { get; set; }

        /// <summary>The stage's position.</summary>
        public int StageIndex { get; set; }

        /// <summary>True when the stage's objective was met (interstitials' return phase reads it).</summary>
        public bool ObjectiveSatisfied { get; set; }
    }

    /// <summary>A <c>POST /v1/lore-discovery</c> report. Use the catalog ids: anything else isn't added to the codex.</summary>
    public sealed class LoreDiscovery
    {
        /// <summary>The snippet's catalog id (<c>snippetId</c>). Required.</summary>
        public string LoreId { get; set; }

        /// <summary>One of <see cref="LoreContexts"/>.</summary>
        public string Context { get; set; }

        /// <summary>The lore set (with <see cref="SnippetIndex"/>; together they win over <see cref="LoreId"/>), or null.</summary>
        public string LoreSetId { get; set; }

        /// <summary>The snippet's index in <see cref="LoreSetId"/>, or null.</summary>
        public int? SnippetIndex { get; set; }

        /// <summary>With <c>context: npc</c>: the NPC's uuid. Required then.</summary>
        public string Npc { get; set; }
    }

    /// <summary>
    /// Builds OVID's request bodies and checks them before anything is sent. Every body names the configured
    /// <c>product</c> and the signed-in player's Firebase uid as <c>player_id</c> (never an email): the gateway
    /// refuses a body that names another (<c>403 product_mismatch</c> / <c>player_mismatch</c>).
    /// </summary>
    public static class OvidRequests
    {
        /// <summary>The server error code the SDK puts on a request it refused to send.</summary>
        public const string InvalidRequestCode = "invalid_request";

        /// <summary>A refused request: <see cref="PlaifulErrorCode.BadRequest"/>, status 0, nothing sent.</summary>
        public static PlaifulError Invalid(string message)
        {
            return new PlaifulError(PlaifulErrorCode.BadRequest, 0, InvalidRequestCode, message);
        }

        /// <summary>The <c>/v1/narrative</c> body, or the reason it can't be sent.</summary>
        public static PlaifulResult<JObject> Narrative(NarrativeRequest request, string product, string playerId)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            var type = request.RequestType ?? string.Empty;
            if (!Contains(NarrativeRequestTypes.All, type)) return Fail<JObject>("request_type must be one of " + string.Join(", ", NarrativeRequestTypes.All) + " (was \"" + type + "\").");
            var tc = Temporal(request.TemporalContext);
            if (tc == null) return Fail<JObject>("temporal_context is required: whole numbers, 0 or more.");
            var body = Base(product, playerId);
            body["request_type"] = type;
            body["temporal_context"] = tc;
            body["player_context"] = Player(request.PlayerContext);
            if (!string.IsNullOrEmpty(request.Settlement)) body["settlement"] = request.Settlement;
            if (request.Cursor != null) body["cursor"] = request.Cursor.DeepClone();
            if (request.ForceRefresh) body["force_refresh"] = true;
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/npc-offers</c> body.</summary>
        public static PlaifulResult<JObject> NpcOffers(NpcOffersRequest request, string product, string playerId)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (string.IsNullOrEmpty(request.Npc)) return Fail<JObject>("npc (the NPC's uuid) is required.");
            var tc = Temporal(request.TemporalContext);
            if (tc == null) return Fail<JObject>("temporal_context is required: whole numbers, 0 or more.");
            var body = Base(product, playerId);
            body["npc"] = request.Npc;
            if (!string.IsNullOrEmpty(request.Location)) body["location"] = request.Location;
            body["temporal_context"] = tc;
            body["player_context"] = Player(request.PlayerContext);
            if (request.Cursor != null) body["cursor"] = request.Cursor.DeepClone();
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/quest-start</c> body. <paramref name="details"/> may add <c>title</c>, <c>quest_type</c>, <c>location</c>, <c>difficulty</c>, <c>metadata</c>.</summary>
        public static PlaifulResult<JObject> QuestStart(string questId, string product, string playerId, JObject details = null)
        {
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (string.IsNullOrEmpty(questId)) return Fail<JObject>("quest_id is required.");
            var body = Base(product, playerId);
            if (details != null)
            {
                foreach (var p in details.Properties())
                {
                    if (p.Name != "product" && p.Name != "player_id" && p.Name != "quest_id") body[p.Name] = p.Value.DeepClone();
                }
            }

            body["quest_id"] = questId;
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/quest-stage</c> body.</summary>
        public static PlaifulResult<JObject> QuestStage(StageReport report, string product, string playerId)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (string.IsNullOrEmpty(report.QuestId)) return Fail<JObject>("quest_id is required.");
            if (!QuestStages.IsStage(report.StageType)) return Fail<JObject>("stage_type must be one of " + string.Join(", ", QuestStages.All) + " (was \"" + report.StageType + "\"): use the stage words even when playing the graph.");
            if (report.StageIndex < 0) return Fail<JObject>("stage_index must be 0 or more.");
            var body = Base(product, playerId);
            body["quest_id"] = report.QuestId;
            body["stage_type"] = report.StageType;
            body["stage_index"] = report.StageIndex;
            body["objective_satisfied"] = report.ObjectiveSatisfied;
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/quest-resolution</c> body (for every quest that ends, including failures and abandons).</summary>
        public static PlaifulResult<JObject> QuestResolution(string questId, string result, string product, string playerId, IEnumerable<string> keyChoices = null, long? completionTimeMs = null)
        {
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (string.IsNullOrEmpty(questId)) return Fail<JObject>("quest_id is required.");
            if (!Contains(QuestResults.All, result)) return Fail<JObject>("result must be success, fail or abandoned (was \"" + result + "\").");
            var body = Base(product, playerId);
            body["quest_id"] = questId;
            body["result"] = result;
            if (keyChoices != null) body["key_choices"] = new JArray(Clean(keyChoices));
            if (completionTimeMs.HasValue && completionTimeMs.Value >= 0) body["completion_time_ms"] = completionTimeMs.Value;
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/encounter-resolution</c> body.</summary>
        public static PlaifulResult<JObject> EncounterResolution(string encounterId, string choice, string product, string playerId, IEnumerable<string> flagsApplied = null)
        {
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (string.IsNullOrEmpty(encounterId)) return Fail<JObject>("encounter_id is required.");
            if (string.IsNullOrEmpty(choice)) return Fail<JObject>("choice is required.");
            var body = Base(product, playerId);
            body["encounter_id"] = encounterId;
            body["choice"] = choice;
            if (flagsApplied != null) body["flags_applied"] = new JArray(Clean(flagsApplied));
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/lore-discovery</c> body.</summary>
        public static PlaifulResult<JObject> LoreDiscovery(LoreDiscovery discovery, string product, string playerId)
        {
            if (discovery == null) throw new ArgumentNullException(nameof(discovery));
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            var bySet = !string.IsNullOrEmpty(discovery.LoreSetId) && discovery.SnippetIndex.HasValue;
            if (string.IsNullOrEmpty(discovery.LoreId)) return Fail<JObject>("lore_id (the snippet's catalog id, its snippetId) is required.");
            if (!Contains(LoreContexts.All, discovery.Context)) return Fail<JObject>("context must be one of " + string.Join(", ", LoreContexts.All) + " (was \"" + discovery.Context + "\").");
            if (discovery.Context == LoreContexts.Npc && string.IsNullOrEmpty(discovery.Npc)) return Fail<JObject>("context npc needs npc (the NPC's uuid).");
            var body = Base(product, playerId);
            body["lore_id"] = discovery.LoreId;
            body["context"] = discovery.Context;
            if (bySet)
            {
                body["loreSetId"] = discovery.LoreSetId;
                body["snippetIndex"] = discovery.SnippetIndex.Value;
            }

            if (!string.IsNullOrEmpty(discovery.Npc)) body["npc"] = discovery.Npc;
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/lore/eligible</c> body.</summary>
        public static PlaifulResult<JObject> LoreEligible(string product, string playerId, string region = null, int? limit = null, string npc = null, TemporalContext temporalContext = null)
        {
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (limit.HasValue && limit.Value <= 0) return Fail<JObject>("limit must be 1 or more.");
            var body = Base(product, playerId);
            if (!string.IsNullOrEmpty(region)) body["region"] = region;
            if (limit.HasValue) body["limit"] = limit.Value;
            if (!string.IsNullOrEmpty(npc)) body["npc"] = npc;
            if (temporalContext != null)
            {
                var tc = Temporal(temporalContext);
                if (tc == null) return Fail<JObject>("temporal_context must be whole numbers, 0 or more.");
                body["temporal_context"] = tc;
            }

            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/codex</c> body.</summary>
        public static PlaifulResult<JObject> Codex(string product, string playerId)
        {
            var who = Identity(product, playerId);
            return who != null ? PlaifulResult<JObject>.Failure(who) : PlaifulResult<JObject>.Success(Base(product, playerId), 0);
        }

        /// <summary>The <c>/v1/codex/world</c> body (no player: the whole world's lore).</summary>
        public static PlaifulResult<JObject> WorldCodex(string product)
        {
            if (ConfigValues.Clean(product) == null) return PlaifulResult<JObject>.Failure(PlaifulError.NotConfigured("No productId in the config."));
            return PlaifulResult<JObject>.Success(new JObject { ["product"] = product }, 0);
        }

        /// <summary>The <c>/v1/vote</c> body (rating 1 to 5).</summary>
        public static PlaifulResult<JObject> Vote(string contentId, string contentType, int rating, string product, string playerId, string feedback = null)
        {
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (string.IsNullOrEmpty(contentId)) return Fail<JObject>("content_id is required.");
            if (string.IsNullOrEmpty(contentType)) return Fail<JObject>("content_type is required.");
            if (rating < 1 || rating > 5) return Fail<JObject>("rating must be a whole number from 1 to 5 (was " + rating + ").");
            var body = Base(product, playerId);
            body["content_id"] = contentId;
            body["content_type"] = contentType;
            body["rating"] = rating;
            if (!string.IsNullOrEmpty(feedback)) body["feedback"] = feedback;
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>
        /// The <c>/v1/state-report</c> body: a result only the game sees, for the world state's event triggers
        /// (<c>ground</c>, <c>site</c>, <c>built</c>, <c>resource</c>, <c>choice</c>, …). One shared world only.
        /// </summary>
        public static PlaifulResult<JObject> StateReport(JObject report, string product, string playerId, string stateId = null)
        {
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (report == null || !report.HasValues) return Fail<JObject>("report is required: an object such as { \"ground\": { \"of\": \"…\", \"count\": 1 } }.");
            var body = Base(product, playerId);
            if (!string.IsNullOrEmpty(stateId)) body["state_id"] = stateId;
            body["report"] = report.DeepClone();
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The <c>/v1/reset-series</c> body: <c>{ product, player_id, series_id }</c>.</summary>
        public static PlaifulResult<JObject> ResetSeries(string seriesId, string product, string playerId)
        {
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            if (string.IsNullOrEmpty(seriesId)) return Fail<JObject>("series_id is required.");
            var body = Base(product, playerId);
            body["series_id"] = seriesId;
            return PlaifulResult<JObject>.Success(body, 0);
        }

        /// <summary>The body of <c>/v1/reset-progress</c> and <c>/v1/reset-delivery</c>: <c>{ product, player_id }</c>.</summary>
        public static PlaifulResult<JObject> PlayerOnly(string product, string playerId)
        {
            var who = Identity(product, playerId);
            return who != null ? PlaifulResult<JObject>.Failure(who) : PlaifulResult<JObject>.Success(Base(product, playerId), 0);
        }

        /// <summary>
        /// A body for a route the SDK has no call for: <paramref name="body"/> (copied) with <c>product</c> and
        /// <c>player_id</c> set to the configured product and the signed-in uid (whatever the game put there).
        /// </summary>
        public static PlaifulResult<JObject> WithIdentity(JObject body, string product, string playerId)
        {
            var who = Identity(product, playerId);
            if (who != null) return PlaifulResult<JObject>.Failure(who);
            var o = body != null ? (JObject)body.DeepClone() : new JObject();
            o["product"] = product;
            o["player_id"] = playerId;
            return PlaifulResult<JObject>.Success(o, 0);
        }

        /// <summary>
        /// Checks a path for a route the SDK has no call for, and returns it with a leading <c>/</c>: relative to the
        /// service (no scheme, host or <c>//</c>), no <c>..</c> or <c>.</c> segment (encoded or not), no backslash,
        /// fragment, space or control character; path characters are letters, digits and <c>-._~%@+,=</c>, and an
        /// optional query uses those and <c>&amp;:</c>.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
        /// <exception cref="ArgumentException">The path isn't one the SDK will send.</exception>
        public static string CheckPath(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            var p = path.Trim();
            if (p.Length == 0 || p.Length > 2048) throw new ArgumentException("The path is empty or too long.", nameof(path));
            if (p.StartsWith("//", StringComparison.Ordinal) || p.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                throw new ArgumentException("'" + path + "' isn't a relative path: give the route only (such as /v1/my-route), never a scheme or host.", nameof(path));
            }

            if (p[0] != '/') p = "/" + p;
            var q = p.IndexOf('?');
            var route = q >= 0 ? p.Substring(0, q) : p;
            var query = q >= 0 ? p.Substring(q + 1) : string.Empty;
            if (!SafePath.IsMatch(route)) throw new ArgumentException("'" + path + "' has characters a route can't have.", nameof(path));
            if (query.Length > 0 && !SafeQuery.IsMatch(query)) throw new ArgumentException("The query of '" + path + "' has characters the SDK won't send.", nameof(path));
            foreach (var segment in route.Split('/'))
            {
                string decoded;
                try
                {
                    decoded = Uri.UnescapeDataString(segment);
                }
                catch (UriFormatException)
                {
                    throw new ArgumentException("'" + path + "' has a bad %-escape.", nameof(path));
                }

                if (decoded == "." || decoded == ".." || decoded.IndexOf('/') >= 0 || decoded.IndexOf('\\') >= 0)
                {
                    throw new ArgumentException("'" + path + "' leaves its route (a '.' or '..' segment, or an encoded slash).", nameof(path));
                }
            }

            return p;
        }

        private static readonly System.Text.RegularExpressions.Regex SafePath =
            new System.Text.RegularExpressions.Regex("^(/[A-Za-z0-9._~%@+,=-]+)+/?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly System.Text.RegularExpressions.Regex SafeQuery =
            new System.Text.RegularExpressions.Regex("^[A-Za-z0-9._~%@+,=&:-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>The query of <c>GET /game/ovid/map</c>: <c>?location_type=…&amp;limit=…</c> (limit counts every row before the filter).</summary>
        public static string MapQuery(string locationType, int limit)
        {
            var q = "?limit=" + Math.Max(1, limit);
            if (!string.IsNullOrEmpty(locationType)) q += "&location_type=" + Uri.EscapeDataString(locationType);
            return q;
        }

        /// <summary>The public categories of <c>GET /ovid/public/{category}</c>.</summary>
        public static readonly IReadOnlyList<string> PublicCategories = new[] { "missions", "mission-briefing", "lore-fragment", "faction-flavor" };

        private static PlaifulError Identity(string product, string playerId)
        {
            if (ConfigValues.Clean(product) == null) return PlaifulError.NotConfigured("No productId in the config: OVID calls name the product.");
            if (string.IsNullOrEmpty(playerId)) return new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in: OVID calls are the signed-in player's.");
            return null;
        }

        private static JObject Base(string product, string playerId)
        {
            return new JObject { ["product"] = product, ["player_id"] = playerId };
        }

        private static JObject Temporal(TemporalContext tc)
        {
            if (tc == null || tc.Macro < 0 || tc.Meso < 0 || tc.Week < 0) return null;
            return new JObject { ["macro"] = tc.Macro, ["meso"] = tc.Meso, ["week"] = tc.Week };
        }

        private static JObject Player(PlayerContext pc)
        {
            pc = pc ?? new PlayerContext();
            var o = pc.Extra != null ? (JObject)pc.Extra.DeepClone() : new JObject();
            var log = pc.QuestLog ?? new QuestLog();
            o["quest_log"] = new JObject
            {
                ["active"] = new JArray(Clean(log.Active)),
                ["completed"] = new JArray(Clean(log.Completed)),
                ["failed"] = new JArray(Clean(log.Failed)),
            };
            o["tags"] = new JArray(Clean(pc.Tags));
            if (pc.Level.HasValue) o["level"] = pc.Level.Value;
            if (pc.Factions != null) o["factions"] = new JArray(Clean(pc.Factions));
            if (pc.Unlocked != null) o["unlocked"] = new JArray(Clean(pc.Unlocked));
            return o;
        }

        private static object[] Clean(IEnumerable<string> values)
        {
            var list = new List<object>();
            if (values == null) return list.ToArray();
            foreach (var v in values)
            {
                if (!string.IsNullOrEmpty(v)) list.Add(v);
            }

            return list.ToArray();
        }

        private static bool Contains(IReadOnlyList<string> set, string value)
        {
            foreach (var s in set)
            {
                if (s == value) return true;
            }

            return false;
        }

        private static PlaifulResult<T> Fail<T>(string message)
        {
            return PlaifulResult<T>.Failure(Invalid(message));
        }
    }
}
