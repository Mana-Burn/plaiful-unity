using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    /// <summary>0.7.0 (PLAI-245): Raw quests, the tolerance rules, exact rejections, the map cache, resets and SendAsync.</summary>
    public class OvidToleranceTests
    {
        private static readonly string[] OnlyInExtra =
        {
            "summary", "quest_intro", "questgiver_brief", "quest_outro", "dungeon_outro", "arrival_narrative", "shop_type",
            "questgiver_full", "journal", "journal_entries", "dialogue_trees", "archetype_references", "destination",
            "villains", "objectives",
        };

        private static JObject Rich()
        {
            return Ovid.GraphQuest("rich", edit: q =>
            {
                q["quest_context"] = "side_quest";
                q["quest_giver"] = "npc-uuid-7";
                q["objective"] = new JObject { ["type"] = "kill", ["target"] = "wolf-uuid", ["count"] = 3, ["monster_type"] = "beast" };
                q["summary"] = "Bring the letter.";
                q["quest_intro"] = "Intro";
                q["questgiver_brief"] = "Brief";
                q["quest_outro"] = "Outro";
                q["dungeon_outro"] = "Dungeon outro";
                q["arrival_narrative"] = "You arrive.";
                q["shop_type"] = "TAVERN";
                q["questgiver_full"] = new JObject { ["greeting"] = "Hi", ["hook"] = "H", ["plea"] = "P", ["reward_hint"] = "R" };
                q["journal"] = new JObject { ["journal_entry"] = "E", ["journal_success"] = "S", ["journal_failure"] = "F" };
                q["journal_entries"] = new JArray("one", "two");
                q["dialogue_trees"] = new JArray(new JObject { ["dialogue_id"] = "d", ["stage_ref"] = 0, ["dialogue_tree"] = new JObject() });
                q["archetype_references"] = new JObject { ["quest_giver"] = "a", ["destination"] = "b", ["villain"] = "c", ["enemy"] = "d" };
                q["destination"] = "ruin-uuid-3";
                q["villains"] = new JArray(new JObject
                {
                    ["name"] = "Vex", ["archetype_uuid"] = "v1", ["archetype_table"] = "monsters", ["monster_type"] = "lich",
                    ["creature_type"] = "undead", ["intro_monologue"] = "I", ["defeat_monologue"] = "D",
                    ["encounter_narrative"] = new JObject { ["intro"] = "i", ["resolve_success"] = "s", ["resolve_failure"] = "f" },
                });
                q["objectives"] = new JArray(new JObject { ["type"] = "kill" });
                q["nodes"]["fight"]["check"] = "strength";
            });
        }

        [Fact]
        public void Every_field_the_game_reads_from_extra_survives_and_raw_is_the_quest_as_sent()
        {
            var source = Rich();
            var q = OvidJson.ToObject<OvidQuest>(source);
            foreach (var field in OnlyInExtra) Assert.True(q.Extra.ContainsKey(field), field + " is missing from Extra");
            Assert.True(JToken.DeepEquals(source, q.Raw));
            Assert.Equal("side_quest", (string)q.Raw["quest_context"]);
            Assert.Equal("standard", q.QuestContext);
            Assert.Equal("Bring the letter.", q.Summary);
            Assert.Equal("Vex", (string)q.Extra["villains"][0]["name"]);
            Assert.Equal("strength", (string)q.GetNode("fight").Raw["check"]);
        }

        [Fact]
        public void A_bare_string_archetype_reference_is_its_uuid()
        {
            var q = OvidJson.ToObject<OvidQuest>(Rich());
            Assert.Equal("npc-uuid-7", q.QuestGiver.ArchetypeUuid);
            Assert.Equal("ruin-uuid-3", q.Destination.ArchetypeUuid);
            Assert.Equal("wolf-uuid", q.ObjectiveTarget.ArchetypeUuid);
            Assert.Equal("npc-uuid-7", (string)q.Raw["quest_giver"]);

            var full = OvidJson.ToObject<OvidQuest>(Ovid.GraphQuest(edit: j => j["quest_giver"]["monster_type"] = "wolf"));
            Assert.Equal("npc-1", full.QuestGiver.ArchetypeUuid);
            Assert.Equal("wolf", full.QuestGiver.MonsterType);
            Assert.Null(OvidJson.ToObject<OvidQuest>(Ovid.GraphQuest(edit: j => j["quest_giver"] = 7)).QuestGiver);
        }

        [Theory]
        [InlineData("main_quest", "standard")]
        [InlineData("SIDE_QUEST", "standard")]
        [InlineData("bounty", "standard")]
        [InlineData("exploration", "standard")]
        [InlineData("daily_quest", "standard")]
        [InlineData("interstitial", "interstitial")]
        [InlineData("recovery", "recovery")]
        [InlineData(null, null)]
        public void Legacy_quest_contexts_read_as_standard(string sent, string read)
        {
            Assert.Equal(read, QuestContexts.Normalize(sent));
        }

        [Fact]
        public void The_id_falls_back_to_sk_but_never_to_a_chain_key()
        {
            var sk = OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"SK\":\"q-sk\",\"title\":\"t\"}"));
            Assert.Equal("q-sk", sk.QuestId);
            var prefixed = OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"SK\":\"QUEST#game#q-7\"}"));
            Assert.Equal("q-7", prefixed.QuestId);
            var chain = OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"SK\":\"CHAIN#main\"}"));
            Assert.False(chain.EnsureQuestId());
            var order = OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"quest_id\":\"a\",\"PK\":\"QUEST#game#b\",\"SK\":\"c\"}"));
            Assert.Equal("a", order.QuestId);
        }

        [Fact]
        public void One_bad_quest_in_a_list_costs_only_itself_and_is_rejected_by_name()
        {
            var narrative = Ovid.Narrative(Ovid.GraphQuest("good"));
            ((JArray)narrative["quests"]).Add("not a quest");
            ((JArray)narrative["quests"]).Add(42);
            ((JArray)narrative["quests"]).Add(Ovid.GraphQuest("also-good", edit: j => j["stages"] = "broken"));
            var r = NarrativeValidator.Validate(OvidJson.ToObject<NarrativeResponse>(narrative), new NarrativeValidationOptions { Product = "game" });
            Assert.Equal(new[] { "good", "also-good" }, r.Quests.Select(q => q.QuestId));
            Assert.Equal(2, r.Rejected.Count);
            Assert.All(r.Rejected, x => Assert.Equal(QuestRejections.NotAnObject, x.Code));
            Assert.Contains("string", r.Rejected[0].Reason);
            Assert.Contains("integer", r.Rejected[1].Reason);
            Assert.All(r.Quests, q => Assert.NotNull(q.Raw));
        }

        [Fact]
        public void A_broken_graph_is_rejected_saying_exactly_why()
        {
            var r = NarrativeValidator.Validate(OvidJson.ToObject<NarrativeResponse>(Ovid.Narrative(
                Ovid.GraphQuest("dangling", edit: j => j["entry"] = "start"),
                Ovid.GraphQuest("noentry", edit: j => j.Remove("entry")),
                Ovid.GraphQuest("untyped", edit: j => j["nodes"]["fork"]["type"] = 3),
                Ovid.GraphQuest("unreadable", edit: j => j["nodes"]["fight"] = "combat"),
                Ovid.GraphQuest("noid", edit: j => j.Remove("questId")))));
            var why = r.Rejected.ToDictionary(x => x.Quest.QuestId ?? x.Quest.Title, x => x);
            Assert.Equal(QuestRejections.EntryMissing, why["dangling"].Code);
            Assert.Contains("\"start\" isn't in the graph (its nodes: offer, fight, fork, end)", why["dangling"].Reason);
            Assert.Equal(QuestRejections.NoEntry, why["noentry"].Code);
            Assert.Contains("\"entry\" is missing", why["noentry"].Reason);
            Assert.Equal(QuestRejections.UntypedNode, why["untyped"].Code);
            Assert.Contains("node \"fork\" has no atom type (\"type\" is a JSON integer)", why["untyped"].Reason);
            Assert.Equal(QuestRejections.UnreadableNode, why["unreadable"].Code);
            Assert.Contains("node \"fight\" is a JSON string, not an object", why["unreadable"].Reason);
            Assert.Equal(QuestRejections.NoQuestId, why["The lost courier"].Code);
            Assert.NotNull(why["unreadable"].Raw);
            Assert.Contains("[unreadable_node]", why["unreadable"].ToString());
        }

        [Fact]
        public void A_push_carries_its_raw_encounter()
        {
            var frame = new JObject
            {
                ["type"] = "encounter_push",
                ["pushId"] = "p1",
                ["encounter"] = Ovid.GraphQuest("enc-1", edit: j =>
                {
                    j["quest_context"] = "interstitial";
                    j["quest_giver"] = "npc-9";
                }),
            };
            var push = Assert.IsType<EncounterPush>(LiveMessageRouter.Parse(frame));
            Assert.Equal("enc-1", push.Encounter.QuestId);
            Assert.Equal("npc-9", (string)push.Encounter.Raw["quest_giver"]);
            Assert.Equal("npc-9", push.Encounter.QuestGiver.ArchetypeUuid);
        }

        [Fact]
        public void Map_places_type_the_fields_games_read_and_keep_the_rest()
        {
            var map = OvidJson.ToObject<OvidMap>(JObject.Parse(
                "{\"locations\":[{\"source_uuid\":\"s1\",\"name\":\"Haven\",\"position\":{\"x\":\"10.5\",\"y\":4},\"shops\":{\"1\":{\"type\":\"TAVERN\"}}," +
                "\"needs_curation\":true,\"dungeon_type\":\"crypt\",\"ruin_type\":\"tower\",\"population\":300}]}"));
            var p = map.Locations.Single();
            Assert.Equal("TAVERN", (string)p.Shops["1"]["type"]);
            Assert.True(p.NeedsCuration);
            Assert.Equal("crypt", p.DungeonType);
            Assert.Equal("tower", p.RuinType);
            Assert.True(p.TryGetPosition(out var x, out var y));
            Assert.Equal(10.5, x);
            Assert.Equal(4, y);
            Assert.Equal(300, (int)p.Extra["population"]);
        }
    }

    public class OvidRoutesTests : IDisposable
    {
        private readonly TempCache _cache = new TempCache();

        public void Dispose()
        {
            _cache.Dispose();
        }

        private OvidRestClient Client(FakeHttp http, string uid = "uid-1")
        {
            var api = FakeHttp.Client(http, new StaticTokenProvider("tok", uid, () => "fresh"), RetryPolicy.None);
            return new OvidRestClient(api, Ovid.Base, "game", () => uid, new OvidClientOptions
            {
                ReadRetry = new RetryPolicy { MaxRetries = 1, RetryWrites = true },
                MapCache = _cache.Options(),
            }, _cache.Disk);
        }

        private const string MapReply = "{\"success\":true,\"count\":1,\"locations\":[{\"source_uuid\":\"s1\",\"name\":\"Haven\",\"location_type\":\"SETTLEMENT\",\"position\":{\"x\":1,\"y\":2}}]}";

        [Fact]
        public async Task The_map_is_kept_per_type_revalidated_and_served_offline()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, MapReply, ("ETag", "W/\"abc\"")),
                FakeHttp.Json(304, null, ("ETag", "W/\"abc\"")),
                HttpResponse.Failed("offline"),
                HttpResponse.Failed("offline"));
            var client = Client(http);
            Assert.False(client.TryGetCachedMap("SETTLEMENT", out _));
            var first = await client.GetMapAsync("SETTLEMENT");
            Assert.Equal("Haven", first.Value.Locations.Single().Name);
            Assert.Equal(CacheSource.Network, first.Cache.Source);
            Assert.Equal("abc", first.Cache.Version);

            var second = await client.GetMapAsync("SETTLEMENT");
            Assert.Equal("W/\"abc\"", http.Requests[1].Headers["If-None-Match"]);
            Assert.Equal(Ovid.Base + "/game/ovid/map?limit=500&location_type=SETTLEMENT", http.Requests[1].Url);
            Assert.Equal(CacheSource.Revalidated, second.Cache.Source);

            var offline = await client.GetMapAsync("SETTLEMENT");
            Assert.True(offline.Ok);
            Assert.True(offline.Cache.IsStale);
            Assert.Equal("Haven", offline.Value.Locations.Single().Name);

            Assert.True(client.TryGetCachedMap("SETTLEMENT", out var kept));
            Assert.Equal("s1", kept.Locations.Single().SourceUuid);
            Assert.False(client.TryGetCachedMap("RUIN", out _));
        }

        [Fact]
        public async Task A_map_reply_of_the_wrong_shape_is_not_kept()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "[1,2]", ("ETag", "W/\"x\"")));
            var r = await Client(http).GetMapAsync("RUIN");
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.InvalidResponse, r.Error.Code);
        }

        [Fact]
        public async Task Resets_send_the_product_and_the_uid_and_are_never_retried()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"success\":true,\"series_id\":\"s-1\",\"activities_deleted\":3}"),
                FakeHttp.Json(200, "{\"success\":true,\"player_id\":\"uid-1\",\"journal_cleared\":true}"),
                FakeHttp.Json(503, "{\"error\":\"busy\"}"));
            var client = Client(http);
            var series = await client.ResetSeriesAsync("s-1");
            Assert.Equal(3, (int)series.Value["activities_deleted"]);
            Assert.Equal(Ovid.Base + "/v1/reset-series", http.Requests[0].Url);
            Assert.Equal(JObject.Parse("{\"product\":\"game\",\"player_id\":\"uid-1\",\"series_id\":\"s-1\"}"), Ovid.Body(http.Requests[0]));

            var progress = await client.ResetProgressAsync();
            Assert.True((bool)progress.Value["journal_cleared"]);
            Assert.Equal(Ovid.Base + "/v1/reset-progress", http.Requests[1].Url);
            Assert.Equal(JObject.Parse("{\"product\":\"game\",\"player_id\":\"uid-1\"}"), Ovid.Body(http.Requests[1]));

            var delivery = await client.ResetDeliveryAsync();
            Assert.False(delivery.Ok);
            Assert.Equal(PlaifulErrorCode.Server, delivery.Error.Code);
            Assert.Equal(3, http.Requests.Count);
            Assert.Equal(Ovid.Base + "/v1/reset-delivery", http.Requests[2].Url);

            var noSeries = await client.ResetSeriesAsync("");
            Assert.Equal(PlaifulErrorCode.BadRequest, noSeries.Error.Code);
            var nobody = await Client(new FakeHttp(), uid: null).ResetProgressAsync();
            Assert.Equal(PlaifulErrorCode.Unauthorized, nobody.Error.Code);
        }

        [Fact]
        public async Task The_quest_pool_is_a_quest_request_to_narrative()
        {
            var http = new FakeHttp(FakeHttp.Json(200, Ovid.Narrative(Ovid.GraphQuest("p1"), Ovid.GraphQuest("bad", edit: j => j["entry"] = "x")).ToString()));
            var pool = await Client(http).GetQuestPoolAsync(new NarrativeRequest
            {
                RequestType = NarrativeRequestTypes.Daily,
                TemporalContext = new TemporalContext(1, 2, 0),
                Settlement = "Haven",
                ForceRefresh = true,
            });
            Assert.Equal(new[] { "p1" }, pool.Value.Select(q => q.QuestId));
            Assert.NotNull(pool.Value[0].Raw);
            var body = Ovid.Body(http.Requests[0]);
            Assert.Equal(Ovid.Base + "/v1/narrative", http.Requests[0].Url);
            Assert.Equal("QUEST", (string)body["request_type"]);
            Assert.Equal("Haven", (string)body["settlement"]);
            Assert.True((bool)body["force_refresh"]);
        }

        [Fact]
        public async Task SendAsync_adds_the_identity_and_follows_the_retry_rules()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"ok\":1}"),
                FakeHttp.Json(503, "{}"),
                FakeHttp.Json(200, "[1]"),
                FakeHttp.Json(503, "{}"),
                FakeHttp.Json(403, "{\"message\":\"Forbidden\"}"),
                FakeHttp.Json(200, "{}"));
            var client = Client(http);
            var posted = await client.SendAsync("post", "v1/my-route", new JObject { ["x"] = 1, ["product"] = "other", ["player_id"] = "someone" });
            Assert.Equal(1, (int)posted.Value["ok"]);
            Assert.Equal("POST", http.Requests[0].Method);
            Assert.Equal(Ovid.Base + "/v1/my-route", http.Requests[0].Url);
            Assert.Equal(JObject.Parse("{\"x\":1,\"product\":\"game\",\"player_id\":\"uid-1\"}"), Ovid.Body(http.Requests[0]));
            Assert.Equal("Bearer tok", http.Requests[0].Headers["Authorization"]);

            var got = await client.SendAsync("GET", "/v1/things?kind=a");
            Assert.True(got.Ok);
            Assert.Equal(Ovid.Base + "/v1/things?kind=a&product=game", http.Requests[1].Url);
            Assert.Equal(3, http.Requests.Count);

            var write = await client.SendAsync("PUT", "/v1/thing");
            Assert.Equal(PlaifulErrorCode.Server, write.Error.Code);
            Assert.Equal(4, http.Requests.Count);

            var refreshed = await client.SendAsync("GET", "/v1/x?product=game");
            Assert.True(refreshed.Ok);
            Assert.Equal(Ovid.Base + "/v1/x?product=game", http.Requests[5].Url);
            Assert.Equal("Bearer fresh", http.Requests[5].Headers["Authorization"]);
        }

        [Theory]
        [InlineData("https://evil.example.com/v1/x")]
        [InlineData("//evil.example.com/v1/x")]
        [InlineData("/v1/../admin")]
        [InlineData("/v1/%2e%2e/admin")]
        [InlineData("/v1/%2Fadmin")]
        [InlineData("/v1\\admin")]
        [InlineData("/v1/x#frag")]
        [InlineData("/v1/a b")]
        [InlineData("")]
        public async Task SendAsync_refuses_a_path_that_leaves_ovid(string path)
        {
            var http = new FakeHttp();
            await Assert.ThrowsAsync<ArgumentException>(() => Client(http).SendAsync("GET", path));
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task SendAsync_refuses_other_methods_and_a_body_on_a_read()
        {
            var client = Client(new FakeHttp());
            await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync("HEAD", "/v1/x"));
            await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync("GET", "/v1/x", new JObject()));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.SendAsync("GET", null));
        }
    }
}
