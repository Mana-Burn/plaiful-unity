using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    internal static class Ob
    {
        public static OnboardingStep Step(string json)
        {
            return OnboardingStep.FromJson(JObject.Parse(json.Replace('\'', '"')));
        }

        /// <summary>A small built-in tree: intro (serial) > [move, attack]; shop (independent root).</summary>
        public static List<OnboardingStep> BuiltIn()
        {
            return new List<OnboardingStep>
            {
                Step("{'step_id':'intro','display_name':'Intro','intent':'Teach','serial_children':true,'children':['move','attack'],'analytics_step_number':1," +
                     "'trigger':{'mode':'Immediate','cooldown_seconds':5,'conditions':[{'type':'PlayerLevel','comparison':'LessThan','numeric_value':2}]}," +
                     "'actions':[{'type':'Popup','dialogue_text':'Welcome!','blocks_input':true}]}"),
                Step("{'step_id':'move','display_name':'Move','intent':'Teach','parent_step_id':'intro','analytics_step_number':2,'actions':[{'type':'Arrow','target_element_tag':'joystick'}]}"),
                Step("{'step_id':'attack','display_name':'Attack','intent':'Prod','parent_step_id':'intro','analytics_step_number':3,'voice_line':'vo/attack'}"),
                Step("{'step_id':'shop','display_name':'Shop','intent':'Teach','independent_root':true,'enabled':false}"),
            };
        }

        public static OnboardingConfig Config(string stepsJson, string cohortJson = null, long version = 7)
        {
            var body = "{'product':'game','environment':'dev','version':" + version + ",'updated_at':'2026-12-27T10:00:00Z','steps':" + stepsJson +
                       (cohortJson != null ? ",'cohort':" + cohortJson : string.Empty) + "}";
            var c = OnboardingConfig.Parse(JObject.Parse(body.Replace('\'', '"')), out var error);
            Assert.True(c != null, error);
            c.Source = OnboardingSource.Network;
            return c;
        }

        public static OnboardingManifest Merge(OnboardingConfig config, OnboardingMergeOptions options = null)
        {
            options = options ?? new OnboardingMergeOptions();
            options.LogWarnings = false;
            return OnboardingMerger.Merge(BuiltIn(), config, options);
        }

        /// <summary>A request body as sent (dates left as text).</summary>
        public static JObject Body(HttpRequest request)
        {
            using (var text = new System.IO.StringReader(Encoding.UTF8.GetString(request.Body)))
            using (var reader = new Newtonsoft.Json.JsonTextReader(text) { DateParseHandling = Newtonsoft.Json.DateParseHandling.None })
            {
                return JObject.Load(reader);
            }
        }

        public static string[] Ids(IEnumerable<OnboardingStep> steps)
        {
            return steps.Select(s => s.StepId).ToArray();
        }
    }

    public class OnboardingMergerTests
    {
        [Fact]
        public void Built_in_only_keeps_the_builds_tree_in_order()
        {
            var m = Ob.Merge(null);
            Assert.Equal(new[] { "intro", "shop" }, Ob.Ids(m.Roots));
            Assert.Equal(new[] { "intro", "move", "attack", "shop" }, Ob.Ids(m.Steps));
            Assert.Equal(new[] { "move", "attack" }, Ob.Ids(m.ChildrenOf("intro")));
            Assert.Equal("intro", m.Get("attack").ParentStepId);
            Assert.Equal(OnboardingSource.BuiltInOnly, m.Source);
            Assert.Equal(0, m.Version);
            Assert.Empty(m.Warnings);
            Assert.Equal(OnboardingStepOrigin.BuiltIn, m.OriginOf("intro"));
            Assert.False(m.IsActive("shop"));
        }

        [Fact]
        public void A_partial_row_changes_only_its_fields_and_empty_lists_or_text_never_clear()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'intro','origin':'override','display_name':'','children':[],'actions':[]," +
                                       "'trigger':{'cooldown_seconds':30,'conditions':[]},'analytics_step_number':10,'note':'',}]"));
            var intro = m.Get("intro");
            Assert.Equal("Intro", intro.DisplayName);
            Assert.Equal(new[] { "move", "attack" }, intro.Children.ToArray());
            Assert.Single(intro.Actions);
            Assert.Equal("Welcome!", intro.Actions[0].GetString("dialogue_text"));
            Assert.True(intro.Actions[0].GetBool("blocks_input"));
            Assert.Equal(30, intro.Trigger.CooldownSeconds);
            Assert.Equal("Immediate", intro.Trigger.Mode);
            Assert.Single(intro.Trigger.Conditions);
            Assert.Equal(10, intro.AnalyticsStepNumber);
            Assert.True(intro.SerialChildren);
            Assert.False(intro.Extra.ContainsKey("note"));
            Assert.Equal(OnboardingStepOrigin.Changed, m.OriginOf("intro"));
            Assert.Equal(OnboardingStepOrigin.BuiltIn, m.OriginOf("move"));
            Assert.Null(intro.Origin);
        }

        [Fact]
        public void Lists_a_row_has_replace_the_built_in_ones_whole()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'intro','actions':[{'type':'Toast','toast_text':'Hi'},{'type':'Popup','dialogue_text':'Two'}]," +
                                       "'trigger':{'conditions':[{'type':'StepCompleted','string_value':'shop','invert':true}]}}]"));
            var intro = m.Get("intro");
            Assert.Equal(new[] { "Toast", "Popup" }, intro.Actions.Select(a => a.Type).ToArray());
            Assert.Equal("Hi", intro.Actions[0].GetString("toast_text"));
            Assert.False(intro.Actions[0].Has("dialogue_text"));
            var c = Assert.Single(intro.Trigger.Conditions);
            Assert.Equal("StepCompleted", c.Type);
            Assert.True(c.Invert);
            Assert.Null(c.NumericValue);
        }

        [Fact]
        public void Clear_names_what_to_clear_before_the_rows_own_fields_apply()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'intro','clear':['actions','trigger.conditions','display_name','trigger.cooldown_seconds','analytics_step_number']}," +
                                       "{'step_id':'attack','clear':['voice_line','actions'],'actions':[{'type':'Popup','dialogue_text':'Swing!'}]}]"));
            var intro = m.Get("intro");
            Assert.Empty(intro.Actions);
            Assert.Empty(intro.Trigger.Conditions);
            Assert.Null(intro.DisplayName);
            Assert.Null(intro.Trigger.CooldownSeconds);
            Assert.Equal("Immediate", intro.Trigger.Mode);
            Assert.Null(intro.AnalyticsStepNumber);
            var attack = m.Get("attack");
            Assert.False(attack.Extra.ContainsKey("voice_line"));
            Assert.Equal("Swing!", Assert.Single(attack.Actions).GetString("dialogue_text"));
        }

        [Fact]
        public void Clearing_children_takes_the_built_in_children_out_of_the_tree()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'intro','clear':['children']}]"));
            Assert.Empty(m.Get("intro").Children);
            Assert.Equal(new[] { "intro", "shop" }, Ob.Ids(m.Roots));
            Assert.Equal(new[] { "move", "attack" }, Ob.Ids(m.Detached));
            Assert.DoesNotContain(m.Steps, s => s.StepId == "move");
            Assert.Contains(m.Warnings, w => w.Contains("move") && w.Contains("cleared"));

            // Cleared and listed again in the same row: exactly that list.
            m = Ob.Merge(Ob.Config("[{'step_id':'intro','clear':['children'],'children':['attack']}]"));
            Assert.Equal(new[] { "attack" }, m.Get("intro").Children.ToArray());
            Assert.Equal(new[] { "move" }, Ob.Ids(m.Detached));
        }

        [Fact]
        public void A_rows_children_reorder_and_adopt_but_never_drop_a_built_in_child()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'intro','children':['attack','shop']}]"));
            Assert.Equal(new[] { "attack", "shop", "move" }, m.Get("intro").Children.ToArray());
            Assert.Equal("intro", m.Get("shop").ParentStepId);
            Assert.Equal(new[] { "intro" }, Ob.Ids(m.Roots));
            Assert.Empty(m.Detached);
        }

        [Fact]
        public void A_rows_parent_moves_a_step_and_clearing_the_parent_makes_a_root()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'attack','parent_step_id':'shop'},{'step_id':'move','clear':['parent_step_id'],'sort_order':-1}]"));
            Assert.Equal(new[] { "attack" }, m.Get("shop").Children.ToArray());
            Assert.Empty(m.Get("intro").Children);
            Assert.Equal(new[] { "move", "intro", "shop" }, Ob.Ids(m.Roots));
            Assert.Null(m.Get("move").ParentStepId);
        }

        [Fact]
        public void Children_follow_sort_order()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'move','sort_order':5},{'step_id':'attack','sort_order':1}]"));
            Assert.Equal(new[] { "attack", "move" }, m.Get("intro").Children.ToArray());
        }

        [Fact]
        public void An_override_of_a_step_this_build_lacks_is_skipped_and_added_steps_join_the_tree()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'crafting','origin':'override','display_name':'Craft'}," +
                                       "{'step_id':'dodge','origin':'added','display_name':'Dodge','parent_step_id':'intro','sort_order':0,'actions':[{'type':'Gesture','gesture':'Swipe'}]}," +
                                       "{'step_id':'daily','origin':'added','display_name':'Daily reward','intent':'Celebrate'}]"));
            Assert.Null(m.Get("crafting"));
            Assert.Contains(m.Warnings, w => w.Contains("crafting") && w.Contains("skipped"));
            var dodge = m.Get("dodge");
            Assert.Equal("intro", dodge.ParentStepId);
            Assert.Equal(new[] { "move", "attack", "dodge" }, m.Get("intro").Children.ToArray());
            Assert.Equal(OnboardingStepOrigin.Added, m.OriginOf("dodge"));
            Assert.Equal("Swipe", dodge.Actions[0].GetString("gesture"));
            Assert.True(dodge.IsEnabled);
            Assert.Equal(new[] { "intro", "shop", "daily" }, Ob.Ids(m.Roots));
            Assert.Null(dodge.Origin);
        }

        [Fact]
        public void A_reward_only_step_is_never_in_the_manifest_so_the_runner_never_schedules_it()
        {
            // The server leaves them out of the launch read; were one sent (an older server, a cached copy), Merge skips
            // it: a root with no conditions would otherwise fire at once and count as onboarding progress.
            var config = Ob.Config(
                "[{'step_id':'DaggerCraft','origin':'added','reward_only':true,'rewards':[{'item':'blueprint_dagger_simple','amount':1},{'currency':'burn','amount':2}]}," +
                "{'step_id':'move','origin':'override','reward_only':true,'display_name':'Paid','rewards':[{'currency':'gold','amount':5}]}," +
                "{'step_id':'intro','children':['move','attack','DaggerCraft']}," +
                "{'step_id':'dodge','origin':'added','display_name':'Dodge','reward_only':false}]",
                "{'cohort_id':'short','step_overrides':{'DaggerCraft':{'display_name':'x'},'attack':{'reward_only':true}},'disabled_steps':['DaggerCraft']}");
            Assert.Equal("DaggerCraft", config.Steps[0].StepId);
            Assert.True(config.Steps[0].IsRewardOnly);
            var m = Ob.Merge(config);
            Assert.Null(m.Get("DaggerCraft"));
            Assert.DoesNotContain(m.Steps, s => s.IsRewardOnly);
            Assert.DoesNotContain(m.Detached, s => s.StepId == "DaggerCraft");
            Assert.Equal(new[] { "intro", "move", "attack", "shop", "dodge" }, Ob.Ids(m.Steps));
            Assert.Equal(new[] { "move", "attack" }, m.Get("intro").Children.ToArray());
            // A reward-only row never changes the built-in step of its id: move runs as the build has it.
            Assert.Equal("Move", m.Get("move").DisplayName);
            Assert.Equal(OnboardingStepOrigin.BuiltIn, m.OriginOf("move"));
            // A cohort can't make a step reward-only; its override and switch-off of a reward-only step are ignored, quietly.
            Assert.False(m.Get("attack").IsRewardOnly);
            Assert.DoesNotContain(m.Warnings, w => w.Contains("DaggerCraft") && !w.Contains("lists child"));
            Assert.Equal(OnboardingStepOrigin.Added, m.OriginOf("dodge"));

            // A built-in step marked reward-only (never published: Validate refuses it) is skipped too.
            var built = Ob.BuiltIn();
            built.Add(Ob.Step("{'step_id':'ArmorCraft','reward_only':true,'rewards':[{'item':'hide_wolf','amount':6}]}"));
            var b = OnboardingMerger.Merge(built, null, new OnboardingMergeOptions { LogWarnings = false });
            Assert.Null(b.Get("ArmorCraft"));
            Assert.Contains(OnboardingBuiltInManifest.Export("1.0", built).Validate(), p => p.Contains("ArmorCraft") && p.Contains("reward_only"));
        }

        [Fact]
        public void An_added_row_for_a_step_the_build_has_applies_as_an_override()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'move','origin':'added','display_name':'Walk'}]"));
            Assert.Equal("Walk", m.Get("move").DisplayName);
            Assert.Equal("joystick", m.Get("move").Actions[0].GetString("target_element_tag"));
            Assert.Equal(OnboardingStepOrigin.Changed, m.OriginOf("move"));
            Assert.Contains(m.Warnings, w => w.Contains("move") && w.Contains("added"));
        }

        [Fact]
        public void The_cohort_applies_last_and_switches_steps_off()
        {
            var config = Ob.Config("[{'step_id':'intro','display_name':'Server intro','trigger':{'cooldown_seconds':30}},{'step_id':'shop','enabled':true}]",
                "{'experiment':'ftue','cohort_id':'short','name':'Short tutorial','assigned_at':'2026-12-27T09:00:00Z'," +
                "'step_overrides':{'intro':{'display_name':'Short intro','trigger':{'max_trigger_count':1}},'ghost':{'display_name':'x'}},'disabled_steps':['attack','nope']}");
            var m = Ob.Merge(config);
            var intro = m.Get("intro");
            Assert.Equal("Short intro", intro.DisplayName);
            Assert.Equal(30, intro.Trigger.CooldownSeconds);
            Assert.Equal(1, intro.Trigger.MaxTriggerCount);
            Assert.False(m.Get("attack").IsEnabled);
            Assert.False(m.IsActive("attack"));
            Assert.True(m.IsActive("move"));
            Assert.True(m.IsActive("shop"));
            Assert.Equal(OnboardingStepOrigin.Changed, m.OriginOf("attack"));
            Assert.Contains(m.Warnings, w => w.Contains("ghost"));
            Assert.Contains(m.Warnings, w => w.Contains("nope"));
            Assert.Equal("short", m.Cohort.CohortId);
            Assert.Equal(7, m.Version);
            Assert.Equal("2026-12-27T09:00:00Z", config.Cohort.AssignedAt);
        }

        [Fact]
        public void A_switched_off_parent_switches_off_its_children()
        {
            var m = Ob.Merge(Ob.Config("[]", "{'cohort_id':'b','disabled_steps':['intro']}"));
            Assert.False(m.IsActive("move"));
            Assert.True(m.Get("move").IsEnabled);
        }

        [Fact]
        public void Unknown_kinds_are_kept_and_named()
        {
            var vocab = JObject.Parse("{\"schema\":\"plaiful-onboarding-vocab/1\",\"intents\":[\"Teach\",\"Prod\",\"Celebrate\"],\"trigger_modes\":[{\"id\":\"Immediate\"}]," +
                                      "\"comparisons\":[\"Equal\",\"LessThan\"],\"conditions\":[{\"id\":\"PlayerLevel\",\"value\":\"number\"}],\"actions\":[{\"id\":\"Popup\"},{\"id\":\"Arrow\"}]}");
            var m = Ob.Merge(Ob.Config("[{'step_id':'intro','trigger':{'mode':'OnEvent','conditions':[{'type':'InventoryContains','comparison':'>='}]},'actions':[{'type':'Highlight'}]}," +
                                       "{'step_id':'move','intent':'Hint'}]"), OnboardingMergeOptions.FromVocabulary(vocab));
            Assert.Equal("Highlight", m.Get("intro").Actions[0].Type);
            Assert.Equal("OnEvent", m.Get("intro").Trigger.Mode);
            foreach (var word in new[] { "OnEvent", "InventoryContains", ">=", "Highlight", "Hint" })
            {
                Assert.Contains(m.Warnings, w => w.Contains(word) && w.Contains("kept"));
            }
        }

        [Fact]
        public void The_built_in_steps_are_never_changed()
        {
            var builtIn = Ob.BuiltIn();
            var before = builtIn.Select(s => s.ToJson().ToString()).ToArray();
            OnboardingMerger.Merge(builtIn, Ob.Config("[{'step_id':'intro','display_name':'X','clear':['children'],'actions':[{'type':'Toast'}]}]",
                "{'cohort_id':'b','disabled_steps':['move']}"), new OnboardingMergeOptions { LogWarnings = false });
            Assert.Equal(before, builtIn.Select(s => s.ToJson().ToString()).ToArray());
        }

        [Fact]
        public void A_loop_of_parents_is_broken()
        {
            var m = Ob.Merge(Ob.Config("[{'step_id':'intro','parent_step_id':'move'}]"));
            Assert.Contains(m.Warnings, w => w.Contains("loop"));
            Assert.Equal(4, m.Steps.Count + m.Detached.Count);
            Assert.NotEmpty(m.Roots);
        }

        [Fact]
        public void Unreadable_rows_are_skipped_not_fatal()
        {
            var c = OnboardingConfig.Parse(JObject.Parse("{\"version\":3,\"steps\":[{\"display_name\":\"no id\"},{\"step_id\":\"move\",\"sort_order\":\"soon\"},{\"step_id\":\"attack\",\"intent\":\"Teach\"}]," +
                                                         "\"cohort\":{\"cohort_id\":\"a\",\"step_overrides\":{\"move\":7}}}"), out var error);
            Assert.Null(error);
            Assert.Equal(new[] { "attack" }, Ob.Ids(c.Steps));
            Assert.Equal(3, c.Problems.Count);
            Assert.Null(OnboardingConfig.Parse(JObject.Parse("{\"steps\":[]}"), out error));
            Assert.Contains("version", error);
            var none = OnboardingConfig.Parse(JObject.Parse("{\"version\":1}"), out _);
            Assert.Empty(none.Steps);
            Assert.Equal("control", none.Cohort.CohortId);
        }

        [Fact]
        public void ApplyPartial_works_on_one_step()
        {
            var s = Ob.BuiltIn()[0];
            OnboardingMerger.ApplyPartial(s, Ob.Step("{'step_id':'intro','clear':['trigger'],'intent':'Celebrate'}"));
            Assert.Null(s.Trigger);
            Assert.Equal("Celebrate", s.Intent);
        }
    }

    public class OnboardingRestClientTests : IDisposable
    {
        private const string Api = "https://gw.example.com";
        private readonly TempCache _cache = new TempCache();

        public OnboardingRestClientTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        public void Dispose()
        {
            _cache.Dispose();
        }

        private OnboardingRestClient Client(FakeHttp http, Func<string> uid = null, string product = "game")
        {
            var options = _cache.Options();
            options.MaxAgeWithoutETag = TimeSpan.Zero;
            return new OnboardingRestClient(FakeHttp.Client(http, retry: RetryPolicy.None), Api + "/", product, uid ?? (() => "uid-1"),
                new OnboardingClientOptions { Cache = options, Retry = RetryPolicy.None }, _cache.Disk);
        }

        private static HttpResponse Reply(long version = 12, string cohort = "short", string product = "game")
        {
            var body = new JObject
            {
                ["product"] = product,
                ["environment"] = "dev",
                ["version"] = version,
                ["updated_at"] = "2026-12-27T10:00:00Z",
                ["steps"] = JArray.Parse("[{\"step_id\":\"intro\",\"origin\":\"override\",\"display_name\":\"Hello\"},{\"step_id\":\"dodge\",\"origin\":\"added\",\"display_name\":\"Dodge\",\"updated_at\":\"2026-12-26T08:00:00Z\"}]"),
                ["cohort"] = new JObject { ["experiment"] = "ftue", ["cohort_id"] = cohort, ["name"] = "Short tutorial", ["step_overrides"] = new JObject(), ["disabled_steps"] = new JArray("move"), ["assigned_at"] = "2026-12-27T09:00:00.000Z" },
            };
            return FakeHttp.Json(200, body.ToString(), ("ETag", "\"v" + version + "-" + cohort + "\""), ("X-Data-Version", version.ToString()), ("Cache-Control", "no-cache"));
        }

        [Fact]
        public async Task The_launch_read_sends_the_build_and_the_players_token_and_keeps_the_reply()
        {
            var http = new FakeHttp(Reply());
            var r = await Client(http).LoadAsync("1.4.2 (412)");
            Assert.True(r.Ok, r.ToString());
            var c = r.Value;
            Assert.Equal(OnboardingSource.Network, c.Source);
            Assert.True(c.IsCurrent);
            Assert.Null(c.Error);
            Assert.Equal(12, c.Version);
            Assert.Equal(new[] { "intro", "dodge" }, Ob.Ids(c.Steps));
            Assert.Equal("override", c.Steps[0].Origin);
            Assert.Equal("short", c.Cohort.CohortId);
            Assert.Equal("Short tutorial", c.Cohort.Name);
            Assert.Equal(new[] { "move" }, c.Cohort.DisabledSteps.ToArray());
            Assert.Equal("\"v12-short\"", c.ETag);
            var req = Assert.Single(http.Requests);
            Assert.Equal("GET", req.Method);
            Assert.Equal(Api + "/game/onboarding?build=1.4.2%20%28412%29", req.Url);
            Assert.Equal("Bearer tok", req.Headers["Authorization"]);
            Assert.False(req.Headers.ContainsKey("If-None-Match"));
        }

        [Fact]
        public async Task The_next_launch_revalidates_and_a_304_serves_the_kept_copy()
        {
            var http = new FakeHttp(Reply(), FakeHttp.Json(304, null, ("ETag", "\"v12-short\"")));
            var client = Client(http);
            await client.LoadAsync("412");
            var r = await client.LoadAsync("412");
            Assert.True(r.Ok);
            Assert.Equal(OnboardingSource.Cache, r.Value.Source);
            Assert.True(r.Value.IsCurrent);
            Assert.Equal(304, r.Status);
            Assert.Equal(12, r.Value.Version);
            Assert.Equal("short", r.Value.Cohort.CohortId);
            Assert.Equal("2026-12-27T09:00:00.000Z", r.Value.Cohort.AssignedAt);
            Assert.Equal("2026-12-26T08:00:00Z", (string)r.Value.Steps[1].Extra["updated_at"]);
            Assert.Equal("\"v12-short\"", http.Requests[1].Headers["If-None-Match"]);
        }

        [Fact]
        public async Task The_kept_copy_keeps_text_exactly_as_sent()
        {
            const string json = "{\"version\":2,\"steps\":[{\"step_id\":\"intro\",\"actions\":[{\"type\":\"Popup\",\"dialogue_text\":\"2026-01-01\",\"time_scale\":0.25}]}]}";
            var http = new FakeHttp(FakeHttp.Json(200, json, ("ETag", "\"v2-control\"")), HttpResponse.Failed("offline"));
            var client = Client(http);
            await client.LoadAsync("412");
            var kept = (await client.LoadAsync("412")).Value;
            Assert.Equal(OnboardingSource.Cache, kept.Source);
            Assert.Equal("2026-01-01", kept.Steps[0].Actions[0].GetString("dialogue_text"));
            Assert.Equal(0.25, kept.Steps[0].Actions[0].GetNumber("time_scale"));
            Assert.Equal("control", kept.Cohort.CohortId);
        }

        [Fact]
        public async Task A_new_version_replaces_the_kept_copy()
        {
            var http = new FakeHttp(Reply(), Reply(13, "long"));
            var client = Client(http);
            await client.LoadAsync("412");
            var r = await client.LoadAsync("412");
            Assert.Equal(OnboardingSource.Network, r.Value.Source);
            Assert.Equal(13, r.Value.Version);
            Assert.Equal("long", r.Value.Cohort.CohortId);
            Assert.True(client.TryGetCached("412", out var kept));
            Assert.Equal(13, kept.Version);
        }

        [Fact]
        public async Task Offline_serves_the_kept_copy_then_built_in_only_when_none_is_kept()
        {
            var offline = false;
            var http = new FakeHttp((req, i) => offline ? HttpResponse.Failed("offline") : Reply());
            var client = Client(http);
            await client.LoadAsync("412");
            offline = true;
            var r = await client.LoadAsync("412");
            Assert.True(r.Ok);
            Assert.Equal(OnboardingSource.Cache, r.Value.Source);
            Assert.False(r.Value.IsCurrent);
            Assert.Equal(PlaifulErrorCode.Network, r.Value.Error.Code);
            Assert.Equal(12, r.Value.Version);

            var other = await client.LoadAsync("413"); // nothing kept for this build
            Assert.True(other.Ok);
            Assert.Equal(OnboardingSource.BuiltInOnly, other.Value.Source);
            Assert.Null(other.Value.Cohort.CohortId);
            Assert.Equal(0, other.Value.Version);
            Assert.Empty(other.Value.Steps);
            Assert.Equal(PlaifulErrorCode.Network, other.Value.Error.Code);
        }

        [Fact]
        public async Task A_404_is_built_in_only_in_the_control_cohort_and_drops_the_kept_copy()
        {
            var answers = new Queue<HttpResponse>(new[] { Reply(), FakeHttp.Json(404, "{\"error\":\"not_found\"}"), HttpResponse.Failed("offline") });
            var http = new FakeHttp((req, i) => answers.Dequeue());
            var client = Client(http);
            await client.LoadAsync("412");
            var r = await client.LoadAsync("412");
            Assert.True(r.Ok);
            Assert.Equal(OnboardingSource.BuiltInOnly, r.Value.Source);
            Assert.Equal("control", r.Value.Cohort.CohortId);
            Assert.Equal(PlaifulErrorCode.NotFound, r.Value.Error.Code);
            Assert.False(client.TryGetCached("412", out _));

            var offline = await client.LoadAsync("412");
            Assert.Equal(OnboardingSource.BuiltInOnly, offline.Value.Source);
        }

        [Fact]
        public async Task A_reply_that_cant_be_read_falls_back_like_offline()
        {
            var answers = new Queue<HttpResponse>(new[] { FakeHttp.Json(200, "<html>"), FakeHttp.Json(200, "{\"steps\":[]}"), Reply(), FakeHttp.Json(200, "{\"version\":\"x\"}") });
            var http = new FakeHttp((req, i) => answers.Dequeue());
            var client = Client(http);
            var notJson = await client.LoadAsync("412");
            Assert.Equal(OnboardingSource.BuiltInOnly, notJson.Value.Source);
            Assert.Equal(PlaifulErrorCode.InvalidResponse, notJson.Value.Error.Code);
            var noVersion = await client.LoadAsync("412");
            Assert.Equal(OnboardingSource.BuiltInOnly, noVersion.Value.Source);
            Assert.False(client.TryGetCached("412", out _)); // nothing bad was kept

            await client.LoadAsync("412");
            var bad = await client.LoadAsync("412");
            Assert.Equal(OnboardingSource.Cache, bad.Value.Source);
            Assert.Equal(PlaifulErrorCode.InvalidResponse, bad.Value.Error.Code);
            Assert.Equal(12, bad.Value.Version);
        }

        [Fact]
        public async Task A_refused_token_serves_the_kept_copy()
        {
            var answers = new Queue<HttpResponse>(new[] { Reply(), FakeHttp.Json(403, "{\"error\":\"wrong_firebase_project\"}") });
            var http = new FakeHttp((req, i) => answers.Dequeue());
            var client = Client(http);
            await client.LoadAsync("412");
            var r = await client.LoadAsync("412");
            Assert.Equal(OnboardingSource.Cache, r.Value.Source);
            Assert.Equal(PlaifulErrorCode.Forbidden, r.Value.Error.Code);
        }

        [Fact]
        public async Task Copies_are_kept_per_player()
        {
            var uid = "uid-1";
            var answers = new Queue<HttpResponse>(new[] { Reply(), HttpResponse.Failed("offline") });
            var http = new FakeHttp((req, i) => answers.Dequeue());
            var client = Client(http, () => uid);
            await client.LoadAsync("412");
            uid = "uid-2";
            var r = await client.LoadAsync("412");
            Assert.Equal(OnboardingSource.BuiltInOnly, r.Value.Source); // never another player's cohort
            Assert.False(http.Requests[1].Headers.ContainsKey("If-None-Match"));
        }

        [Fact]
        public async Task Nobody_signed_in_or_no_gateway_is_built_in_only_with_no_request()
        {
            var http = new FakeHttp();
            var r = await Client(http, () => null).LoadAsync("412");
            Assert.True(r.Ok);
            Assert.Equal(OnboardingSource.BuiltInOnly, r.Value.Source);
            Assert.Equal(PlaifulErrorCode.NotConfigured, r.Value.Error.Code);
            var none = new OnboardingRestClient(FakeHttp.Client(http), null, "game", () => "uid-1");
            Assert.Null(none.Endpoint);
            Assert.Equal(OnboardingSource.BuiltInOnly, (await none.LoadAsync("412")).Value.Source);
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task Another_products_reply_isnt_used()
        {
            var http = new FakeHttp(Reply(product: "other"));
            var r = await Client(http).LoadAsync("412");
            Assert.Equal(OnboardingSource.BuiltInOnly, r.Value.Source);
            Assert.Contains("other", r.Value.Error.Message);
        }

        [Fact]
        public async Task A_cancelled_read_fails()
        {
            var http = new FakeHttp(Reply());
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var r = await Client(http).LoadAsync("412", cts.Token);
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.Cancelled, r.Error.Code);
        }

        [Fact]
        public async Task Without_a_build_the_route_has_no_query()
        {
            var http = new FakeHttp(Reply());
            await Client(http).LoadAsync(null);
            Assert.Equal(Api + "/game/onboarding", http.Requests[0].Url);
        }

        [Fact]
        public async Task The_kept_copy_merges_like_the_downloaded_one()
        {
            var http = new FakeHttp(Reply(), HttpResponse.Failed("offline"));
            var client = Client(http);
            var online = (await client.LoadAsync("412")).Value;
            var offline = (await client.LoadAsync("412")).Value;
            var a = OnboardingMerger.Merge(Ob.BuiltIn(), online, new OnboardingMergeOptions { LogWarnings = false });
            var b = OnboardingMerger.Merge(Ob.BuiltIn(), offline, new OnboardingMergeOptions { LogWarnings = false });
            Assert.Equal(a.Steps.Select(s => s.ToJson().ToString()), b.Steps.Select(s => s.ToJson().ToString()));
            Assert.Equal("Hello", b.Get("intro").DisplayName);
            Assert.False(b.Get("move").IsEnabled);
            Assert.Equal(OnboardingStepOrigin.Added, b.OriginOf("dodge"));
        }
    }

    public class OnboardingTrackerTests
    {
        private readonly List<(string Name, IDictionary<string, object> Props, IDictionary<string, object> User)> _sent =
            new List<(string, IDictionary<string, object>, IDictionary<string, object>)>();

        private OnboardingTracker Tracker()
        {
            return new OnboardingTracker((n, p, u) =>
            {
                _sent.Add((n, p, u));
                return true;
            });
        }

        [Fact]
        public void Step_events_carry_the_standard_fields_and_the_cohort()
        {
            var t = Tracker();
            t.Use(Ob.Config("[]", "{'cohort_id':'short','name':'Short tutorial'}", 12));
            var step = Ob.BuiltIn()[1];
            Assert.True(t.Triggered(step));
            Assert.True(t.Completed(step, 4200));
            Assert.True(t.Skipped("attack", "player_closed", "Prod", 3));
            Assert.True(t.OnboardingCompleted(2, 600000));

            Assert.Equal(new[] { "onboarding_step_triggered", "onboarding_step_completed", "onboarding_step_skipped", "onboarding_completed" }, _sent.Select(s => s.Name).ToArray());
            var triggered = _sent[0].Props;
            Assert.Equal("move", triggered["step_id"]);
            Assert.Equal("Teach", triggered["intent"]);
            Assert.Equal(2, triggered["step_number"]);
            Assert.Equal("short", triggered["cohort_id"]);
            Assert.Equal(12L, triggered["config_version"]);
            Assert.Equal(4200L, _sent[1].Props["duration_ms"]);
            Assert.Equal("player_closed", _sent[2].Props["reason"]);
            Assert.Equal(2, _sent[3].Props["session_count"]);
            Assert.Equal(600000L, _sent[3].Props["duration_ms"]);
            Assert.False(_sent[3].Props.ContainsKey("step_id"));
            foreach (var s in _sent)
            {
                Assert.Equal("short", s.User["onboarding_cohort_id"]);
                Assert.Equal("Short tutorial", s.User["onboarding_cohort_name"]);
            }
        }

        [Fact]
        public void Built_in_only_offline_sends_version_0_and_no_cohort()
        {
            var t = Tracker();
            t.Use(OnboardingConfig.BuiltInOnly(PlaifulError.Network("offline")));
            t.Triggered("intro");
            Assert.Equal(0L, _sent[0].Props["config_version"]);
            Assert.False(_sent[0].Props.ContainsKey("cohort_id"));
            Assert.False(_sent[0].Props.ContainsKey("intent"));
            Assert.Null(_sent[0].User);
        }

        [Fact]
        public void A_throwing_sink_is_a_dropped_event()
        {
            var t = new OnboardingTracker((n, p, u) => throw new InvalidOperationException("boom"));
            Assert.False(t.Triggered("intro"));
            Assert.Throws<ArgumentException>(() => t.Triggered(string.Empty));
        }
    }

    public class OnboardingProgressTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 27, 10, 0, 0, DateTimeKind.Utc);

        private static JObject Ftue(string resetAt = null, bool introDone = true)
        {
            var o = JObject.Parse("{\"steps\":{\"intro\":{\"completed\":" + (introDone ? "true" : "false") + ",\"trigger_count\":2,\"first_at\":\"2026-12-20T10:00:00.000Z\",\"last_at\":\"2026-12-21T10:00:00.000Z\",\"completed_at\":\"2026-12-21T10:00:05.000Z\",\"hint_shown\":true}}," +
                                  "\"event_counts\":{\"combat.won\":3},\"complete\":false,\"session_count\":4,\"cohort_id\":\"short\"}");
            if (resetAt != null) o["reset_at"] = resetAt;
            return o;
        }

        private static PlayerProfile Profile(long version, JObject ftue)
        {
            // Parsed with Json.NET's defaults, as the SDK reads a profile: ISO strings become dates.
            var cs = new JObject { ["settings"] = new JObject { ["music"] = 0.5 }, ["save_slot"] = 2 };
            if (ftue != null) cs["ftue"] = ftue;
            return PlayerProfile.Read(JToken.Parse(Profiles.Reply(version, cs)), null, null, null);
        }

        [Fact]
        public void Progress_reads_from_client_state_ftue_and_keeps_the_games_own_fields()
        {
            var p = OnboardingProgressStore.Load(Profile(3, Ftue("2026-12-01T00:00:00Z")));
            Assert.True(p.IsCompleted("intro"));
            Assert.Equal(2, p.Steps["intro"].TriggerCount);
            Assert.Equal(new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc), p.Steps["intro"].FirstAt);
            Assert.Equal(DateTimeKind.Utc, p.Steps["intro"].FirstAt.Value.Kind);
            Assert.Equal(3, p.EventCounts["combat.won"]);
            Assert.Equal(4, p.SessionCount);
            Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), p.ResetAt);
            Assert.Equal("short", (string)p.Extra["cohort_id"]);
            Assert.True((bool)p.Steps["intro"].Extra["hint_shown"]);

            var json = p.ToJson();
            Assert.Equal("2026-12-20T10:00:00.000Z", (string)json["steps"]["intro"]["first_at"]);
            Assert.Equal("2026-12-01T00:00:00.000Z", (string)json["reset_at"]);
            Assert.Equal("short", (string)json["cohort_id"]);
            Assert.True((bool)json["steps"]["intro"]["hint_shown"]);
        }

        [Fact]
        public void No_progress_yet_is_empty()
        {
            var p = OnboardingProgressStore.Load(Profile(1, null));
            Assert.Empty(p.Steps);
            Assert.False(p.Complete);
            Assert.Null(p.ResetAt);
            Assert.Empty(OnboardingProgress.FromJson(JValue.CreateString("odd")).Steps);
        }

        [Fact]
        public void A_support_reset_wins_over_the_devices_older_copy()
        {
            var local = OnboardingProgress.FromJson(Ftue("2026-12-01T00:00:00Z"));
            local.MarkCompleted("move", T0);
            var server = Profile(5, JObject.Parse("{\"steps\":{},\"event_counts\":{},\"complete\":false,\"session_count\":0,\"reset_at\":\"2026-12-26T12:00:00.000Z\"}"));
            var p = OnboardingProgressStore.Load(server, local);
            Assert.Empty(p.Steps);
            Assert.Equal(new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc), p.ResetAt);

            var neverReset = OnboardingProgress.FromJson(Ftue());
            Assert.Empty(OnboardingProgressStore.Load(server, neverReset).Steps);
        }

        [Fact]
        public void The_same_reset_joins_the_devices_copy_with_the_servers()
        {
            var local = OnboardingProgress.FromJson(Ftue("2026-12-01T00:00:00Z", false));
            local.MarkTriggered("intro", T0);
            local.MarkTriggered("intro", T0);
            local.MarkTriggered("intro", T0);
            local.MarkCompleted("move", T0);
            local.CountEvent("combat.won");
            local.CountEvent("city.departed", 2);
            local.SessionCount = 3;
            var p = OnboardingProgressStore.Load(Profile(5, Ftue("2026-12-01T00:00:00Z")), local);
            var intro = p.Steps["intro"];
            Assert.True(intro.Completed);
            Assert.Equal(5, intro.TriggerCount);
            Assert.Equal(new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc), intro.FirstAt);
            Assert.Equal(T0, intro.LastAt);
            Assert.True(p.IsCompleted("move"));
            Assert.Equal(4, p.EventCounts["combat.won"]);
            Assert.Equal(2, p.EventCounts["city.departed"]);
            Assert.Equal(4, p.SessionCount);
        }

        [Fact]
        public async Task A_save_touches_only_ftue_with_the_profiles_version()
        {
            var profile = Profile(3, Ftue());
            var progress = OnboardingProgressStore.Load(profile);
            progress.MarkCompleted("move", T0);
            var http = new FakeHttp((req, i) =>
            {
                var body = JObject.Parse(Encoding.UTF8.GetString(req.Body));
                return FakeHttp.Json(200, Profiles.Reply(4, (JObject)body["client_state"]));
            });
            var r = await OnboardingProgressStore.SaveAsync(Profiles.Client(http), profile, progress);
            Assert.True(r.Ok, r.ToString());
            Assert.False(r.Value.Merged);
            Assert.Equal(4, r.Value.Profile.ProfileVersion);
            var sent = Ob.Body(Assert.Single(http.Requests));
            Assert.Equal("PATCH", http.Requests[0].Method);
            Assert.Equal(3, (long)sent["expected_version"]);
            Assert.Equal(new[] { "client_state", "expected_version" }, sent.Properties().Select(p => p.Name).OrderBy(n => n).ToArray());
            Assert.Equal(0.5, (double)sent["client_state"]["settings"]["music"]);
            Assert.Equal(2, (int)sent["client_state"]["save_slot"]);
            Assert.True((bool)sent["client_state"]["ftue"]["steps"]["move"]["completed"]);
            Assert.Equal("2026-12-20T10:00:00.000Z", (string)sent["client_state"]["ftue"]["steps"]["intro"]["first_at"]);
            Assert.Null(profile.ClientState["ftue"]["steps"]["move"]); // the caller's profile isn't changed
        }

        [Fact]
        public async Task A_save_that_lost_reloads_merges_and_saves_once_more()
        {
            var profile = Profile(3, Ftue("2026-12-01T00:00:00Z"));
            var progress = OnboardingProgressStore.Load(profile);
            progress.MarkCompleted("move", T0);
            var serverState = new JObject { ["settings"] = new JObject { ["music"] = 0.9 }, ["ftue"] = Ftue("2026-12-01T00:00:00Z") };
            serverState["ftue"]["steps"]["shop"] = JObject.Parse("{\"completed\":true,\"trigger_count\":1}");
            var http = new FakeHttp(
                FakeHttp.Json(409, "{\"error\":\"profile_version_conflict\"}"),
                FakeHttp.Json(200, Profiles.Reply(6, serverState)),
                FakeHttp.Json(200, Profiles.Reply(7, serverState)));
            var r = await OnboardingProgressStore.SaveAsync(Profiles.Client(http), profile, progress);
            Assert.True(r.Ok, r.ToString());
            Assert.True(r.Value.Merged);
            Assert.True(r.Value.Progress.IsCompleted("move"));
            Assert.True(r.Value.Progress.IsCompleted("shop"));
            Assert.Equal(new[] { "PATCH", "GET", "PATCH" }, http.Requests.Select(q => q.Method).ToArray());
            var retry = Ob.Body(http.Requests[2]);
            Assert.Equal(6, (long)retry["expected_version"]);
            Assert.Equal(0.9, (double)retry["client_state"]["settings"]["music"]);
            Assert.True((bool)retry["client_state"]["ftue"]["steps"]["shop"]["completed"]);
            Assert.True((bool)retry["client_state"]["ftue"]["steps"]["move"]["completed"]);
        }

        [Fact]
        public async Task A_reset_while_playing_wins_on_the_retry()
        {
            var profile = Profile(3, Ftue("2026-12-01T00:00:00Z"));
            var progress = OnboardingProgressStore.Load(profile);
            progress.MarkCompleted("move", T0);
            var reset = new JObject { ["ftue"] = JObject.Parse("{\"steps\":{},\"reset_at\":\"2026-12-27T11:00:00.000Z\"}") };
            var http = new FakeHttp(
                FakeHttp.Json(409, "{\"error\":\"profile_version_conflict\"}"),
                FakeHttp.Json(200, Profiles.Reply(9, reset)),
                FakeHttp.Json(200, Profiles.Reply(10, reset)));
            var r = await OnboardingProgressStore.SaveAsync(Profiles.Client(http), profile, progress);
            Assert.True(r.Ok);
            Assert.Empty(r.Value.Progress.Steps);
            Assert.Equal(new DateTime(2026, 12, 27, 11, 0, 0, DateTimeKind.Utc), r.Value.Progress.ResetAt);
        }

        [Fact]
        public async Task A_save_over_64_KiB_is_refused_before_sending()
        {
            var cs = new JObject { ["big"] = new string('x', 70 * 1024) };
            var profile = PlayerProfile.Read(JToken.Parse(Profiles.Reply(2, cs)), null, null, null);
            var http = new FakeHttp();
            var r = await OnboardingProgressStore.SaveAsync(Profiles.Client(http), profile, new OnboardingProgress());
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.BadRequest, r.Error.Code);
            Assert.Equal(OnboardingProgressStore.TooLargeCode, r.Error.ServerCode);
            Assert.Empty(http.Requests);

            var small = OnboardingProgressStore.Prepare(Profile(2, null), new OnboardingProgress());
            Assert.True(small.Ok);
        }

        [Fact]
        public void WithProgress_sets_only_ftue()
        {
            var cs = JObject.Parse("{\"a\":1,\"ftue\":{\"old\":true}}");
            var p = new OnboardingProgress { Complete = true, SessionCount = 9 };
            var o = OnboardingProgressStore.WithProgress(cs, p);
            Assert.Equal(1, (int)o["a"]);
            Assert.True((bool)o["ftue"]["complete"]);
            Assert.Null(o["ftue"]["old"]);
            Assert.True((bool)cs["ftue"]["old"]);
        }
    }

    public class OnboardingBuiltInManifestTests
    {
        [Fact]
        public void A_build_exports_its_steps_as_the_publish_file()
        {
            var m = OnboardingBuiltInManifest.Export("1.4.2 (412)", Ob.BuiltIn());
            Assert.Empty(m.Validate());
            var json = JObject.Parse(m.ToFileText());
            Assert.Equal("plaiful-onboarding-builtin/1", (string)json["schema"]);
            Assert.Equal("1.4.2 (412)", (string)json["build"]);
            Assert.Equal(4, ((JArray)json["steps"]).Count);
            Assert.Equal("vo/attack", (string)json["steps"][2]["voice_line"]);
            Assert.Null(json["steps"][0]["origin"]);
            var back = OnboardingBuiltInManifest.FromJson(json);
            Assert.Equal(Ob.Ids(m.Steps), Ob.Ids(back.Steps));
            Assert.Equal("Welcome!", back.Steps[0].Actions[0].GetString("dialogue_text"));
        }

        [Fact]
        public void Validate_names_what_would_make_the_publish_wrong()
        {
            var steps = Ob.BuiltIn();
            steps.Add(Ob.Step("{'step_id':'move'}"));
            steps.Add(Ob.Step("{'step_id':'orphan','parent_step_id':'gone','children':['missing']}"));
            steps.Add(Ob.Step("{'step_id':'shop2','children':['attack']}"));
            steps.Add(Ob.Step("{'display_name':'no id'}"));
            steps.Add(Ob.Step("{'step_id':'srv','origin':'added'}"));
            var problems = new OnboardingBuiltInManifest { Build = "", Steps = steps }.Validate();
            foreach (var word in new[] { "build is empty", "move appears twice", "missing isn't a step", "gone isn't a step", "attack is a child of both", "has no step_id", "srv: origin" })
            {
                Assert.Contains(problems, p => p.Contains(word));
            }
        }
    }
}
