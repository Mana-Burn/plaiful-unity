using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>What <see cref="NarrativeValidator"/> checks.</summary>
    public sealed class NarrativeValidationOptions
    {
        /// <summary>The configured product: a quest naming another product is dropped. Null skips the check.</summary>
        public string Product { get; set; }

        /// <summary>
        /// The atoms the game plays (its declaration's <c>atoms.allowed</c>). A quest using any other atom is dropped.
        /// Null (the default) accepts every atom.
        /// </summary>
        public ICollection<string> PlayableAtoms { get; set; }

        /// <summary>Drop quests that only have <c>stages</c> (for a client that plays the graph only). Default false.</summary>
        public bool RequireGraph { get; set; }
    }

    /// <summary>
    /// Fail-closed checks on what OVID delivers, before the game sees it: every quest must have the server's id,
    /// belong to the configured product, and have something to play (a graph whose <c>entry</c> exists, or stages); a
    /// game that lists its playable atoms gets only quests made of them. A dropped quest never blocks the others, and is
    /// never lost quietly: it's in <c>Rejected</c> with the exact reason (the node, the field, the value) and a code.
    /// Lifted from Mana Burn's client (its temporal and flag-allowlist checks are gone: the world clock decides
    /// eligibility, and <c>proposed_state</c> is advisory).
    /// </summary>
    public static class NarrativeValidator
    {
        /// <summary>Checks each quest of <paramref name="response"/>: the good ones stay in <c>Quests</c>; the others move to <c>Rejected</c>.</summary>
        public static NarrativeResponse Validate(NarrativeResponse response, NarrativeValidationOptions options = null)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            var accepted = Filter(response.Quests, options, response.Rejected);
            response.Quests = accepted;
            response.Encounters = response.Encounters ?? new List<ChoiceEncounter>();
            response.Encounters.RemoveAll(e => e == null || string.IsNullOrEmpty(e.EncounterId));
            response.Lore = response.Lore ?? new List<LoreSnippet>();
            response.Lore.RemoveAll(l => l == null);
            response.Events = response.Events ?? new List<OvidEvent>();
            response.Ambient = response.Ambient ?? new AmbientContent();
            response.ProposedState = response.ProposedState ?? new List<StateProposal>();
            return response;
        }

        /// <summary>Checks the quests of an NPC's offers.</summary>
        public static NpcOffers Validate(NpcOffers offers, NarrativeValidationOptions options = null)
        {
            if (offers == null) throw new ArgumentNullException(nameof(offers));
            offers.Quests = Filter(offers.Quests, options, offers.Rejected);
            offers.Lore = offers.Lore ?? new NpcLore();
            return offers;
        }

        /// <summary>Why <paramref name="quest"/> can't be played, or null when it can.</summary>
        public static string Check(OvidQuest quest, NarrativeValidationOptions options = null)
        {
            return Check(quest, options, out _);
        }

        /// <summary>
        /// Why <paramref name="quest"/> can't be played (naming the node, the field or the value), or null when it can;
        /// <paramref name="code"/> is the reason as one of <see cref="QuestRejections"/>.
        /// </summary>
        public static string Check(OvidQuest quest, NarrativeValidationOptions options, out string code)
        {
            code = null;
            if (quest == null)
            {
                code = QuestRejections.NotAnObject;
                return "the quest is null";
            }

            if (quest.ReadProblems.Count > 0 && quest.Raw == null)
            {
                code = QuestRejections.NotAnObject;
                return quest.ReadProblems[0];
            }

            if (!quest.EnsureQuestId())
            {
                code = QuestRejections.NoQuestId;
                return "the server sent no quest id (questId, quest_id, PK or SK), so it can't be reported";
            }

            var product = options?.Product;
            if (!string.IsNullOrEmpty(product) && !string.IsNullOrEmpty(quest.Product) && !string.Equals(quest.Product, product, StringComparison.Ordinal))
            {
                code = QuestRejections.WrongProduct;
                return "it belongs to product \"" + quest.Product + "\", not \"" + product + "\"";
            }

            if (quest.ReadProblems.Count > 0)
            {
                code = QuestRejections.UnreadableNode;
                return "its graph can't be read: " + string.Join("; ", quest.ReadProblems);
            }

            var hasNodes = quest.Nodes != null && quest.Nodes.Count > 0;
            if (hasNodes)
            {
                if (string.IsNullOrEmpty(quest.Entry))
                {
                    code = QuestRejections.NoEntry;
                    return "its graph has no entry node (\"entry\" is " + Describe(quest.Raw?["entry"]) + "; its nodes: " + NodeIds(quest) + ")";
                }

                if (!quest.Nodes.ContainsKey(quest.Entry))
                {
                    code = QuestRejections.EntryMissing;
                    return "its entry node \"" + quest.Entry + "\" isn't in the graph (its nodes: " + NodeIds(quest) + ")";
                }

                foreach (var kv in quest.Nodes)
                {
                    var t = kv.Value?["type"];
                    var type = t?.Type == JTokenType.String ? (string)t : null;
                    if (string.IsNullOrEmpty(type))
                    {
                        code = QuestRejections.UntypedNode;
                        return "node \"" + kv.Key + "\" has no atom type (\"type\" is " + Describe(t) + ")";
                    }
                }
            }
            else if (options != null && options.RequireGraph)
            {
                code = QuestRejections.GraphOnly;
                return "it has no graph (entry and nodes), and this game plays the graph only";
            }
            else if (quest.Stages == null || quest.Stages.Count == 0)
            {
                code = QuestRejections.NothingToPlay;
                return "it has nothing to play (no graph and no stages)";
            }

            var playable = options?.PlayableAtoms;
            if (playable != null && hasNodes)
            {
                foreach (var kv in quest.Nodes)
                {
                    var atom = (string)kv.Value["type"];
                    if (!playable.Contains(atom))
                    {
                        code = QuestRejections.AtomNotPlayable;
                        return "it uses the atom \"" + atom + "\" (node \"" + kv.Key + "\"), which this game doesn't play";
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Checks a list of quests (the pool, or a game's own list): the good ones are returned, the others added to
        /// <paramref name="rejected"/> with their reasons.
        /// </summary>
        public static List<OvidQuest> Validate(List<OvidQuest> quests, NarrativeValidationOptions options, List<RejectedQuest> rejected)
        {
            return Filter(quests, options, rejected);
        }

        private static List<OvidQuest> Filter(List<OvidQuest> quests, NarrativeValidationOptions options, List<RejectedQuest> rejected)
        {
            var accepted = new List<OvidQuest>();
            if (quests == null) return accepted;
            foreach (var q in quests)
            {
                var why = Check(q, options, out var code);
                if (why == null) accepted.Add(q);
                else rejected?.Add(new RejectedQuest(q, why, code));
            }

            return accepted;
        }

        private static string NodeIds(OvidQuest quest)
        {
            var ids = new List<string>();
            foreach (var id in quest.Nodes.Keys)
            {
                if (ids.Count == 12)
                {
                    ids.Add("and " + (quest.Nodes.Count - 12) + " more");
                    break;
                }

                ids.Add(id);
            }

            return ids.Count == 0 ? "none" : string.Join(", ", ids);
        }

        private static string Describe(JToken t)
        {
            if (t == null) return "missing";
            if (t.Type == JTokenType.Null) return "null";
            if (t.Type == JTokenType.String) return (string)t == string.Empty ? "empty" : "\"" + (string)t + "\"";
            return "a JSON " + t.Type.ToString().ToLowerInvariant();
        }
    }

    /// <summary>Why <see cref="NarrativeValidator"/> rejected a quest (<see cref="RejectedQuest.Code"/>).</summary>
    public static class QuestRejections
    {
        /// <summary>The quest isn't a JSON object (or is null).</summary>
        public const string NotAnObject = "not_an_object";

        /// <summary>The server sent no id (<c>questId</c>, <c>quest_id</c>, <c>PK</c>, <c>SK</c>).</summary>
        public const string NoQuestId = "no_quest_id";

        /// <summary>It names another product.</summary>
        public const string WrongProduct = "wrong_product";

        /// <summary>A node of its graph isn't an object (or an array node has no id).</summary>
        public const string UnreadableNode = "unreadable_node";

        /// <summary>Its graph has nodes but no <c>entry</c>.</summary>
        public const string NoEntry = "no_entry";

        /// <summary>Its <c>entry</c> names a node the graph doesn't have.</summary>
        public const string EntryMissing = "entry_missing";

        /// <summary>A node has no atom <c>type</c>.</summary>
        public const string UntypedNode = "untyped_node";

        /// <summary>It has only stages, and the game plays the graph only.</summary>
        public const string GraphOnly = "graph_only";

        /// <summary>No graph and no stages.</summary>
        public const string NothingToPlay = "nothing_to_play";

        /// <summary>It uses an atom the game doesn't play.</summary>
        public const string AtomNotPlayable = "atom_not_playable";
    }

    /// <summary>
    /// Where OVID's client reports what it's doing (requests, latency, failures). The SDK has none by default; pass
    /// one to see OVID's traffic in your own analytics. Lifted from Mana Burn's client; never given the player's email.
    /// </summary>
    public interface INarrativeTelemetry
    {
        /// <summary>An event, such as <c>ovid_request_sent</c> or <c>ovid_response_received</c>.</summary>
        void Track(string eventName, IDictionary<string, object> properties);

        /// <summary>A failure, such as <c>ovid_request_failed</c>.</summary>
        void TrackError(string errorType, string message, IDictionary<string, object> context);
    }

    /// <summary>
    /// Builds a <see cref="NarrativeRequest"/> from the game's own systems: each piece is a function the game supplies
    /// (its clock, its quest log, its tags…), read at <see cref="Build"/>. Lifted from Mana Burn's client, which read
    /// six game services; here they're plain functions, and the player id comes from the sign-in, never the game.
    /// </summary>
    public sealed class NarrativeContextBuilder
    {
        /// <summary>The player's position in the tiers. Required.</summary>
        public Func<TemporalContext> Temporal { get; set; }

        /// <summary>The player's quest log, or null for an empty one.</summary>
        public Func<QuestLog> QuestLog { get; set; }

        /// <summary>The player's tags, or null.</summary>
        public Func<IList<string>> Tags { get; set; }

        /// <summary>The player's level, or null.</summary>
        public Func<int?> Level { get; set; }

        /// <summary>The player's factions (games that declare factions), or null.</summary>
        public Func<IList<string>> Factions { get; set; }

        /// <summary>The player's unlocked action flags (games that declare unlocks), or null.</summary>
        public Func<IList<string>> Unlocked { get; set; }

        /// <summary>The settlement the player is in, or null.</summary>
        public Func<string> Settlement { get; set; }

        /// <summary>The client-owned cursor (<c>playerState: "client"</c>), or null.</summary>
        public Func<JObject> Cursor { get; set; }

        /// <summary>A request of <paramref name="requestType"/> from the current state of the game.</summary>
        /// <exception cref="InvalidOperationException"><see cref="Temporal"/> isn't set.</exception>
        public NarrativeRequest Build(string requestType = NarrativeRequestTypes.Quest)
        {
            if (Temporal == null) throw new InvalidOperationException("NarrativeContextBuilder.Temporal isn't set: OVID needs the player's position in the tiers.");
            return new NarrativeRequest
            {
                RequestType = requestType,
                TemporalContext = Temporal() ?? new TemporalContext(),
                Settlement = Settlement?.Invoke(),
                Cursor = Cursor?.Invoke(),
                PlayerContext = new PlayerContext
                {
                    QuestLog = QuestLog?.Invoke() ?? new QuestLog(),
                    Tags = Tags?.Invoke() ?? new List<string>(),
                    Level = Level?.Invoke(),
                    Factions = Factions?.Invoke(),
                    Unlocked = Unlocked?.Invoke(),
                },
            };
        }

        /// <summary>An <see cref="NpcOffersRequest"/> for <paramref name="npc"/> from the current state of the game.</summary>
        public NpcOffersRequest BuildNpcOffers(string npc, string location = null)
        {
            var r = Build();
            return new NpcOffersRequest
            {
                Npc = npc,
                Location = location,
                TemporalContext = r.TemporalContext,
                PlayerContext = r.PlayerContext,
                Cursor = r.Cursor,
            };
        }
    }
}
