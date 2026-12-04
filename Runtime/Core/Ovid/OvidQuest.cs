using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// A quest (or a pushed interstitial encounter) as OVID delivers it: a small graph of atoms (<see cref="Entry"/>
    /// and <see cref="Nodes"/>), or the older linear <see cref="Stages"/> list. The typed fields are the contract's
    /// (<c>ovid-client.md</c> §3.4); everything else the server sends is kept in <see cref="Extra"/>, and the quest
    /// exactly as it arrived is <see cref="Raw"/> (for a game that keeps its own parse).
    /// </summary>
    /// <remarks>
    /// Read with the server's known shapes tolerated (<see cref="OvidQuestConverter"/>): a member of an unexpected
    /// shape is skipped, not the quest; an archetype reference sent as a bare uuid string is <c>{ archetype_uuid }</c>;
    /// the id falls back from <c>questId</c> to <c>quest_id</c>, <c>PK</c> and <c>SK</c>; a legacy
    /// <c>quest_context</c> is <c>standard</c> (<see cref="QuestContexts.Normalize"/>).
    /// </remarks>
    [Preserve]
    [JsonConverter(typeof(OvidQuestConverter))]
    public sealed class OvidQuest
    {
        /// <summary>The quest's id: send it as <c>quest_id</c> with every report.</summary>
        [JsonProperty("questId")] public string QuestId { get; set; }

        /// <summary>A per-serve id some pushes carry (distinct from <see cref="QuestId"/>), or null.</summary>
        [JsonProperty("serve_instance_id")] public string ServeInstanceId { get; set; }

        /// <summary>The quest record's schema version, or null.</summary>
        [JsonProperty("schema_version")] public string SchemaVersion { get; set; }

        /// <summary>The title.</summary>
        [JsonProperty("title")] public string Title { get; set; }

        /// <summary>A short description, or null.</summary>
        [JsonProperty("description")] public string Description { get; set; }

        /// <summary>The quest's narrative text, or null.</summary>
        [JsonProperty("narrative_desc")] public string NarrativeDesc { get; set; }

        /// <summary>The quest type (for pricing rewards in the game), or null.</summary>
        [JsonProperty("questType")] public string QuestType { get; set; }

        /// <summary>
        /// <c>standard</c> (pulled), <c>interstitial</c> (pushed) or <c>recovery</c>. A legacy value (<c>main_quest</c>,
        /// <c>side_quest</c>, <c>bounty</c>, <c>exploration</c>, <c>daily_quest</c>) reads as <c>standard</c>; the
        /// original is in <see cref="Raw"/>.
        /// </summary>
        [JsonProperty("quest_context")] public string QuestContext { get; set; }

        /// <summary>The track the quest belongs to (group the journal by it), or null.</summary>
        [JsonProperty("quest_track")] public string QuestTrack { get; set; }

        /// <summary>The track's metadata (its shape depends on the track), or null.</summary>
        [JsonProperty("track_metadata")] public JObject TrackMetadata { get; set; }

        /// <summary><c>easy</c>, <c>medium</c> or <c>hard</c>, or null.</summary>
        [JsonProperty("difficulty")] public string Difficulty { get; set; }

        /// <summary>The record's status on the server, or null.</summary>
        [JsonProperty("status")] public string Status { get; set; }

        /// <summary>The product the quest belongs to, or null.</summary>
        [JsonProperty("product")] public string Product { get; set; }

        /// <summary>The chain or series the quest belongs to, or null.</summary>
        [JsonProperty("chainId")] public string ChainId { get; set; }

        /// <summary>The id of the graph's first node, or null for a stages-only quest.</summary>
        [JsonProperty("entry")] public string Entry { get; set; }

        /// <summary>The graph: node id to node (<c>{ type: "&lt;atom&gt;", …, goto }</c>). Empty for a stages-only quest.</summary>
        [JsonProperty("nodes")]
        [JsonConverter(typeof(OvidNodeMapConverter))]
        public Dictionary<string, JObject> Nodes { get; set; } = new Dictionary<string, JObject>();

        /// <summary>
        /// The linear stages (<c>ask</c>, <c>arrival</c>, <c>explore</c>, <c>encounter</c>, <c>return</c>), or null: a
        /// branching quest, or any quest under <c>deliveryAdapter: "graph-v1"</c>, has only the graph.
        /// </summary>
        [JsonProperty("stages")] public List<QuestStage> Stages { get; set; }

        /// <summary>The quest's objective, or null.</summary>
        [JsonProperty("objective")] public JObject Objective { get; set; }

        /// <summary>Who gives the quest (with its <c>role</c>), or null.</summary>
        [JsonProperty("quest_giver")] public ArchetypeRef QuestGiver { get; set; }

        /// <summary>Where the quest goes: <c>ruin</c>, <c>settlement</c>, a region, or null.</summary>
        [JsonProperty("destination_type")] public string DestinationType { get; set; }

        /// <summary>The destination (<c>destination_kingdom</c>, and on maps without positions the place itself), or null.</summary>
        [JsonProperty("map_location")] public JObject MapLocation { get; set; }

        /// <summary>Where the quest is handed in for role-typed quests, or null.</summary>
        [JsonProperty("completion_anchor")] public CompletionAnchor CompletionAnchor { get; set; }

        /// <summary>
        /// The quest's price: <c>{ "&lt;kind&gt;": amount }</c> per kind priced in MIDAS (<c>{}</c> until then). See
        /// <see cref="RewardAmounts"/>.
        /// </summary>
        [JsonProperty("rewards")] public JToken Rewards { get; set; }

        /// <summary>Each bonus objective's own price, by node id, or null.</summary>
        [JsonProperty("bonus_rewards")] public JObject BonusRewards { get; set; }

        /// <summary>The kind of reward the story points at (<c>{ kinds: [...] }</c>), or null. Never an amount.</summary>
        [JsonProperty("reward_hint")] public JObject RewardHint { get; set; }

        /// <summary>For an interstitial: the parent quest and the phase it fired in.</summary>
        [JsonProperty("trigger")] public QuestTrigger Trigger { get; set; }

        /// <summary>
        /// Every other field the server sent, kept as JSON (for example <c>summary</c>, <c>quest_intro</c>,
        /// <c>questgiver_full</c>, <c>journal</c>, <c>dialogue_trees</c>, <c>archetype_references</c>, <c>destination</c>,
        /// <c>villains</c>, the legacy <c>objectives</c>).
        /// </summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>();

        /// <summary>
        /// The quest exactly as the server sent it, before the SDK read it (a legacy <c>quest_context</c>, a bare-string
        /// archetype reference and every field are as they came). Null for a quest built in code. Hand it to your own
        /// parser if you keep one.
        /// </summary>
        [JsonIgnore] public JObject Raw { get; set; }

        /// <summary>
        /// What the SDK couldn't read in this quest: it isn't a JSON object, or a node of its graph isn't. Empty for a
        /// readable quest. <see cref="NarrativeValidator"/> rejects a quest with any, and says which.
        /// </summary>
        [JsonIgnore] public List<string> ReadProblems { get; } = new List<string>();

        /// <summary>Where the quest leads (<c>destination</c>, an archetype reference; a bare uuid string is read as one), or null.</summary>
        [JsonIgnore] public ArchetypeRef Destination => ArchetypeRef.From(Extra != null && Extra.TryGetValue("destination", out var d) ? d : null);

        /// <summary>The objective's target (<c>objective.target</c>; a bare uuid string is read as one), or null.</summary>
        [JsonIgnore] public ArchetypeRef ObjectiveTarget => ArchetypeRef.From(Objective?["target"]);

        /// <summary>The quest's short summary (<c>summary</c>), or null.</summary>
        [JsonIgnore] public string Summary => Extra != null && Extra.TryGetValue("summary", out var s) && s.Type == JTokenType.String ? (string)s : null;

        /// <summary>True when the quest carries a graph (play it from <see cref="Entry"/>).</summary>
        [JsonIgnore] public bool IsGraph => Nodes != null && Nodes.Count > 0 && !string.IsNullOrEmpty(Entry);

        /// <summary>True for a pushed interstitial encounter.</summary>
        [JsonIgnore]
        public bool IsInterstitial => string.Equals(QuestContext, "interstitial", StringComparison.OrdinalIgnoreCase);

        /// <summary>The first node, or null for a stages-only quest.</summary>
        [JsonIgnore] public QuestNode EntryNode => GetNode(Entry);

        /// <summary>The node <paramref name="id"/>, or null when the graph has none by that id.</summary>
        public QuestNode GetNode(string id)
        {
            if (string.IsNullOrEmpty(id) || Nodes == null) return null;
            return Nodes.TryGetValue(id, out var node) && node != null ? new QuestNode(id, node) : null;
        }

        /// <summary>The atoms the graph uses (each distinct node <c>type</c>), in no particular order.</summary>
        public IReadOnlyList<string> AtomTypes()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>();
            if (Nodes == null) return list;
            foreach (var n in Nodes.Values)
            {
                var t = n?["type"]?.Type == JTokenType.String ? (string)n["type"] : null;
                if (!string.IsNullOrEmpty(t) && seen.Add(t)) list.Add(t);
            }

            return list;
        }

        /// <summary>
        /// The numeric entries of <see cref="Rewards"/> (<c>{ "scrap": 40, "ore": 8 }</c>). Empty when the quest is
        /// unpriced. Grant them in the game.
        /// </summary>
        public IReadOnlyDictionary<string, double> RewardAmounts()
        {
            var amounts = new Dictionary<string, double>(StringComparer.Ordinal);
            if (!(Rewards is JObject o)) return amounts;
            foreach (var p in o.Properties())
            {
                if (p.Value.Type == JTokenType.Integer || p.Value.Type == JTokenType.Float)
                {
                    amounts[p.Name] = p.Value.Value<double>();
                }
                else if (p.Value.Type == JTokenType.String &&
                         double.TryParse((string)p.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    amounts[p.Name] = d;
                }
            }

            return amounts;
        }

        /// <summary>
        /// Makes sure <see cref="QuestId"/> is set, from the server's own fields only, in this order: <c>questId</c>,
        /// <c>quest_id</c>, the last part of <c>PK</c> (<c>QUEST#game#&lt;id&gt;</c>), then <c>SK</c> (as it is when
        /// it has no <c>#</c>; the last part of <c>QUEST#…#&lt;id&gt;</c>; never a <c>CHAIN#…</c> sort key). Never
        /// invents one.
        /// </summary>
        /// <returns>False when the server sent no id: the quest can't be reported and should be dropped.</returns>
        public bool EnsureQuestId()
        {
            if (!string.IsNullOrEmpty(QuestId)) return true;
            if (Extra != null)
            {
                if (Extra.TryGetValue("quest_id", out var q) && q.Type == JTokenType.String && !string.IsNullOrEmpty((string)q))
                {
                    QuestId = (string)q;
                    return true;
                }

                if (Extra.TryGetValue("PK", out var pk) && pk.Type == JTokenType.String)
                {
                    var parts = ((string)pk).Split('#');
                    if (parts.Length >= 3 && parts[parts.Length - 1].Length > 0)
                    {
                        QuestId = parts[parts.Length - 1];
                        return true;
                    }
                }

                if (Extra.TryGetValue("SK", out var sk) && sk.Type == JTokenType.String)
                {
                    var s = (string)sk;
                    if (s.Length > 0 && s.IndexOf('#') < 0)
                    {
                        QuestId = s;
                        return true;
                    }

                    var parts = s.Split('#');
                    if (s.StartsWith("QUEST#", StringComparison.Ordinal) && parts[parts.Length - 1].Length > 0)
                    {
                        QuestId = parts[parts.Length - 1];
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Reads a quest the SDK's way (what <see cref="OvidQuestConverter"/> does): null for a JSON null; for anything
        /// that isn't an object, an empty quest whose <see cref="ReadProblems"/> says what arrived (so a validator can
        /// reject it by name); otherwise the quest, with <see cref="Raw"/> set, its id resolved
        /// (<see cref="EnsureQuestId"/>) and a legacy <c>quest_context</c> normalized.
        /// </summary>
        /// <param name="token">The quest's JSON.</param>
        /// <param name="serializer">The serializer to read members with (its error handling applies); null uses the SDK's tolerant one.</param>
        public static OvidQuest FromJson(JToken token, JsonSerializer serializer = null)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return null;
            var quest = new OvidQuest();
            if (!(token is JObject source))
            {
                quest.ReadProblems.Add("the quest is a JSON " + token.Type.ToString().ToLowerInvariant() + ", not an object");
                return quest;
            }

            using (var reader = source.CreateReader())
            {
                (serializer ?? OvidJson.Serializer(null)).Populate(reader, quest);
            }

            quest.Raw = source;
            quest.QuestContext = QuestContexts.Normalize(quest.QuestContext);
            quest.EnsureQuestId();
            quest.Nodes = quest.Nodes ?? new Dictionary<string, JObject>();
            InspectNodes(source["nodes"], quest.ReadProblems);
            return quest;
        }

        private static void InspectNodes(JToken nodes, List<string> problems)
        {
            if (nodes == null || nodes.Type == JTokenType.Null) return;
            if (nodes is JObject map)
            {
                foreach (var p in map.Properties())
                {
                    if (!(p.Value is JObject)) problems.Add("node \"" + p.Name + "\" is a JSON " + p.Value.Type.ToString().ToLowerInvariant() + ", not an object");
                }
            }
            else if (nodes is JArray list)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    var node = list[i] as JObject;
                    if (node == null) problems.Add("node #" + i + " of the nodes array is a JSON " + list[i].Type.ToString().ToLowerInvariant() + ", not an object");
                    else if (node["id"]?.Type != JTokenType.String) problems.Add("node #" + i + " of the nodes array has no string id");
                }
            }
            else
            {
                problems.Add("its nodes are a JSON " + nodes.Type.ToString().ToLowerInvariant() + ", not an object of node id to node");
            }
        }
    }

    /// <summary>The <c>quest_context</c> values, and the legacy ones the server still sends on old records.</summary>
    public static class QuestContexts
    {
        /// <summary>A quest the player pulls (from <c>/v1/narrative</c>, an NPC, the pool).</summary>
        public const string Standard = "standard";

        /// <summary>An encounter OVID pushes over the live socket.</summary>
        public const string Interstitial = "interstitial";

        /// <summary>A recovery quest.</summary>
        public const string Recovery = "recovery";

        /// <summary>
        /// The current value for <paramref name="context"/>: the legacy <c>main_quest</c>, <c>side_quest</c>,
        /// <c>bounty</c>, <c>exploration</c> and <c>daily_quest</c> are <see cref="Standard"/>; anything else (null and
        /// empty included) is returned as it is.
        /// </summary>
        public static string Normalize(string context)
        {
            if (string.IsNullOrEmpty(context)) return context;
            switch (context.ToLowerInvariant())
            {
                case "main_quest":
                case "side_quest":
                case "bounty":
                case "exploration":
                case "daily_quest":
                    return Standard;
                default:
                    return context;
            }
        }
    }

    /// <summary>One node of a quest's graph: an atom (<c>dialogue</c>, <c>combat</c>, <c>epilogue</c>, …) and where it goes next.</summary>
    public sealed class QuestNode
    {
        /// <summary>Wraps a node.</summary>
        public QuestNode(string id, JObject raw)
        {
            Id = id;
            Raw = raw ?? new JObject();
        }

        /// <summary>The node's id in the graph.</summary>
        public string Id { get; }

        /// <summary>The node as the server sent it (every atom's own fields are here).</summary>
        public JObject Raw { get; }

        /// <summary>The atom: <c>dialogue</c>, <c>branch</c>, <c>combat</c>, <c>explore</c>, <c>gather</c>, <c>trade</c>, <c>lore</c>, <c>skill</c>, <c>craft</c>, <c>defend</c>, <c>escort</c>, <c>destroy</c>, <c>task</c> or <c>epilogue</c>.</summary>
        public string Type => Str("type");

        /// <summary>The next node's id, or null (an epilogue, a branch, or a dialogue whose choices jump).</summary>
        public string Goto => Str("goto");

        /// <summary>True for a bonus objective the player may skip (skipping follows <see cref="Goto"/>).</summary>
        public bool Optional => Raw["optional"]?.Type == JTokenType.Boolean && (bool)Raw["optional"];

        /// <summary>The player action this step plays, when the game declares actions; else null.</summary>
        public string Action => Str("action");

        /// <summary>True for the turn-in that ends the quest.</summary>
        public bool IsEpilogue => Type == "epilogue";

        /// <summary>The stage word to report for this node (<see cref="QuestStages.ForAtom"/>), or null.</summary>
        public string StageType => QuestStages.ForAtom(Type);

        /// <summary>A dialogue node's conversation, or null.</summary>
        public DialogueTree Dialogue => Raw["dialogue_tree"] is JObject d ? OvidJson.ToObject<DialogueTree>(d) : null;

        /// <summary>A branch node's exits (label and next node id); empty for other atoms.</summary>
        public IReadOnlyList<QuestExit> Exits
        {
            get
            {
                var list = new List<QuestExit>();
                if (!(Raw["exits"] is JArray a)) return list;
                foreach (var e in a)
                {
                    if (e is JObject o) list.Add(new QuestExit((string)o["label"], (string)o["goto"]));
                }

                return list;
            }
        }

        /// <summary>The item this node hands the player (<c>gift_item</c>), or null.</summary>
        public JObject GiftItem => Raw["gift_item"] as JObject;

        private string Str(string name)
        {
            var t = Raw[name];
            return t != null && t.Type == JTokenType.String ? (string)t : null;
        }
    }

    /// <summary>One exit of a <c>branch</c> node.</summary>
    public sealed class QuestExit
    {
        /// <summary>Creates an exit.</summary>
        public QuestExit(string label, string next)
        {
            Label = label;
            Goto = next;
        }

        /// <summary>What the choice says.</summary>
        public string Label { get; }

        /// <summary>The node it leads to.</summary>
        public string Goto { get; }
    }

    /// <summary>The stage words OVID's progress reports use, and which atom reports which.</summary>
    public static class QuestStages
    {
        /// <summary>The quest's offer dialogue.</summary>
        public const string Ask = "ask";

        /// <summary>The player reached the destination.</summary>
        public const string Arrival = "arrival";

        /// <summary>An explore or lore step.</summary>
        public const string Explore = "explore";

        /// <summary>A combat, gather, skill, trade, craft, destroy, defend, escort or task step.</summary>
        public const string Encounter = "encounter";

        /// <summary>The turn-in (the epilogue).</summary>
        public const string Return = "return";

        /// <summary>Every stage word.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Ask, Arrival, Explore, Encounter, Return };

        /// <summary>
        /// The stage word an atom reports (the server's own mapping): <c>dialogue</c> is <c>ask</c>; <c>explore</c>
        /// and <c>lore</c> are <c>explore</c>; the activity atoms are <c>encounter</c>; <c>epilogue</c> is
        /// <c>return</c>. Null for <c>branch</c> and unknown atoms (no stage).
        /// </summary>
        public static string ForAtom(string atom)
        {
            switch (atom)
            {
                case "dialogue": return Ask;
                case "explore":
                case "lore":
                    return Explore;
                case "combat":
                case "gather":
                case "skill":
                case "trade":
                case "craft":
                case "destroy":
                case "defend":
                case "escort":
                case "task":
                    return Encounter;
                case "epilogue": return Return;
                default: return null;
            }
        }

        /// <summary>True for one of the five stage words.</summary>
        public static bool IsStage(string stageType)
        {
            foreach (var s in All)
            {
                if (s == stageType) return true;
            }

            return false;
        }
    }

    /// <summary>One stage of a quest's linear <c>stages</c> list (the older format).</summary>
    [Preserve]
    public sealed class QuestStage
    {
        /// <summary>The stage word (<c>ask</c>, <c>arrival</c>, <c>explore</c>, <c>encounter</c>, <c>return</c>).</summary>
        [JsonProperty("stage_type")] public string StageType { get; set; }

        /// <summary>The stage's position in the list.</summary>
        [JsonProperty("stage_order")] public int StageOrder { get; set; }

        /// <summary>The stage's narrative text, or null.</summary>
        [JsonProperty("narrative_desc")] public string NarrativeDesc { get; set; }

        /// <summary>The stage's objective, or null.</summary>
        [JsonProperty("objective")] public JObject Objective { get; set; }

        /// <summary>The stage's conversation, or null.</summary>
        [JsonProperty("dialogue_tree")] public DialogueTree DialogueTree { get; set; }

        /// <summary>For an encounter stage: what kind (<c>combat</c>, <c>harvest</c>, <c>skill</c>, …), or null.</summary>
        [JsonProperty("encounter_type")] public string EncounterType { get; set; }

        /// <summary>Shown as the encounter starts, or null.</summary>
        [JsonProperty("reveal_desc")] public string RevealDesc { get; set; }

        /// <summary>Shown on success, or null.</summary>
        [JsonProperty("success_desc")] public string SuccessDesc { get; set; }

        /// <summary>Shown on failure, or null.</summary>
        [JsonProperty("fail_desc")] public string FailDesc { get; set; }

        /// <summary>Every other field.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>();
    }

    /// <summary>A conversation: nodes of lines and choices, from <see cref="RootNode"/>.</summary>
    [Preserve]
    public sealed class DialogueTree
    {
        /// <summary>The first line's node id.</summary>
        [JsonProperty("root_node")] public string RootNode { get; set; }

        /// <summary>The lines, by node id.</summary>
        [JsonProperty("nodes")]
        [JsonConverter(typeof(OvidDialogueNodeMapConverter))]
        public Dictionary<string, DialogueNode> Nodes { get; set; } = new Dictionary<string, DialogueNode>();

        /// <summary>The node <paramref name="id"/>, or null.</summary>
        public DialogueNode Get(string id)
        {
            if (string.IsNullOrEmpty(id) || Nodes == null) return null;
            return Nodes.TryGetValue(id, out var n) ? n : null;
        }
    }

    /// <summary>One line of a conversation.</summary>
    [Preserve]
    public sealed class DialogueNode
    {
        /// <summary>The line's kind, when the server sends one (for example <c>npc</c>, <c>player</c>, <c>end</c>), or null.</summary>
        [JsonProperty("type")] public string Type { get; set; }

        /// <summary>Who speaks (an NPC's name, or a persona id such as <c>persona:dispatcher</c>).</summary>
        [JsonProperty("speaker")] public string Speaker { get; set; }

        /// <summary>The line.</summary>
        [JsonProperty("text")] public string Text { get; set; }

        /// <summary>The player's answers; empty for a line with only <see cref="NextNode"/>.</summary>
        [JsonProperty("choices")] public List<DialogueChoice> Choices { get; set; } = new List<DialogueChoice>();

        /// <summary>The next line when there are no choices, or null.</summary>
        [JsonProperty("next_node")] public string NextNode { get; set; }

        /// <summary>Every other field.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>();
    }

    /// <summary>One answer in a conversation.</summary>
    [Preserve]
    public sealed class DialogueChoice
    {
        /// <summary>What the player says.</summary>
        [JsonProperty("text")] public string Text { get; set; }

        /// <summary>The next line's node id (it may name a node of the quest's graph instead).</summary>
        [JsonProperty("next_node")] public string NextNode { get; set; }

        /// <summary>A short authored line the choice reveals (keep and show it; not a catalog snippet), or null.</summary>
        [JsonProperty("lore_payload")] public JToken LorePayload { get; set; }
    }

    /// <summary>
    /// A reference to a record (an NPC, a place, an enemy): its table and uuid, and display overrides. The server
    /// sometimes sends only the uuid, as a bare string: that reads as <c>{ archetype_uuid }</c>.
    /// </summary>
    [Preserve]
    [JsonConverter(typeof(ArchetypeRefConverter))]
    public sealed class ArchetypeRef
    {
        /// <summary>
        /// A reference read from <paramref name="token"/>: an object, or a bare uuid string (<c>{ archetype_uuid }</c>).
        /// Null for anything else.
        /// </summary>
        public static ArchetypeRef From(JToken token)
        {
            return OvidJson.ToObject<ArchetypeRef>(token);
        }

        /// <summary>The monster type, when the reference is to a creature, or null.</summary>
        [JsonProperty("monster_type")] public string MonsterType { get; set; }

        /// <summary>The creature type, or null.</summary>
        [JsonProperty("creature_type")] public string CreatureType { get; set; }

        /// <summary>The record's table (collection).</summary>
        [JsonProperty("archetype_table")] public string ArchetypeTable { get; set; }

        /// <summary>The record's uuid (its art is <c>{cdn}/{uuid}/{uuid}.png</c>).</summary>
        [JsonProperty("archetype_uuid")] public string ArchetypeUuid { get; set; }

        /// <summary>A display name that overrides the record's, or null.</summary>
        [JsonProperty("name")] public string Name { get; set; }

        /// <summary>The giver's role (<c>innkeeper</c>, <c>blacksmith</c>, …), or null.</summary>
        [JsonProperty("role")] public string Role { get; set; }

        /// <summary>A narrative override, or null.</summary>
        [JsonProperty("narrative_desc")] public string NarrativeDesc { get; set; }

        /// <summary>Every other field.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>();
    }

    /// <summary>Where a role-typed quest is handed in.</summary>
    [Preserve]
    public sealed class CompletionAnchor
    {
        /// <summary><c>role</c> for role-typed quests.</summary>
        [JsonProperty("mode")] public string Mode { get; set; }

        /// <summary>The role the quest is handed in at.</summary>
        [JsonProperty("role")] public string Role { get; set; }
    }

    /// <summary>When an interstitial fires: the parent quest and the phase.</summary>
    [Preserve]
    public sealed class QuestTrigger
    {
        /// <summary><c>travel_outbound</c>, <c>at_destination</c>, <c>travel_return</c> or <c>post_completion</c>.</summary>
        [JsonProperty("phase")] public string Phase { get; set; }

        /// <summary>The parent quest's id (possibly with a <c>QUEST#…#</c> prefix: see <see cref="ParentQuestUuid"/>).</summary>
        [JsonProperty("parent_quest_id")] public string ParentQuestId { get; set; }

        /// <summary>The parent quest's id without any <c>QUEST#product#</c> prefix.</summary>
        [JsonIgnore]
        public string ParentQuestUuid
        {
            get
            {
                if (string.IsNullOrEmpty(ParentQuestId) || !ParentQuestId.StartsWith("QUEST#", StringComparison.Ordinal)) return ParentQuestId;
                var parts = ParentQuestId.Split('#');
                return parts[parts.Length - 1];
            }
        }
    }
}
