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
    /// (<c>ovid-client.md</c> §3.4); everything else the server sends is kept in <see cref="Extra"/>.
    /// </summary>
    [Preserve]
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

        /// <summary><c>standard</c> (pulled), <c>interstitial</c> (pushed) or <c>recovery</c>.</summary>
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

        /// <summary>Every other field the server sent, kept as JSON.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>();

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
        /// Makes sure <see cref="QuestId"/> is set, from the server's own fields only (<c>questId</c>, <c>quest_id</c>,
        /// or the last part of <c>PK</c> such as <c>QUEST#game#&lt;id&gt;</c>). Never invents one.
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
            }

            return false;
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

    /// <summary>A reference to a record (an NPC, a place, an enemy): its table and uuid, and display overrides.</summary>
    [Preserve]
    public sealed class ArchetypeRef
    {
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
