using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The player's position in the game's tiers (macro, meso, micro; e.g. Leg / Act / Beat), as whole numbers from 0.
    /// It names the delivery window; the world clock, not this, decides which quests are eligible.
    /// </summary>
    [Preserve]
    public sealed class TemporalContext
    {
        /// <summary>An empty position (0, 0, 0).</summary>
        public TemporalContext()
        {
        }

        /// <summary>A position.</summary>
        public TemporalContext(int macro, int meso, int week)
        {
            Macro = macro;
            Meso = meso;
            Week = week;
        }

        /// <summary>The top tier (Mana Burn's year).</summary>
        [JsonProperty("macro")] public int Macro { get; set; }

        /// <summary>The middle tier (Mana Burn's season).</summary>
        [JsonProperty("meso")] public int Meso { get; set; }

        /// <summary>The micro tier.</summary>
        [JsonProperty("week")] public int Week { get; set; }

        /// <summary>Reads <c>year</c> as <see cref="Macro"/> (the server echoes whichever name was sent).</summary>
        [JsonProperty("year", NullValueHandling = NullValueHandling.Ignore)]
        private int? Year
        {
            get => null;
            set
            {
                if (value.HasValue) Macro = value.Value;
            }
        }

        /// <summary>Reads <c>season</c> as <see cref="Meso"/>.</summary>
        [JsonProperty("season", NullValueHandling = NullValueHandling.Ignore)]
        private int? Season
        {
            get => null;
            set
            {
                if (value.HasValue) Meso = value.Value;
            }
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return "macro " + Macro + ", meso " + Meso + ", week " + Week;
        }
    }

    /// <summary>What <c>POST /v1/narrative</c> returns: the quests, choice encounters, lore and ambient content for the player now.</summary>
    [Preserve]
    public sealed class NarrativeResponse
    {
        /// <summary>The response's id.</summary>
        [JsonProperty("response_id")] public string ResponseId { get; set; }

        /// <summary>The request's <c>temporal_context</c>, echoed.</summary>
        [JsonProperty("temporal_context")] public TemporalContext TemporalContext { get; set; }

        /// <summary>
        /// The quests the player can take, after the SDK's checks (<see cref="NarrativeValidator"/>): each has an id
        /// and something to play. <c>[]</c> on a new product usually means none has been written yet.
        /// </summary>
        [JsonProperty("quests")] public List<OvidQuest> Quests { get; set; } = new List<OvidQuest>();

        /// <summary>Choice encounters (report a choice with <c>/v1/encounter-resolution</c>).</summary>
        [JsonProperty("encounters")] public List<ChoiceEncounter> Encounters { get; set; } = new List<ChoiceEncounter>();

        /// <summary>Background chatter.</summary>
        [JsonProperty("ambient")] public AmbientContent Ambient { get; set; } = new AmbientContent();

        /// <summary>Advisory state the server proposes; safe to ignore (nothing reads it).</summary>
        [JsonProperty("proposed_state")] public List<StateProposal> ProposedState { get; set; } = new List<StateProposal>();

        /// <summary>Lore delivered with this response.</summary>
        [JsonProperty("lore")] public List<LoreSnippet> Lore { get; set; } = new List<LoreSnippet>();

        /// <summary>The product's world clock (the only way a client reads it), or null when it has none.</summary>
        [JsonProperty("world_clock")] public WorldClock WorldClock { get; set; }

        /// <summary>The events within the player's world state (only present when there are any).</summary>
        [JsonProperty("events")] public List<OvidEvent> Events { get; set; } = new List<OvidEvent>();

        /// <summary>The quests the SDK dropped, and why (no id, another product, nothing to play, an atom the game doesn't play).</summary>
        [JsonIgnore] public List<RejectedQuest> Rejected { get; set; } = new List<RejectedQuest>();
    }

    /// <summary>A quest the SDK refused to hand to the game, and why.</summary>
    public sealed class RejectedQuest
    {
        /// <summary>Creates one.</summary>
        public RejectedQuest(OvidQuest quest, string reason)
            : this(quest, reason, null)
        {
        }

        /// <summary>Creates one with its reason's code.</summary>
        public RejectedQuest(OvidQuest quest, string reason, string code)
        {
            Quest = quest;
            Reason = reason;
            Code = code;
        }

        /// <summary>The quest as the SDK read it (may be null).</summary>
        public OvidQuest Quest { get; }

        /// <summary>The quest exactly as the server sent it (<see cref="OvidQuest.Raw"/>), or null.</summary>
        public JObject Raw => Quest?.Raw;

        /// <summary>Why it was dropped, exactly: the node, the field or the value at fault.</summary>
        public string Reason { get; }

        /// <summary>The reason as one of <see cref="QuestRejections"/>, or null.</summary>
        public string Code { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            var name = Quest?.QuestId ?? Quest?.Title ?? "(no id)";
            if (Quest?.QuestId != null && !string.IsNullOrEmpty(Quest.Title)) name += " \"" + Quest.Title + "\"";
            return name + ": " + Reason + (Code != null ? " [" + Code + "]" : string.Empty);
        }
    }

    /// <summary>A choice encounter delivered by <c>/v1/narrative</c>.</summary>
    [Preserve]
    public sealed class ChoiceEncounter
    {
        /// <summary>The encounter's id: send it as <c>encounter_id</c>.</summary>
        [JsonProperty("encounter_id")] public string EncounterId { get; set; }

        /// <summary>Its kind.</summary>
        [JsonProperty("type")] public string Type { get; set; }

        /// <summary>The opening text.</summary>
        [JsonProperty("narrative_intro")] public string NarrativeIntro { get; set; }

        /// <summary>The choices (<c>choice_id</c>, <c>text</c>, …).</summary>
        [JsonProperty("choices")] public JArray Choices { get; set; }

        /// <summary>Every other field.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>();
    }

    /// <summary>Background chatter: the descriptions of recent world events (at most 5), and barks (empty today).</summary>
    [Preserve]
    public sealed class AmbientContent
    {
        /// <summary>Gossip lines.</summary>
        [JsonProperty("gossip")] public List<string> Gossip { get; set; } = new List<string>();

        /// <summary>Barks (always empty today).</summary>
        [JsonProperty("barks")] public List<string> Barks { get; set; } = new List<string>();
    }

    /// <summary>A state change the server proposes (advisory; nothing reads it).</summary>
    [Preserve]
    public sealed class StateProposal
    {
        /// <summary><c>set_flag</c>, <c>increment_counter</c> or <c>clear_flag</c>.</summary>
        [JsonProperty("operation")] public string Operation { get; set; }

        /// <summary>The flag's key.</summary>
        [JsonProperty("key")] public string Key { get; set; }

        /// <summary>The value.</summary>
        [JsonProperty("value")] public string Value { get; set; }
    }

    /// <summary>A lore snippet delivered with <c>/v1/narrative</c>.</summary>
    [Preserve]
    public sealed class LoreSnippet
    {
        /// <summary>The snippet's id: report it as <c>lore_id</c>.</summary>
        [JsonProperty("lore_id")] public string LoreId { get; set; }

        /// <summary>The title.</summary>
        [JsonProperty("title")] public string Title { get; set; }

        /// <summary>The text.</summary>
        [JsonProperty("content")] public string Content { get; set; }

        /// <summary>The category (lower case).</summary>
        [JsonProperty("category")] public string Category { get; set; }
    }

    /// <summary>The product's world clock, as <c>/v1/narrative</c> reports it.</summary>
    [Preserve]
    public sealed class WorldClock
    {
        /// <summary><c>dev</c> (the gate is off), <c>rehearsal</c> or <c>live</c>.</summary>
        [JsonProperty("mode")] public string Mode { get; set; }

        /// <summary>The current micro beat's id.</summary>
        [JsonProperty("currentMicro")] public string CurrentMicro { get; set; }

        /// <summary>The current meso's id.</summary>
        [JsonProperty("currentMeso")] public string CurrentMeso { get; set; }

        /// <summary>The current macro's id.</summary>
        [JsonProperty("currentMacro")] public string CurrentMacro { get; set; }

        /// <summary>The chapter's title, or null.</summary>
        [JsonProperty("chapterTitle")] public string ChapterTitle { get; set; }

        /// <summary>The epoch.</summary>
        [JsonProperty("currentEpoch")] public int CurrentEpoch { get; set; }
    }

    /// <summary>
    /// An event within the player's world state. On one shared world, events that took place carry
    /// <see cref="FiredAt"/>: play each once and keep its id. On each player's own clock, check <see cref="When"/>.
    /// </summary>
    [Preserve]
    public sealed class OvidEvent
    {
        /// <summary>The event's id (keep it, so it isn't played twice).</summary>
        [JsonProperty("event_id")] public string EventId { get; set; }

        /// <summary>The world state it belongs to.</summary>
        [JsonProperty("state_id")] public string StateId { get; set; }

        /// <summary>The title.</summary>
        [JsonProperty("title")] public string Title { get; set; }

        /// <summary>The description.</summary>
        [JsonProperty("description")] public string Description { get; set; }

        /// <summary>The category (for example <c>WORLD_EVENT</c>).</summary>
        [JsonProperty("category")] public string Category { get; set; }

        /// <summary><c>open</c> (plays as the player enters the state), or null.</summary>
        [JsonProperty("at")] public string At { get; set; }

        /// <summary>True when the event moves the story on.</summary>
        [JsonProperty("advances")] public bool Advances { get; set; }

        /// <summary>The faction it belongs to, or null (everyone's).</summary>
        [JsonProperty("faction")] public string Faction { get; set; }

        /// <summary>When it took place (one shared world), or null.</summary>
        [JsonProperty("fired_at")] public string FiredAt { get; set; }

        /// <summary>Its trigger (each player's own clock), or null.</summary>
        [JsonProperty("when")] public JToken When { get; set; }
    }

    /// <summary>What <c>POST /v1/npc-offers</c> returns: the quests an NPC gives that the player can take, its lore and its shop.</summary>
    [Preserve]
    public sealed class NpcOffers
    {
        /// <summary>The NPC's uuid.</summary>
        [JsonProperty("npc")] public string Npc { get; set; }

        /// <summary>The NPC's role, or null.</summary>
        [JsonProperty("role")] public string Role { get; set; }

        /// <summary>The place's <c>source_uuid</c>, or null.</summary>
        [JsonProperty("location")] public string Location { get; set; }

        /// <summary>The quests this NPC gives that the player can take now.</summary>
        [JsonProperty("quests")] public List<OvidQuest> Quests { get; set; } = new List<OvidQuest>();

        /// <summary>The lore it can tell (<c>known</c>) or unlock (<c>reveals</c>).</summary>
        [JsonProperty("lore")] public NpcLore Lore { get; set; } = new NpcLore();

        /// <summary>The id of the game's shop this NPC sells from, or null.</summary>
        [JsonProperty("shop")] public string Shop { get; set; }

        /// <summary>The quests the SDK dropped, and why.</summary>
        [JsonIgnore] public List<RejectedQuest> Rejected { get; set; } = new List<RejectedQuest>();
    }

    /// <summary>An NPC's lore.</summary>
    [Preserve]
    public sealed class NpcLore
    {
        /// <summary>World-known snippets it can tell.</summary>
        [JsonProperty("known")] public List<LoreEntry> Known { get; set; } = new List<LoreEntry>();

        /// <summary>Hidden snippets it can unlock (report one with <c>context: npc</c>).</summary>
        [JsonProperty("reveals")] public List<LoreEntry> Reveals { get; set; } = new List<LoreEntry>();
    }

    /// <summary>A catalog lore snippet (every lore route uses this shape).</summary>
    [Preserve]
    public sealed class LoreEntry
    {
        /// <summary>The lore set.</summary>
        [JsonProperty("loreSetId")] public string LoreSetId { get; set; }

        /// <summary>The snippet's index in its set.</summary>
        [JsonProperty("snippetIndex")] public int SnippetIndex { get; set; }

        /// <summary>The snippet's catalog id: report finds with it as <c>lore_id</c>.</summary>
        [JsonProperty("snippetId")] public string SnippetId { get; set; }

        /// <summary>The title.</summary>
        [JsonProperty("title")] public string Title { get; set; }

        /// <summary>The text.</summary>
        [JsonProperty("narrative")] public string Narrative { get; set; }

        /// <summary>A hint, or null.</summary>
        [JsonProperty("hint")] public string Hint { get; set; }

        /// <summary>The rarity, or null.</summary>
        [JsonProperty("rarity")] public string Rarity { get; set; }

        /// <summary>The category, or null.</summary>
        [JsonProperty("category")] public string Category { get; set; }

        /// <summary>The snippet's physical form (letter, tablet…): one of the game's declared <c>settings.lore.itemTypes</c>,
        /// else its <c>defaultItemType</c>; null when neither is set. Draw the find as this object.</summary>
        [JsonProperty("itemType")] public string ItemType { get; set; }

        /// <summary>In the codex: when the player found it.</summary>
        [JsonProperty("discoveredAt")] public string DiscoveredAt { get; set; }

        /// <summary>In the codex: how they found it.</summary>
        [JsonProperty("context")] public string Context { get; set; }
    }

    /// <summary>What <c>POST /v1/codex</c> returns: what this player has found.</summary>
    [Preserve]
    public sealed class Codex
    {
        /// <summary>The player's finds, oldest first.</summary>
        [JsonProperty("entries")] public List<LoreEntry> Entries { get; set; } = new List<LoreEntry>();
    }

    /// <summary>What <c>POST /v1/codex/world</c> returns: what the whole world knows.</summary>
    [Preserve]
    public sealed class WorldCodex
    {
        /// <summary>World-known snippets.</summary>
        [JsonProperty("snippets")] public List<LoreEntry> Snippets { get; set; } = new List<LoreEntry>();

        /// <summary>Sets the community has revealed (<c>loreSetId</c>, <c>title</c>, <c>fullNarrative</c>).</summary>
        [JsonProperty("revealedSets")] public JArray RevealedSets { get; set; } = new JArray();
    }

    /// <summary>What <c>POST /v1/lore/eligible</c> returns: snippets this player could find now.</summary>
    [Preserve]
    public sealed class EligibleLore
    {
        /// <summary>False when the pool channel is off.</summary>
        [JsonProperty("enabled")] public bool Enabled { get; set; }

        /// <summary><c>client</c> (pick from <see cref="Snippets"/>) or <c>server</c>.</summary>
        [JsonProperty("owner")] public string Owner { get; set; }

        /// <summary>The snippets.</summary>
        [JsonProperty("snippets")] public List<LoreEntry> Snippets { get; set; } = new List<LoreEntry>();

        /// <summary>How many were eligible before the limit.</summary>
        [JsonProperty("eligibleCount")] public int EligibleCount { get; set; }
    }

    /// <summary>What <c>GET /ovid/player/{uid}</c> returns: the player's OVID profile.</summary>
    [Preserve]
    public sealed class OvidPlayer
    {
        /// <summary>The player's id.</summary>
        [JsonProperty("player_id")] public string PlayerId { get; set; }

        /// <summary>The OVID profile (for example <c>player_archetype</c>), or null for a player OVID hasn't seen.</summary>
        [JsonProperty("profile")] public JObject Profile { get; set; }
    }

    /// <summary>What <c>GET /game/ovid/map</c> returns: the game's places.</summary>
    [Preserve]
    public sealed class OvidMap
    {
        /// <summary>The places.</summary>
        [JsonProperty("locations")] public List<MapPlace> Locations { get; set; } = new List<MapPlace>();

        /// <summary>How many came back.</summary>
        [JsonProperty("count")] public int Count { get; set; }
    }

    /// <summary>A place on the game's OVID map (build its image from the game's own CDN, not <c>image_data.url</c>).</summary>
    [Preserve]
    public sealed class MapPlace
    {
        /// <summary>The place's record uuid.</summary>
        [JsonProperty("source_uuid")] public string SourceUuid { get; set; }

        /// <summary>The place's id on the map, or null.</summary>
        [JsonProperty("location_id")] public string LocationId { get; set; }

        /// <summary>The name.</summary>
        [JsonProperty("name")] public string Name { get; set; }

        /// <summary><c>SETTLEMENT</c>, <c>RUIN</c>, ….</summary>
        [JsonProperty("location_type")] public string LocationType { get; set; }

        /// <summary>Its position (<c>{ x, y }</c>), or null.</summary>
        [JsonProperty("position")] public JObject Position { get; set; }

        /// <summary>The region it's in, or null.</summary>
        [JsonProperty("kingdom")] public JToken Kingdom { get; set; }

        /// <summary>Its biome, or null.</summary>
        [JsonProperty("biome")] public JObject Biome { get; set; }

        /// <summary>Settlements: who lives there, by role.</summary>
        [JsonProperty("merchants")] public JObject Merchants { get; set; }

        /// <summary>The quests active there, or null.</summary>
        [JsonProperty("active_quests")] public JToken ActiveQuests { get; set; }

        /// <summary>Settlements: the place's shops, by slot (<c>{ slot: { … } }</c>), or null.</summary>
        [JsonProperty("shops")] public JObject Shops { get; set; }

        /// <summary>True when the place still needs a curator's look, or null when the server didn't say.</summary>
        [JsonProperty("needs_curation")] public bool? NeedsCuration { get; set; }

        /// <summary>The dungeon type, or null.</summary>
        [JsonProperty("dungeon_type")] public string DungeonType { get; set; }

        /// <summary>Ruins: the ruin type, or null.</summary>
        [JsonProperty("ruin_type")] public string RuinType { get; set; }

        /// <summary>Every other field.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>();

        /// <summary>The place's <c>position</c> (<c>{ x, y }</c>, numbers or numeric strings), when it has one.</summary>
        public bool TryGetPosition(out double x, out double y)
        {
            x = 0;
            y = 0;
            return Position != null && Number(Position["x"], out x) && Number(Position["y"], out y);
        }

        private static bool Number(JToken t, out double value)
        {
            value = 0;
            if (t == null) return false;
            if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float)
            {
                value = t.Value<double>();
                return true;
            }

            return t.Type == JTokenType.String && double.TryParse((string)t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
        }
    }

    /// <summary>What <c>POST /v1/quest-start</c> returns.</summary>
    [Preserve]
    public sealed class QuestStarted
    {
        /// <summary><c>ok</c>.</summary>
        [JsonProperty("status")] public string Status { get; set; }

        /// <summary>The event the start was recorded as.</summary>
        [JsonProperty("eventId")] public string EventId { get; set; }

        /// <summary>The quest's id.</summary>
        [JsonProperty("questId")] public string QuestId { get; set; }
    }
}
