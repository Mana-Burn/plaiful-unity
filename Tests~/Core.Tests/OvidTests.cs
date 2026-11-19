using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    internal static class Ovid
    {
        public const string Base = "https://ovid.example.com";

        public static JObject GraphQuest(string id = "q-12", string product = "game", Action<JObject> edit = null)
        {
            var q = new JObject
            {
                ["questId"] = id,
                ["title"] = "The lost courier",
                ["product"] = product,
                ["quest_context"] = "standard",
                ["quest_track"] = "main",
                ["questType"] = "deliver",
                ["difficulty"] = "easy",
                ["entry"] = "offer",
                ["nodes"] = new JObject
                {
                    ["offer"] = new JObject
                    {
                        ["type"] = "dialogue",
                        ["npc"] = new JObject { ["name"] = "Mara" },
                        ["dialogue_tree"] = new JObject
                        {
                            ["root_node"] = "d1",
                            ["nodes"] = new JObject
                            {
                                ["d1"] = new JObject
                                {
                                    ["speaker"] = "Mara",
                                    ["text"] = "Will you take this to Haven?",
                                    ["choices"] = new JArray(
                                        new JObject { ["text"] = "Yes", ["next_node"] = "fight" },
                                        new JObject { ["text"] = "No", ["next_node"] = "d2", ["lore_payload"] = "She sighs." }),
                                },
                                ["d2"] = new JObject { ["speaker"] = "Mara", ["text"] = "Pity.", ["next_node"] = "" },
                            },
                        },
                        ["gift_item"] = new JObject { ["item_id"] = "letter-1", ["item_type"] = "letter", ["name"] = "Letter", ["quantity"] = 1, ["mode"] = "carry" },
                        ["goto"] = "fight",
                    },
                    ["fight"] = new JObject { ["type"] = "combat", ["enemy"] = new JObject { ["name"] = "Wolf" }, ["goto"] = "fork", ["optional"] = false },
                    ["fork"] = new JObject { ["type"] = "branch", ["exits"] = new JArray(new JObject { ["label"] = "Left", ["goto"] = "end" }, new JObject { ["label"] = "Right", ["goto"] = "end" }) },
                    ["end"] = new JObject { ["type"] = "epilogue", ["close"] = "Thank you." },
                },
                ["stages"] = null,
                ["quest_giver"] = new JObject { ["archetype_table"] = "game-npc-merchant", ["archetype_uuid"] = "npc-1", ["role"] = "innkeeper" },
                ["rewards"] = new JObject { ["scrap"] = 40, ["ore"] = "8", ["note"] = "x" },
                ["reward_hint"] = new JObject { ["kinds"] = new JArray("scrap") },
                ["map_location"] = new JObject { ["destination_kingdom"] = "north" },
                ["some_future_field"] = new JObject { ["a"] = 1 },
            };
            edit?.Invoke(q);
            return q;
        }

        public static JObject Narrative(params JObject[] quests)
        {
            return new JObject
            {
                ["response_id"] = "resp_y1s2w3_abc",
                ["temporal_context"] = new JObject { ["macro"] = 1, ["meso"] = 2, ["week"] = 3 },
                ["quests"] = new JArray(quests),
                ["encounters"] = new JArray(),
                ["ambient"] = new JObject { ["gossip"] = new JArray("A storm rolled in."), ["barks"] = new JArray() },
                ["proposed_state"] = new JArray(new JObject { ["operation"] = "set_flag", ["key"] = "y1s2w3_content_received", ["value"] = "true" }),
                ["lore"] = new JArray(new JObject { ["lore_id"] = "l1", ["title"] = "T", ["content"] = "C", ["category"] = "history" }),
                ["world_clock"] = new JObject { ["mode"] = "rehearsal", ["currentMicro"] = "m1", ["currentEpoch"] = 2 },
            };
        }

        public static OvidRestClient Client(FakeHttp http, StaticTokenProvider tokens = null, string url = Base, string uid = "uid-1", OvidClientOptions options = null)
        {
            var api = FakeHttp.Client(http, tokens ?? new StaticTokenProvider("tok", "uid-1", () => "fresh"));
            return new OvidRestClient(api, url, "game", () => uid, options);
        }

        public static JObject Body(HttpRequest r)
        {
            return JObject.Parse(System.Text.Encoding.UTF8.GetString(r.Body));
        }
    }

    public class OvidQuestTests
    {
        [Fact]
        public void A_graph_quest_reads_its_nodes_dialogue_exits_and_rewards()
        {
            var q = OvidJson.ToObject<OvidQuest>(Ovid.GraphQuest());
            Assert.Equal("q-12", q.QuestId);
            Assert.True(q.IsGraph);
            Assert.False(q.IsInterstitial);
            Assert.Null(q.Stages);
            Assert.Equal("innkeeper", q.QuestGiver.Role);
            var offer = q.EntryNode;
            Assert.Equal("dialogue", offer.Type);
            Assert.Equal("ask", offer.StageType);
            Assert.Equal("fight", offer.Goto);
            Assert.Equal("letter", (string)offer.GiftItem["item_type"]);
            var tree = offer.Dialogue;
            Assert.Equal("d1", tree.RootNode);
            Assert.Equal(2, tree.Get("d1").Choices.Count);
            Assert.Equal("She sighs.", (string)tree.Get("d1").Choices[1].LorePayload);
            Assert.Equal(2, q.GetNode("fork").Exits.Count);
            Assert.Null(q.GetNode("fork").StageType);
            Assert.True(q.GetNode("end").IsEpilogue);
            Assert.Null(q.GetNode("nope"));
            Assert.Equal(new[] { "branch", "combat", "dialogue", "epilogue" }, q.AtomTypes().OrderBy(x => x));
            var rewards = q.RewardAmounts();
            Assert.Equal(40, rewards["scrap"]);
            Assert.Equal(8, rewards["ore"]);
            Assert.False(rewards.ContainsKey("note"));
            Assert.True(q.Extra.ContainsKey("some_future_field"));
        }

        [Fact]
        public void An_odd_field_is_skipped_without_losing_the_quest()
        {
            var problems = new List<string>();
            var q = OvidJson.ToObject<OvidQuest>(Ovid.GraphQuest(edit: j =>
            {
                j["stages"] = "not a list";
                j["quest_giver"] = 7;
                j["trigger"] = new JArray();
            }), problems);
            Assert.NotNull(q);
            Assert.Equal("q-12", q.QuestId);
            Assert.True(q.IsGraph);
            Assert.NotEmpty(problems);
        }

        [Fact]
        public void The_id_comes_from_the_server_only()
        {
            var fromPk = OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"PK\":\"QUEST#game#abc-1\",\"title\":\"t\"}"));
            Assert.True(fromPk.EnsureQuestId());
            Assert.Equal("abc-1", fromPk.QuestId);
            var fromSnake = OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"quest_id\":\"q-9\"}"));
            Assert.True(fromSnake.EnsureQuestId());
            Assert.Equal("q-9", fromSnake.QuestId);
            Assert.False(OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"title\":\"no id\"}")).EnsureQuestId());
        }

        [Fact]
        public void Nodes_as_an_array_and_stages_quests_are_read()
        {
            var q = OvidJson.ToObject<OvidQuest>(JObject.Parse(
                "{\"questId\":\"s1\",\"entry\":\"a\",\"nodes\":[{\"id\":\"a\",\"type\":\"epilogue\"},5]," +
                "\"stages\":[{\"stage_type\":\"ask\",\"stage_order\":1,\"dialogue_tree\":{\"root_node\":\"x\",\"nodes\":[]}},{\"stage_type\":\"encounter\",\"encounter_type\":\"combat\"}]}"));
            Assert.Equal("epilogue", q.EntryNode.Type);
            Assert.Equal(2, q.Stages.Count);
            Assert.Equal("combat", q.Stages[1].EncounterType);
            Assert.Empty(q.Stages[0].DialogueTree.Nodes);
        }

        [Theory]
        [InlineData("dialogue", "ask")]
        [InlineData("lore", "explore")]
        [InlineData("explore", "explore")]
        [InlineData("combat", "encounter")]
        [InlineData("gather", "encounter")]
        [InlineData("task", "encounter")]
        [InlineData("defend", "encounter")]
        [InlineData("epilogue", "return")]
        [InlineData("branch", null)]
        [InlineData("nonsense", null)]
        public void Atoms_report_the_servers_stage_words(string atom, string stage)
        {
            Assert.Equal(stage, QuestStages.ForAtom(atom));
        }

        [Fact]
        public void The_temporal_context_reads_both_tier_names()
        {
            var a = OvidJson.ToObject<TemporalContext>(JObject.Parse("{\"year\":2,\"season\":3,\"week\":5}"));
            Assert.Equal(2, a.Macro);
            Assert.Equal(3, a.Meso);
            var b = OvidJson.ToObject<TemporalContext>(JObject.Parse("{\"macro\":4,\"meso\":1,\"week\":0}"));
            Assert.Equal(4, b.Macro);
            var written = JObject.FromObject(new TemporalContext(1, 2, 3));
            Assert.Equal(new[] { "macro", "meso", "week" }, written.Properties().Select(p => p.Name));
        }
    }

    public class NarrativeValidatorTests
    {
        private static NarrativeResponse Response(params JObject[] quests)
        {
            return OvidJson.ToObject<NarrativeResponse>(Ovid.Narrative(quests));
        }

        [Fact]
        public void Good_quests_pass_and_bad_ones_are_dropped_with_a_reason()
        {
            var r = NarrativeValidator.Validate(Response(
                Ovid.GraphQuest("good"),
                Ovid.GraphQuest("other", "someone-else"),
                Ovid.GraphQuest("noid", edit: j => j.Remove("questId")),
                Ovid.GraphQuest("noentry", edit: j => j["entry"] = "missing"),
                Ovid.GraphQuest("empty", edit: j =>
                {
                    j.Remove("nodes");
                    j.Remove("entry");
                }),
                Ovid.GraphQuest("untyped", edit: j => j["nodes"]["fight"]["type"] = null)), new NarrativeValidationOptions { Product = "game" });
            Assert.Equal(new[] { "good" }, r.Quests.Select(q => q.QuestId));
            Assert.Equal(5, r.Rejected.Count);
            Assert.Contains("someone-else", r.Rejected[0].Reason);
            Assert.Contains("no quest id", r.Rejected[1].Reason);
            Assert.Contains("entry node", r.Rejected[2].Reason);
            Assert.Contains("nothing to play", r.Rejected[3].Reason);
            Assert.Contains("no atom type", r.Rejected[4].Reason);
            Assert.Single(r.Lore);
            Assert.Equal("rehearsal", r.WorldClock.Mode);
            Assert.Equal("A storm rolled in.", r.Ambient.Gossip.Single());
        }

        [Fact]
        public void A_game_that_lists_its_atoms_gets_only_quests_it_can_play()
        {
            var r = NarrativeValidator.Validate(Response(Ovid.GraphQuest("a")), new NarrativeValidationOptions
            {
                PlayableAtoms = new HashSet<string> { "dialogue", "epilogue", "combat" },
            });
            Assert.Empty(r.Quests);
            Assert.Contains("\"branch\"", r.Rejected.Single().Reason);

            var graphOnly = NarrativeValidator.Check(OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"questId\":\"s\",\"stages\":[{\"stage_type\":\"ask\"}]}")), new NarrativeValidationOptions { RequireGraph = true });
            Assert.Contains("graph only", graphOnly);
            Assert.Null(NarrativeValidator.Check(OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"questId\":\"s\",\"stages\":[{\"stage_type\":\"ask\"}]}"))));
        }

        [Fact]
        public void The_context_builder_reads_the_games_systems_at_build_time()
        {
            var active = new List<string> { "q-1" };
            var b = new NarrativeContextBuilder
            {
                Temporal = () => new TemporalContext(1, 2, 3),
                QuestLog = () => new QuestLog { Active = active, Completed = new List<string> { "q-0" } },
                Tags = () => new List<string> { "stealthy" },
                Level = () => 4,
                Settlement = () => "Haven",
            };
            active.Add("q-2");
            var r = b.Build(NarrativeRequestTypes.Daily);
            Assert.Equal("DAILY", r.RequestType);
            Assert.Equal(new[] { "q-1", "q-2" }, r.PlayerContext.QuestLog.Active);
            Assert.Equal(4, r.PlayerContext.Level);
            Assert.Equal("Haven", r.Settlement);
            Assert.Null(r.PlayerContext.Factions);
            var npc = b.BuildNpcOffers("npc-1", "place-1");
            Assert.Equal("npc-1", npc.Npc);
            Assert.Equal(3, npc.TemporalContext.Week);
            Assert.Throws<InvalidOperationException>(() => new NarrativeContextBuilder().Build());
        }
    }

    public class OvidRequestsTests
    {
        [Fact]
        public void Every_body_names_the_product_and_the_uid()
        {
            var bodies = new[]
            {
                OvidRequests.Narrative(new NarrativeRequest(), "game", "uid-1"),
                OvidRequests.NpcOffers(new NpcOffersRequest { Npc = "n" }, "game", "uid-1"),
                OvidRequests.QuestStart("q", "game", "uid-1"),
                OvidRequests.QuestStage(new StageReport("q", "ask"), "game", "uid-1"),
                OvidRequests.QuestResolution("q", "success", "game", "uid-1"),
                OvidRequests.EncounterResolution("e", "c", "game", "uid-1"),
                OvidRequests.LoreDiscovery(new LoreDiscovery { LoreId = "l", Context = "quest" }, "game", "uid-1"),
                OvidRequests.LoreEligible("game", "uid-1"),
                OvidRequests.Codex("game", "uid-1"),
                OvidRequests.Vote("q", "quest", 5, "game", "uid-1"),
                OvidRequests.StateReport(new JObject { ["site"] = "s1" }, "game", "uid-1"),
            };
            foreach (var b in bodies)
            {
                Assert.True(b.Ok, b.ToString());
                Assert.Equal("game", (string)b.Value["product"]);
                Assert.Equal("uid-1", (string)b.Value["player_id"]);
            }

            var world = OvidRequests.WorldCodex("game");
            Assert.Equal("game", (string)world.Value["product"]);
            Assert.Null(world.Value["player_id"]);
        }

        [Fact]
        public void The_narrative_body_is_the_contracts_shape()
        {
            var b = OvidRequests.Narrative(new NarrativeRequest
            {
                RequestType = "QUEST",
                TemporalContext = new TemporalContext(1, 2, 3),
                PlayerContext = new PlayerContext
                {
                    QuestLog = new QuestLog { Active = new List<string> { "q-12", "" }, Completed = new List<string> { "q-3" } },
                    Tags = new List<string> { "stealthy" },
                    Level = 4,
                    Factions = new List<string> { "the-trust" },
                },
                Settlement = "Haven",
            }, "game", "uid-1").Value;
            Assert.Equal("QUEST", (string)b["request_type"]);
            Assert.Equal(JObject.Parse("{\"macro\":1,\"meso\":2,\"week\":3}"), b["temporal_context"]);
            Assert.Equal(new[] { "q-12" }, b["player_context"]["quest_log"]["active"].ToObject<string[]>());
            Assert.Equal(4, (int)b["player_context"]["level"]);
            Assert.Equal("the-trust", (string)b["player_context"]["factions"][0]);
            Assert.Null(b["player_context"]["unlocked"]);
            Assert.Equal("Haven", (string)b["settlement"]);
            Assert.Null(b["force_refresh"]);
        }

        [Fact]
        public void Bad_values_are_refused_before_anything_is_sent()
        {
            void Refused<T>(PlaifulResult<T> r, string contains)
            {
                Assert.False(r.Ok);
                Assert.Equal(PlaifulErrorCode.BadRequest, r.Error.Code);
                Assert.Equal(OvidRequests.InvalidRequestCode, r.Error.ServerCode);
                Assert.Equal(0, r.Status);
                Assert.Contains(contains, r.Error.Message);
            }

            Refused(OvidRequests.Narrative(new NarrativeRequest { RequestType = "WHATEVER" }, "game", "u"), "request_type");
            Refused(OvidRequests.Narrative(new NarrativeRequest { TemporalContext = new TemporalContext(-1, 0, 0) }, "game", "u"), "temporal_context");
            Refused(OvidRequests.Narrative(new NarrativeRequest { TemporalContext = null }, "game", "u"), "temporal_context");
            Refused(OvidRequests.NpcOffers(new NpcOffersRequest(), "game", "u"), "npc");
            Refused(OvidRequests.QuestStart("", "game", "u"), "quest_id");
            Refused(OvidRequests.QuestStage(new StageReport("q", "combat"), "game", "u"), "stage words");
            Refused(OvidRequests.QuestStage(new StageReport("q", "ask", -1), "game", "u"), "stage_index");
            Refused(OvidRequests.QuestResolution("q", "won", "game", "u"), "success, fail or abandoned");
            Refused(OvidRequests.EncounterResolution("e", "", "game", "u"), "choice");
            Refused(OvidRequests.LoreDiscovery(new LoreDiscovery { Context = "quest" }, "game", "u"), "lore_id");
            Refused(OvidRequests.LoreDiscovery(new LoreDiscovery { LoreId = "l", Context = "tavern" }, "game", "u"), "context");
            Refused(OvidRequests.LoreDiscovery(new LoreDiscovery { LoreId = "l", Context = "npc" }, "game", "u"), "npc");
            Refused(OvidRequests.Vote("q", "quest", 6, "game", "u"), "1 to 5");
            Refused(OvidRequests.Vote("q", "quest", 0, "game", "u"), "1 to 5");
            Refused(OvidRequests.LoreEligible("game", "u", limit: 0), "limit");
            Refused(OvidRequests.StateReport(new JObject(), "game", "u"), "report");

            var nobody = OvidRequests.QuestStart("q", "game", null);
            Assert.Equal(PlaifulErrorCode.Unauthorized, nobody.Error.Code);
            var noProduct = OvidRequests.Codex("", "u");
            Assert.Equal(PlaifulErrorCode.NotConfigured, noProduct.Error.Code);
            Assert.Throws<ArgumentNullException>(() => OvidRequests.Narrative(null, "game", "u"));
        }

        [Fact]
        public void Writes_carry_their_fields()
        {
            var stage = OvidRequests.QuestStage(new StageReport("q", "encounter", 2, true), "game", "u").Value;
            Assert.Equal("encounter", (string)stage["stage_type"]);
            Assert.Equal(2, (int)stage["stage_index"]);
            Assert.True((bool)stage["objective_satisfied"]);
            var res = OvidRequests.QuestResolution("q", "fail", "game", "u", new[] { "spared", "" }, 1234).Value;
            Assert.Equal(new[] { "spared" }, res["key_choices"].ToObject<string[]>());
            Assert.Equal(1234, (long)res["completion_time_ms"]);
            var lore = OvidRequests.LoreDiscovery(new LoreDiscovery { LoreId = "s1", Context = "npc", Npc = "npc-1", LoreSetId = "set", SnippetIndex = 2 }, "game", "u").Value;
            Assert.Equal("npc-1", (string)lore["npc"]);
            Assert.Equal(2, (int)lore["snippetIndex"]);
            var start = OvidRequests.QuestStart("q", "game", "u", new JObject { ["title"] = "T", ["player_id"] = "someone-else", ["product"] = "other" }).Value;
            Assert.Equal("T", (string)start["title"]);
            Assert.Equal("u", (string)start["player_id"]);
            Assert.Equal("game", (string)start["product"]);
            Assert.Equal("?limit=500&location_type=SETTLEMENT", OvidRequests.MapQuery("SETTLEMENT", 500));
            Assert.Equal("?limit=1", OvidRequests.MapQuery(null, 0));
        }
    }

    public class OvidRestClientTests
    {
        public OvidRestClientTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        [Fact]
        public async Task Narrative_posts_the_body_with_the_token_and_validates_the_reply()
        {
            var http = new FakeHttp(FakeHttp.Json(200, Ovid.Narrative(Ovid.GraphQuest("q-1"), Ovid.GraphQuest("q-x", "other")).ToString()));
            var client = Ovid.Client(http);
            var r = await client.GetNarrativeAsync(new NarrativeRequest { TemporalContext = new TemporalContext(1, 2, 3) });
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("q-1", r.Value.Quests.Single().QuestId);
            Assert.Equal("q-x", r.Value.Rejected.Single().Quest.QuestId);
            var req = http.Requests.Single();
            Assert.Equal("POST", req.Method);
            Assert.Equal(Ovid.Base + "/v1/narrative", req.Url);
            Assert.Equal("Bearer tok", req.Headers["Authorization"]);
            Assert.Equal(30, req.TimeoutSeconds);
            var body = Ovid.Body(req);
            Assert.Equal("uid-1", (string)body["player_id"]);
            Assert.Equal("game", (string)body["product"]);
        }

        [Fact]
        public async Task A_bare_403_refreshes_the_token_and_retries_once()
        {
            var tokens = new StaticTokenProvider("old", "uid-1", () => "new");
            var http = new FakeHttp(FakeHttp.Json(403, "{\"message\":\"Forbidden\"}"), FakeHttp.Json(200, "{\"status\":\"ok\",\"eventId\":\"e1\",\"questId\":\"q\"}"));
            var r = await Ovid.Client(http, tokens).StartQuestAsync("q");
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("e1", r.Value.EventId);
            Assert.Equal(1, tokens.RefreshCount);
            Assert.Equal(new[] { "Bearer old", "Bearer new" }, http.Requests.Select(x => x.Headers["Authorization"]));
        }

        [Fact]
        public async Task A_403_with_a_code_is_reported_at_once()
        {
            var tokens = new StaticTokenProvider("old", "uid-1", () => "new");
            var http = new FakeHttp(FakeHttp.Json(403, "{\"error\":\"player_mismatch\"}"));
            var r = await Ovid.Client(http, tokens).ResolveQuestAsync("q", QuestResults.Success);
            Assert.Equal(PlaifulErrorCode.Forbidden, r.Error.Code);
            Assert.Equal("player_mismatch", r.Error.ServerCode);
            Assert.Equal(0, tokens.RefreshCount);
            Assert.Single(http.Requests);
        }

        [Fact]
        public async Task Reads_retry_a_503_and_writes_never_retry()
        {
            var http = new FakeHttp(FakeHttp.Json(503, "{\"error\":\"quests_unavailable\"}"), FakeHttp.Json(200, Ovid.Narrative().ToString()));
            var read = await Ovid.Client(http).GetNarrativeAsync(new NarrativeRequest());
            Assert.True(read.Ok, read.ToString());
            Assert.Equal(2, http.Requests.Count);

            var writes = new FakeHttp(FakeHttp.Json(500, "{}"));
            var write = await Ovid.Client(writes).ReportStageAsync(new StageReport("q", QuestStages.Arrival));
            Assert.Equal(PlaifulErrorCode.Server, write.Error.Code);
            Assert.Single(writes.Requests);
        }

        [Fact]
        public async Task Without_an_ovid_url_or_a_player_nothing_is_sent()
        {
            var http = new FakeHttp();
            var none = await Ovid.Client(http, url: "(not deployed in this environment)").GetCodexAsync();
            Assert.Equal(PlaifulErrorCode.NotConfigured, none.Error.Code);
            var nobody = await Ovid.Client(http, uid: null).GetPlayerAsync();
            Assert.Equal(PlaifulErrorCode.Unauthorized, nobody.Error.Code);
            var bad = await Ovid.Client(http).VoteAsync("q", "quest", 9);
            Assert.Equal(PlaifulErrorCode.BadRequest, bad.Error.Code);
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task The_session_reads_use_the_uid_and_the_map_query()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"success\":true,\"player_id\":\"uid 1\",\"profile\":{\"player_archetype\":\"explorer\"}}"),
                FakeHttp.Json(200, "{\"success\":true,\"locations\":[{\"source_uuid\":\"s1\",\"name\":\"Haven\",\"location_type\":\"SETTLEMENT\",\"position\":{\"x\":1,\"y\":2},\"merchants\":{\"tavern\":{\"uuid\":\"n1\"}}}],\"count\":1}"),
                FakeHttp.Json(200, "{\"missions\":[]}"));
            var client = Ovid.Client(http, uid: "uid 1");
            var player = await client.GetPlayerAsync();
            Assert.Equal("explorer", (string)player.Value.Profile["player_archetype"]);
            Assert.Equal(Ovid.Base + "/ovid/player/uid%201", http.Requests[0].Url);
            var map = await client.GetMapAsync("SETTLEMENT");
            Assert.Equal("Haven", map.Value.Locations.Single().Name);
            Assert.Equal(Ovid.Base + "/game/ovid/map?limit=500&location_type=SETTLEMENT", http.Requests[1].Url);
            var pub = await client.GetPublicAsync("missions");
            Assert.True(pub.Ok);
            Assert.Equal(Ovid.Base + "/ovid/public/missions?product=game", http.Requests[2].Url);
            Assert.False(http.Requests[2].Headers.ContainsKey("Authorization"));
            await Assert.ThrowsAsync<ArgumentException>(() => client.GetPublicAsync("secrets"));
        }

        [Fact]
        public async Task Lore_routes_read_their_shapes()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"entries\":[{\"loreSetId\":\"s\",\"snippetIndex\":1,\"snippetId\":\"s#1\",\"title\":\"T\",\"narrative\":\"N\",\"discoveredAt\":\"2026\"}]}"),
                FakeHttp.Json(200, "{\"snippets\":[],\"revealedSets\":[{\"loreSetId\":\"s\"}]}"),
                FakeHttp.Json(200, "{\"enabled\":true,\"owner\":\"client\",\"snippets\":[{\"snippetId\":\"a\"}],\"eligibleCount\":5}"),
                FakeHttp.Json(200, "{\"npc\":\"n1\",\"role\":\"innkeeper\",\"location\":null,\"quests\":[" + Ovid.GraphQuest("q-n") + "],\"lore\":{\"known\":[],\"reveals\":[{\"snippetId\":\"r\"}]},\"shop\":\"inn\"}"));
            var client = Ovid.Client(http);
            Assert.Equal("s#1", (await client.GetCodexAsync()).Value.Entries.Single().SnippetId);
            var world = await client.GetWorldCodexAsync();
            Assert.Single(world.Value.RevealedSets);
            Assert.Null(Ovid.Body(http.Requests[1])["player_id"]);
            var eligible = await client.GetEligibleLoreAsync(limit: 3);
            Assert.Equal(5, eligible.Value.EligibleCount);
            Assert.Equal(3, (int)Ovid.Body(http.Requests[2])["limit"]);
            var offers = await client.GetNpcOffersAsync(new NpcOffersRequest { Npc = "n1" });
            Assert.Equal("inn", offers.Value.Shop);
            Assert.Equal("q-n", offers.Value.Quests.Single().QuestId);
            Assert.Equal("r", offers.Value.Lore.Reveals.Single().SnippetId);
        }

        [Fact]
        public async Task A_reply_that_isnt_json_is_invalid_response()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "<html>"));
            var r = await Ovid.Client(http).GetCodexAsync();
            Assert.Equal(PlaifulErrorCode.InvalidResponse, r.Error.Code);
        }

        [Fact]
        public async Task Telemetry_hears_requests_without_the_player()
        {
            var t = new RecordingTelemetry();
            var http = new FakeHttp(FakeHttp.Json(200, Ovid.Narrative(Ovid.GraphQuest()).ToString()), FakeHttp.Json(400, "{\"error\":\"Invalid request\"}"));
            var client = Ovid.Client(http, options: new OvidClientOptions { Telemetry = t });
            await client.GetNarrativeAsync(new NarrativeRequest());
            await client.GetNarrativeAsync(new NarrativeRequest());
            Assert.Equal(new[] { "ovid_request_sent", "ovid_response_received", "ovid_request_sent", "error:ovid_request_failed" }, t.Events);
            Assert.DoesNotContain(t.Props, p => p.ContainsKey("player_id"));
        }

        private sealed class RecordingTelemetry : INarrativeTelemetry
        {
            public List<string> Events { get; } = new List<string>();

            public List<IDictionary<string, object>> Props { get; } = new List<IDictionary<string, object>>();

            public void Track(string eventName, IDictionary<string, object> properties)
            {
                Events.Add(eventName);
                Props.Add(properties);
            }

            public void TrackError(string errorType, string message, IDictionary<string, object> context)
            {
                Events.Add("error:" + errorType);
                Props.Add(context);
            }
        }
    }
}
