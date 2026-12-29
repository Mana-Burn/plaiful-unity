using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    /// <summary>A game's player-state routes, as the contract describes them, kept in memory.</summary>
    internal sealed class FakeGame
    {
        public const string Gateway = "https://gw.example.com";

        public FakeGame()
        {
            Http = new FakeHttp((req, i) => Answer(req));
        }

        public FakeHttp Http { get; }

        public JObject Sections { get; set; } = new JObject();

        public JObject Progression { get; set; }

        /// <summary>No answer at all (offline).</summary>
        public bool Offline { get; set; }

        /// <summary>The server's clock.</summary>
        public DateTimeOffset ServerTime { get; set; } = new DateTimeOffset(2026, 12, 27, 10, 0, 30, TimeSpan.Zero);

        /// <summary>Bundle pages: sections per page (null: one page with everything).</summary>
        public List<string[]> Pages { get; set; }

        /// <summary>Answers a request first; null falls through to the routes.</summary>
        public Func<HttpRequest, HttpResponse> Override { get; set; }

        public List<HttpRequest> Requests => Http.Requests;

        public string ETag => "\"ps-" + PlayerStateJson.Hash(new JObject { ["s"] = Sections, ["p"] = Progression }) + "\"";

        public IEnumerable<HttpRequest> To(string method, string pathStart)
        {
            return Requests.Where(r => r.Method == method && new Uri(r.Url).AbsolutePath.StartsWith(pathStart, StringComparison.Ordinal));
        }

        public static JObject Body(HttpRequest request)
        {
            return (JObject)PlayerStateJson.Parse(Encoding.UTF8.GetString(request.Body));
        }

        public static HttpResponse Json(int status, object body, params (string, string)[] headers)
        {
            return FakeHttp.Json(status, body is string s ? s : JToken.FromObject(body).ToString(Formatting.None), headers);
        }

        private HttpResponse Answer(HttpRequest req)
        {
            if (Offline) return HttpResponse.Failed("offline");
            var over = Override?.Invoke(req);
            if (over != null) return over;
            var uri = new Uri(req.Url);
            var path = uri.AbsolutePath;
            if (req.Method == "GET" && path == "/game/player-state")
            {
                var etag = ETag;
                var next = uri.Query.StartsWith("?next=", StringComparison.Ordinal) ? Uri.UnescapeDataString(uri.Query.Substring(6)) : null;
                if (next == null && req.Headers.TryGetValue("If-None-Match", out var inm) && inm == etag) return FakeHttp.Json(304, null, ("ETag", etag));
                var page = next == null ? 0 : int.Parse(next);
                var body = new JObject { ["product"] = "game", ["environment"] = "dev", ["server_time"] = ServerTime.ToString("o"), ["part_version"] = 3 };
                if (Pages == null)
                {
                    body["sections"] = Sections.DeepClone();
                }
                else
                {
                    var sections = new JObject();
                    foreach (var s in Pages[page])
                    {
                        var parts = s.Split(':'); // "name" or "name:from:count" (records slice)
                        var entry = (JObject)Sections[parts[0]].DeepClone();
                        if (parts.Length == 3) entry["records"] = new JArray(((JArray)entry["records"]).Skip(int.Parse(parts[1])).Take(int.Parse(parts[2])));
                        sections[parts[0]] = entry;
                    }

                    body["sections"] = sections;
                    if (page + 1 < Pages.Count) body["next"] = (page + 1).ToString();
                }

                if (Progression != null && page == 0) body["progression"] = Progression.DeepClone();
                return Json(200, body, ("ETag", etag));
            }

            if (path.StartsWith("/game/player-state/", StringComparison.Ordinal))
            {
                var section = Uri.UnescapeDataString(path.Substring("/game/player-state/".Length));
                if (req.Method == "GET")
                {
                    if (!(Sections[section] is JObject s)) return Json(404, new { error = "unknown_section", message = "no section" });
                    var o = (JObject)s.DeepClone();
                    o["server_time"] = ServerTime.ToString("o");
                    return Json(200, o);
                }

                if (req.Method == "PUT")
                {
                    var b = Body(req);
                    var current = Sections[section] as JObject;
                    var version = (long?)current?["version"] ?? 0;
                    if ((long)b["expected_version"] != version) return Json(409, new { error = "stale_version", message = "Another write came first.", current_version = version });
                    Sections[section] = new JObject { ["mode"] = "client", ["version"] = version + 1, ["value"] = b["value"] };
                    return Json(200, new { section, version = version + 1 });
                }
            }

            return Json(404, new { error = "not_found", message = req.Method + " " + path });
        }
    }

    /// <summary>A player-state store over a <see cref="FakeGame"/>, a disk cache, a device clock and a timer the test drives.</summary>
    internal sealed class PsHarness : IDisposable
    {
        public PsHarness(FakeGame game = null, string dir = null, IKeptJsonStore drafts = null, string uid = "uid-1")
        {
            // Timers and fake replies complete inline, so a test sees each save as soon as it advances the timer.
            System.Threading.SynchronizationContext.SetSynchronizationContext(null);
            Game = game ?? new FakeGame();
            _ownsDir = dir == null;
            Dir = dir ?? Path.Combine(Path.GetTempPath(), "plaiful-ps-tests", Guid.NewGuid().ToString("N"));
            Disk = new DiskCache(Dir);
            Uid = uid;
            Drafts = drafts ?? new MemoryKeptJsonStore();
            Api = FakeHttp.Client(Game.Http, new StaticTokenProvider("tok", uid, () => "fresh"));
            Store = new PlayerStateStore(new PlayerStateRestClient(Api, FakeGame.Gateway), () => Uid, "game", new PlayerStateOptions
            {
                Clock = () => Clock.Now,
                Delay = Timer.Delay,
                Drafts = Drafts,
            }, Disk);
        }

        private readonly bool _ownsDir;

        public FakeGame Game { get; }

        public string Dir { get; }

        public DiskCache Disk { get; }

        public string Uid { get; set; }

        public IKeptJsonStore Drafts { get; }

        public ApiClient Api { get; }

        public PlayerStateStore Store { get; }

        public FakeClock Clock { get; } = new FakeClock(new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));

        public ManualTimer Timer { get; } = new ManualTimer();

        /// <summary>The same disk and game, as the next launch of the app.</summary>
        public PsHarness Relaunch(IKeptJsonStore drafts = null)
        {
            Disk.Flush();
            return new PsHarness(Game, Dir, drafts ?? Drafts, Uid);
        }

        public void Dispose()
        {
            if (!_ownsDir) return; // a relaunch shares the first harness's folder
            try
            {
                Directory.Delete(Dir, true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>A game's own save class, as a game would write it (Json.NET attributes).</summary>
    public sealed class TestMap
    {
        [JsonProperty("visited")] public List<string> Visited { get; set; } = new List<string>();

        [JsonProperty("last_seen")] public string LastSeen { get; set; }

        [JsonProperty("x")] public double X { get; set; }
    }

    public sealed class TestCard
    {
        [JsonProperty("name")] public string Name { get; set; }

        [JsonProperty("level")] public int Level { get; set; }
    }

    public class PlayerStateLoadTests
    {
        internal static FakeGame Game()
        {
            var g = new FakeGame();
            g.Sections = JObject.Parse(@"{
              'map': { 'mode': 'client', 'version': 4, 'value': { 'visited': ['a','b'], 'last_seen': '2026-12-27T09:00:00Z', 'x': 0.5 } },
              'inventory': { 'mode': 'server', 'version': 9, 'value': { 'items': [ { 'id': 'herb', 'amount': 3 } ] } },
              'cards': { 'mode': 'server', 'version': 2, 'records': [ { 'id': 'c1', 'version': 1, 'value': { 'name': 'Spark', 'level': 2 } }, { 'id': 'c2', 'version': 3, 'value': { 'name': 'Ward', 'level': 5 } } ] }
            }".Replace('\'', '"'));
            g.Progression = JObject.Parse("{'tracks':{'player':{'xp':150,'level':2,'cap':50,'next_level_xp':300,'points':{'attribute_points':2}}},'curves':{'player':{'table':[0,100,300,600],'cap':50}}}".Replace('\'', '"'));
            return g;
        }

        [Fact]
        public async Task The_bundle_reads_into_the_games_own_types_and_keeps_dates_as_text()
        {
            using (var h = new PsHarness(Game()))
            {
                var changes = new List<PlayerStateChange>();
                h.Store.Changed += c => changes.Add(c);
                var r = await h.Store.LoadAsync();
                Assert.True(r.Ok, r.ToString());
                Assert.Equal(PlayerStateSource.Network, r.Value.Source);
                Assert.True(r.Value.IsCurrent);
                Assert.Equal(3L, r.Value.PartVersion);
                Assert.Equal(h.Game.ETag, r.Value.ETag);

                var map = h.Store.Get<TestMap>("map");
                Assert.Equal(new[] { "a", "b" }, map.Visited);
                Assert.Equal("2026-12-27T09:00:00Z", map.LastSeen);
                Assert.Equal(4, h.Store.VersionOf("map"));
                Assert.Equal(SectionMode.Client, h.Store.ModeOf("map"));
                Assert.Equal(SectionMode.Server, h.Store.ModeOf("inventory"));
                Assert.Equal(0, h.Store.VersionOf("nope"));
                Assert.Null(h.Store.Get<TestMap>("nope"));

                var cards = h.Store.Records<TestCard>("cards");
                Assert.Equal(new[] { "c1", "c2" }, cards.Select(c => c.Id));
                Assert.Equal("Ward", cards[1].Value.Name);
                Assert.Equal(3, cards[1].Version);
                Assert.Equal(2, h.Store.Get<List<TestCard>>("cards").Count); // a collection as a list of its values

                Assert.Equal(2, h.Store.Progression.Track("player").Level);
                Assert.Equal(2, h.Store.Progression.Track("player").PointsOf("attribute_points"));
                Assert.Single(changes);
                Assert.Equal(PlayerStateChangeReason.Load, changes[0].Reason);
                Assert.True(changes[0].Includes("map") && changes[0].Includes("cards"));

                // The device learnt the server's clock (30 s ahead).
                Assert.Equal(TimeSpan.FromSeconds(30), h.Store.Clock.Offset);
            }
        }

        [Fact]
        public async Task The_next_launch_revalidates_with_the_etag_and_a_304_serves_the_kept_copy()
        {
            using (var first = new PsHarness(Game()))
            {
                Assert.True((await first.Store.LoadAsync()).Ok);
                using (var next = first.Relaunch())
                {
                    var r = await next.Store.LoadAsync();
                    Assert.True(r.Ok, r.ToString());
                    var get = next.Game.Requests.Last();
                    Assert.Equal(next.Game.ETag, get.Headers["If-None-Match"]);
                    Assert.Equal(304, r.Status);
                    Assert.Equal(PlayerStateSource.Cache, r.Value.Source);
                    Assert.True(r.Value.IsCurrent);
                    Assert.Equal("2026-12-27T09:00:00Z", next.Store.Get<TestMap>("map").LastSeen);
                    Assert.Equal(2, next.Store.Records<TestCard>("cards").Count);
                    Assert.Equal(150, next.Store.Progression.Track("player").Xp);
                }
            }
        }

        [Fact]
        public async Task Offline_the_kept_copy_is_served_marked_as_cached_and_a_first_run_offline_fails()
        {
            using (var first = new PsHarness(Game()))
            {
                first.Game.Offline = true;
                var none = await first.Store.LoadAsync();
                Assert.False(none.Ok);
                Assert.Equal(PlayerStateErrorKind.Unavailable, PlayerStateErrors.KindOf(none.Error));

                first.Game.Offline = false;
                Assert.True((await first.Store.LoadAsync()).Ok);
                using (var next = first.Relaunch())
                {
                    next.Game.Offline = true;
                    var r = await next.Store.LoadAsync();
                    Assert.True(r.Ok, r.ToString());
                    Assert.Equal(PlayerStateSource.Cache, r.Value.Source);
                    Assert.False(r.Value.IsCurrent);
                    Assert.Equal(PlaifulErrorCode.Network, r.Value.Error.Code);
                    Assert.True(r.FromCache);
                    Assert.Equal(new[] { "a", "b" }, next.Store.Get<TestMap>("map").Visited);
                }

                using (var boot = first.Relaunch())
                {
                    Assert.True(boot.Store.TryLoadCached()); // synchronously, before any request
                    Assert.Empty(boot.Game.Requests.Skip(first.Game.Requests.Count));
                    Assert.Equal(9, boot.Store.VersionOf("inventory"));
                }
            }
        }

        [Fact]
        public async Task A_changed_bundle_answers_200_and_replaces_the_kept_copy()
        {
            using (var first = new PsHarness(Game()))
            {
                Assert.True((await first.Store.LoadAsync()).Ok);
                first.Game.Sections["inventory"] = JObject.Parse("{\"mode\":\"server\",\"version\":10,\"value\":{\"items\":[]}}");
                using (var next = first.Relaunch())
                {
                    var r = await next.Store.LoadAsync();
                    Assert.Equal(200, r.Status);
                    Assert.Equal(PlayerStateSource.Network, r.Value.Source);
                    Assert.Equal(10, next.Store.VersionOf("inventory"));
                }
            }
        }

        [Fact]
        public async Task Pages_past_4MB_are_followed_and_a_split_collection_is_joined()
        {
            var g = Game();
            g.Pages = new List<string[]> { new[] { "map", "cards:0:1" }, new[] { "cards:1:1", "inventory" } };
            using (var h = new PsHarness(g))
            {
                var r = await h.Store.LoadAsync();
                Assert.True(r.Ok, r.ToString());
                Assert.Equal(2, h.Game.Requests.Count);
                Assert.Contains("?next=1", h.Game.Requests[1].Url);
                Assert.False(h.Game.Requests[1].Headers.ContainsKey("If-None-Match"));
                Assert.Equal(new[] { "c1", "c2" }, h.Store.Records<TestCard>("cards").Select(c => c.Id));
                Assert.Equal(9, h.Store.VersionOf("inventory"));
            }
        }

        [Fact]
        public async Task Another_products_bundle_is_refused_and_the_state_is_kept_per_player()
        {
            var g = Game();
            using (var h = new PsHarness(g))
            {
                g.Override = req => req.Url.EndsWith("/game/player-state") ? FakeGame.Json(200, new { product = "other", sections = new { } }) : null;
                var wrong = await h.Store.LoadAsync();
                Assert.False(wrong.Ok);
                Assert.Equal(PlaifulErrorCode.InvalidResponse, wrong.Error.Code);
                g.Override = null;

                Assert.True((await h.Store.LoadAsync()).Ok);
                var cleared = new List<PlayerStateChange>();
                h.Store.Changed += c => cleared.Add(c);
                h.Uid = "uid-2";
                Assert.Null(h.Store.Get<TestMap>("map")); // another player's copy is never shown
                h.Store.OnUserChanged("uid-2");
                Assert.Equal(PlayerStateChangeReason.Cleared, cleared.Single().Reason);
                Assert.False(h.Store.IsLoaded);
                Assert.False(h.Store.Progression.IsLoaded);
            }
        }

        [Fact]
        public async Task Refreshing_one_section_reads_it_again()
        {
            using (var h = new PsHarness(Game()))
            {
                Assert.True((await h.Store.LoadAsync()).Ok);
                h.Game.Sections["inventory"] = JObject.Parse("{\"mode\":\"server\",\"version\":12,\"value\":{\"items\":[{\"id\":\"ore\",\"amount\":1}]}}");
                var r = await h.Store.RefreshAsync("inventory");
                Assert.True(r.Ok, r.ToString());
                Assert.Equal(12, r.Value.Version);
                Assert.Equal("ore", (string)h.Store.Get<JObject>("inventory")["items"][0]["id"]);
                Assert.EndsWith("/game/player-state/inventory", h.Game.Requests.Last().Url);
            }
        }

        [Fact]
        public void Times_are_read_as_text_or_unix_seconds_or_milliseconds()
        {
            var at = new DateTimeOffset(2026, 12, 27, 10, 0, 40, TimeSpan.Zero);
            Assert.Equal(at, PlayerStateJson.Time(new JValue("2026-12-27T10:00:40Z")));
            Assert.Equal(at, PlayerStateJson.Time(new JValue(at.ToUnixTimeSeconds())));
            Assert.Equal(at, PlayerStateJson.Time(new JValue(at.ToUnixTimeMilliseconds())));
            Assert.Null(PlayerStateJson.Time(new JValue("soon")));
            Assert.Null(PlayerStateJson.Time(null));
        }
    }

    public class SectionSaverTests
    {
        private static async Task<PsHarness> Loaded(IKeptJsonStore drafts = null)
        {
            var h = new PsHarness(PlayerStateLoadTests.Game(), drafts: drafts);
            Assert.True((await h.Store.LoadAsync()).Ok);
            return h;
        }

        private static TestMap Map(params string[] visited)
        {
            return new TestMap { Visited = visited.ToList(), LastSeen = "2026-12-27T10:00:00Z", X = 1.25 };
        }

        [Fact]
        public async Task Changes_show_at_once_and_one_save_goes_after_the_debounce_with_the_version_read()
        {
            using (var h = await Loaded())
            {
                var saver = h.Store.CreateSaver<TestMap>("map", TimeSpan.FromMilliseconds(600));
                var local = new List<PlayerStateChange>();
                h.Store.Changed += c => local.Add(c);
                saver.Set(Map("a"));
                saver.Set(Map("a", "b", "c"));
                Assert.Equal(new[] { "a", "b", "c" }, h.Store.Get<TestMap>("map").Visited); // shown before it's saved
                Assert.Equal(SectionSaveStatus.Pending, saver.Status);
                Assert.True(h.Store.Section("map").HasUnsavedChanges);
                Assert.Empty(h.Game.To("PUT", "/game/player-state/"));

                h.Timer.Advance(TimeSpan.FromMilliseconds(599));
                Assert.Empty(h.Game.To("PUT", "/game/player-state/"));
                h.Timer.Advance(TimeSpan.FromMilliseconds(1));
                var put = h.Game.To("PUT", "/game/player-state/map").Single();
                var body = FakeGame.Body(put);
                Assert.Equal(4, (long)body["expected_version"]);
                Assert.Equal(new[] { "a", "b", "c" }, body["value"]["visited"].Select(t => (string)t));
                Assert.Equal("2026-12-27T10:00:00Z", (string)body["value"]["last_seen"]);
                await Task.Yield();
                Assert.Equal(SectionSaveStatus.Saved, saver.Status);
                Assert.Equal(5, h.Store.VersionOf("map"));
                Assert.False(h.Store.Section("map").HasUnsavedChanges);
                Assert.Equal(PlayerStateChangeReason.Local, local[0].Reason);
                Assert.Equal(PlayerStateChangeReason.Save, local.Last().Reason);
                Assert.Empty(h.Drafts.Load()); // nothing left kept
            }
        }

        [Fact]
        public async Task A_save_that_lost_reloads_the_servers_copy_raises_conflict_and_never_overwrites()
        {
            using (var h = await Loaded())
            {
                var saver = h.Store.CreateSaver<TestMap>("map");
                SectionConflict<TestMap> conflict = null;
                SectionConflict storeConflict = null;
                saver.Conflict += c => conflict = c;
                h.Store.Conflict += c => storeConflict = c;
                // Another device wrote the map meanwhile.
                h.Game.Sections["map"] = JObject.Parse("{\"mode\":\"client\",\"version\":5,\"value\":{\"visited\":[\"z\"],\"x\":9}}");
                saver.Set(Map("a", "mine"));
                await saver.FlushAsync();

                Assert.Equal(SectionSaveStatus.Conflict, saver.Status);
                Assert.True(saver.IsBlocked);
                Assert.NotNull(conflict);
                Assert.Same(conflict, storeConflict);
                Assert.Equal(new[] { "a", "mine" }, conflict.Yours.Visited);
                Assert.Equal(new[] { "z" }, conflict.Server.Visited);
                Assert.Equal(5, conflict.ServerVersion);
                Assert.True(PlayerStateErrors.IsStaleVersion(conflict.Error));
                Assert.Equal(new[] { "z" }, h.Store.Get<TestMap>("map").Visited); // the device shows the server's copy
                Assert.Equal(5, h.Store.VersionOf("map"));

                var puts = h.Game.To("PUT", "/game/player-state/map").Count();
                saver.Set(Map("blind"));                     // ignored while blocked
                await saver.FlushAsync();
                Assert.Equal(puts, h.Game.To("PUT", "/game/player-state/map").Count());
                Assert.Equal(new[] { "z" }, h.Store.Get<TestMap>("map").Visited);

                saver.Resolve(Map("z", "a", "mine"));        // the game's merge, against the server's version
                await saver.FlushAsync();
                var last = FakeGame.Body(h.Game.To("PUT", "/game/player-state/map").Last());
                Assert.Equal(5, (long)last["expected_version"]);
                Assert.Equal(SectionSaveStatus.Saved, saver.Status);
                Assert.Equal(6, h.Store.VersionOf("map"));
                Assert.Equal(new[] { "z", "a", "mine" }, h.Store.Get<TestMap>("map").Visited);
            }
        }

        [Fact]
        public async Task A_save_whose_answer_was_lost_is_recognised_on_the_conflict_and_counts_as_saved()
        {
            using (var h = await Loaded())
            {
                var saver = h.Store.CreateSaver<TestMap>("map");
                var landedButLost = true;
                h.Game.Override = req =>
                {
                    if (req.Method != "PUT" || !landedButLost) return null;
                    landedButLost = false;
                    var b = FakeGame.Body(req);
                    h.Game.Sections["map"] = new JObject { ["mode"] = "client", ["version"] = 5, ["value"] = b["value"] };
                    return HttpResponse.Failed("connection reset");
                };
                var conflicts = 0;
                saver.Conflict += c => conflicts++;
                saver.Set(Map("a", "b", "c"));
                await saver.FlushAsync(); // the PUT landed, the answer didn't; the SDK retried it and got 409
                Assert.Equal(0, conflicts);
                Assert.Equal(SectionSaveStatus.Saved, saver.Status);
                Assert.Equal(5, h.Store.VersionOf("map"));
            }
        }

        [Fact]
        public async Task Offline_the_change_is_kept_across_a_restart_and_sent_by_the_next_saver()
        {
            var drafts = new MemoryKeptJsonStore();
            using (var h = await Loaded(drafts))
            {
                var saver = h.Store.CreateSaver<TestMap>("map");
                h.Game.Offline = true;
                saver.Set(Map("offline"));
                await saver.FlushAsync();
                Assert.Equal(SectionSaveStatus.Offline, saver.Status);
                Assert.True(saver.HasPendingChanges);
                Assert.Equal(new[] { "offline" }, h.Store.Get<TestMap>("map").Visited); // still shown
                var kept = drafts.Load().Single();
                Assert.Equal("map", (string)kept["section"]);
                Assert.Equal(4, (long)kept["base_version"]);
                Assert.Equal(1, h.Timer.Waiting); // a retry is scheduled
                saver.Stop();

                using (var next = h.Relaunch(drafts))
                {
                    next.Game.Offline = false;
                    Assert.True((await next.Store.LoadAsync()).Ok);
                    var again = next.Store.CreateSaver<TestMap>("map");
                    Assert.Equal(SectionSaveStatus.Pending, again.Status);
                    Assert.Equal(new[] { "offline" }, next.Store.Get<TestMap>("map").Visited);
                    next.Timer.Advance(TimeSpan.FromSeconds(1));
                    await Task.Yield();
                    Assert.Equal(SectionSaveStatus.Saved, again.Status);
                    Assert.Equal(new[] { "offline" }, next.Game.Sections["map"]["value"]["visited"].Select(t => (string)t));
                    Assert.Empty(drafts.Load());
                }
            }
        }

        [Fact]
        public async Task A_refused_value_is_dropped_and_the_next_change_saves()
        {
            using (var h = await Loaded())
            {
                var saver = h.Store.CreateSaver<TestMap>("map");
                var refuse = true;
                h.Game.Override = req => req.Method == "PUT" && refuse
                    ? FakeGame.Json(422, new { error = "invalid", message = "Doesn't fit the schema.", errors = new[] { new { path = "value.x", message = "is above 1" } } })
                    : null;
                saver.Set(Map("bad"));
                await saver.FlushAsync();
                Assert.Equal(SectionSaveStatus.Rejected, saver.Status);
                Assert.Equal(PlayerStateErrorKind.Invalid, PlayerStateErrors.KindOf(saver.LastError));
                Assert.Equal("value.x", PlayerStateErrors.Problems(saver.LastError).Single().Path);
                Assert.Equal(new[] { "a", "b" }, h.Store.Get<TestMap>("map").Visited); // back to the server's copy
                refuse = false;
                saver.Set(Map("good"));
                await saver.FlushAsync();
                Assert.Equal(SectionSaveStatus.Saved, saver.Status);
            }
        }

        [Fact]
        public async Task A_server_section_has_no_saver()
        {
            using (var h = await Loaded())
            {
                Assert.Throws<InvalidOperationException>(() => h.Store.CreateSaver<JObject>("inventory"));
            }
        }
    }

    public class ActionTests
    {
        private static readonly string Applied = @"{
            'request_id': 'REQ', 'replayed': false, 'price': { 'kind': 'gold', 'amount': 50 },
            'changed': { 'inventory': 10, 'cards': 4, 'workshop': 2 },
            'sections': { 'inventory': { 'mode': 'server', 'version': 10, 'value': { 'items': [] } } },
            'records': { 'cards': [ { 'id': 'c1', 'deleted': true }, { 'id': 'c9', 'version': 1, 'value': { 'name': 'Storm', 'level': 6 } } ] },
            'balances': { 'gold': 950, 'gems': 3 },
            'progression': { 'tracks': { 'player': { 'xp': 320, 'level': 3, 'cap': 50 } } },
            'offers': [ { 'id': 'of1', 'action': 'skill.fuse.names', 'payload': { 'names': ['A','B'] }, 'expires_at': '2026-12-27T11:00:00Z' } ],
            'minted': ['c9']
        }".Replace('\'', '"');

        private static async Task<PsHarness> Loaded()
        {
            var g = PlayerStateLoadTests.Game();
            g.Sections["workshop"] = JObject.Parse("{\"mode\":\"server\",\"version\":1,\"value\":{\"slots\":[]}}");
            var h = new PsHarness(g);
            Assert.True((await h.Store.LoadAsync()).Ok);
            return h;
        }

        [Fact]
        public async Task An_action_applies_its_sections_records_progression_and_balances()
        {
            using (var h = await Loaded())
            {
                var runner = new ActionRunner(h.Store, new MemoryKeptJsonStore(), () => h.Uid);
                IReadOnlyDictionary<string, long> balances = null;
                ProgressionLevelUp up = null;
                var changes = new List<PlayerStateChange>();
                h.Store.BalancesReceived += b => balances = b;
                h.Store.Progression.LeveledUp += u => up = u;
                h.Store.Changed += c => changes.Add(c);
                h.Game.Sections["workshop"] = JObject.Parse("{\"mode\":\"server\",\"version\":2,\"value\":{\"slots\":[\"busy\"]}}");
                h.Game.Override = req => req.Url.Contains("/game/actions/") ? FakeGame.Json(200, Applied.Replace("REQ", (string)FakeGame.Body(req)["request_id"])) : null;

                var r = await runner.RunAsync("skill.fuse", new Dictionary<string, object> { ["source"] = "c1", ["target"] = "c2" });
                Assert.True(r.Ok, r.ToString());
                var sent = FakeGame.Body(h.Game.To("POST", "/game/actions/skill.fuse").Single());
                Assert.Equal("c1", (string)sent["inputs"]["source"]);
                Assert.Equal((string)sent["request_id"], r.Value.RequestId);
                Assert.Null(sent["price"]); // the client never sends a price

                Assert.Equal(50, r.Value.Price["gold"]);
                Assert.Equal(new[] { "c9" }, r.Value.Minted);
                Assert.Equal("of1", r.Value.Offers.Single().Id);
                Assert.Equal(10, h.Store.VersionOf("inventory"));
                Assert.Empty(h.Store.Get<JObject>("inventory")["items"]);
                Assert.Equal(new[] { "c2", "c9" }, h.Store.Records<TestCard>("cards").Select(c => c.Id));
                Assert.Equal(4, h.Store.VersionOf("cards"));
                Assert.Equal(950, balances["gold"]);
                Assert.Equal(3, up.To);
                Assert.Equal(2, up.From);
                Assert.Contains(changes, c => c.Reason == PlayerStateChangeReason.Action && c.Includes("inventory") && c.Includes("cards"));

                // "workshop" changed without its value: it's read again.
                await Task.Yield();
                Assert.Single(h.Game.To("GET", "/game/player-state/workshop"));
                Assert.Equal(2, h.Store.VersionOf("workshop"));
                Assert.Equal("busy", (string)h.Store.Get<JObject>("workshop")["slots"][0]);
                Assert.Empty(runner.Pending);
            }
        }

        [Fact]
        public async Task An_unanswered_action_keeps_its_request_id_and_the_retry_replays_it()
        {
            using (var h = await Loaded())
            {
                var kept = new MemoryKeptJsonStore();
                var runner = new ActionRunner(h.Store, kept, () => h.Uid);
                var inputs = new Dictionary<string, object> { ["blueprint"] = "bp-1", ["count"] = 2 };
                h.Game.Offline = true;
                var first = await runner.RunAsync("craft.start", inputs);
                Assert.False(first.Ok);
                Assert.Equal(PlayerStateErrorKind.Unavailable, PlayerStateErrors.KindOf(first.Error));
                var ids = h.Game.To("POST", "/game/actions/").Select(q => (string)FakeGame.Body(q)["request_id"]).Distinct().ToList();
                Assert.Single(ids); // the SDK's own retries used one id
                var pending = runner.Pending.Single();
                Assert.Equal(ids[0], pending.RequestId);
                Assert.Equal("craft.start", pending.ActionId);
                Assert.Equal(ids[0], (string)kept.Load().Single()["request_id"]); // kept on disk

                // The app restarts; the player taps again with the same inputs (keys in another order).
                var relaunched = new ActionRunner(h.Store, kept, () => h.Uid);
                h.Game.Offline = false;
                h.Game.Override = req => req.Url.Contains("/game/actions/")
                    ? FakeGame.Json(200, new { request_id = (string)FakeGame.Body(req)["request_id"], replayed = true, changed = new { } })
                    : null;
                var again = await relaunched.RunAsync("craft.start", new JObject { ["count"] = 2, ["blueprint"] = "bp-1" });
                Assert.True(again.Ok, again.ToString());
                Assert.Equal(ids[0], (string)FakeGame.Body(h.Game.Requests.Last())["request_id"]);
                Assert.True(again.Value.Replayed);
                Assert.Empty(relaunched.Pending);
                Assert.Empty(kept.Load());

                // Different inputs are a new intent: a new id.
                await relaunched.RunAsync("craft.start", new Dictionary<string, object> { ["blueprint"] = "bp-2" });
                Assert.NotEqual(ids[0], (string)FakeGame.Body(h.Game.Requests.Last())["request_id"]);
            }
        }

        [Fact]
        public async Task A_given_request_id_is_used_and_a_refusal_forgets_it()
        {
            using (var h = await Loaded())
            {
                var runner = new ActionRunner(h.Store, new MemoryKeptJsonStore(), () => h.Uid);
                h.Game.Override = req => req.Url.Contains("/game/actions/")
                    ? FakeGame.Json(402, new { error = "insufficient", message = "Not enough gold.", kind = "gold", need = 500, have = 120 })
                    : null;
                var r = await runner.RunAsync("skill.remove", new { slot = 2 }, "my-intent-1");
                Assert.False(r.Ok);
                Assert.Equal("my-intent-1", (string)FakeGame.Body(h.Game.Requests.Last())["request_id"]);
                Assert.Equal(PlayerStateErrorKind.Insufficient, PlayerStateErrors.KindOf(r.Error));
                Assert.True(PlayerStateErrors.IsInsufficient(r.Error));
                var shortfall = PlayerStateErrors.Shortfall(r.Error);
                Assert.Equal("gold", shortfall.Kind);
                Assert.Equal(500, shortfall.Need);
                Assert.Equal(120, shortfall.Have);
                Assert.Empty(runner.Pending); // the server answered: the id isn't kept
            }
        }

        [Fact]
        public async Task Refusals_are_typed()
        {
            using (var h = await Loaded())
            {
                var runner = new ActionRunner(h.Store, new MemoryKeptJsonStore(), () => h.Uid);
                async Task<PlaifulError> Refused(int status, object body)
                {
                    h.Game.Override = req => req.Url.Contains("/game/actions/") ? FakeGame.Json(status, body) : null;
                    var r = await runner.RunAsync("skill.replace", new { slot = 1 });
                    Assert.False(r.Ok);
                    return r.Error;
                }

                var pre = await Refused(409, new { error = "precondition_failed", message = "Can't.", failed = new object[] { "owns", new { check = "level_at_least" } } });
                Assert.Equal(PlayerStateErrorKind.PreconditionFailed, PlayerStateErrors.KindOf(pre));
                Assert.Equal(new[] { "owns", "level_at_least" }, PlayerStateErrors.FailedChecks(pre));
                var rate = await Refused(429, new { error = "rate_limited", message = "Slow down." });
                Assert.Equal(PlayerStateErrorKind.RateLimited, PlayerStateErrors.KindOf(rate));
                Assert.True(PlayerStateErrors.IsRateLimited(rate));
                Assert.Single(runner.Pending); // a 429 may pass: the id is kept for the retry
                runner.Forget(runner.Pending[0].RequestId);
                var input = await Refused(400, new { error = "invalid_input", message = "Bad.", errors = new[] { new { path = "inputs.slot", message = "is above 4" } } });
                Assert.Equal(PlayerStateErrorKind.InvalidInput, PlayerStateErrors.KindOf(input));
                Assert.Equal("inputs.slot", PlayerStateErrors.Problems(input)[0].Path);
                Assert.Equal(PlayerStateErrorKind.UnknownAction, PlayerStateErrors.KindOf(await Refused(404, new { error = "unknown_action" })));
                Assert.Equal(PlayerStateErrorKind.NotDeclared, PlayerStateErrors.KindOf(await Refused(409, new { error = "not_declared" })));
                Assert.Equal(PlayerStateErrorKind.WalletRequired, PlayerStateErrors.KindOf(await Refused(409, new { error = "wallet_required" })));
                Assert.Equal(PlayerStateErrorKind.RequestReused, PlayerStateErrors.KindOf(await Refused(409, new { error = "request_reused" })));
                Assert.Equal(PlayerStateErrorKind.Busy, PlayerStateErrors.KindOf(await Refused(409, new { error = "busy" })));
                Assert.Equal(PlayerStateErrorKind.NotProvisioned, PlayerStateErrors.KindOf(await Refused(404, new { error = "player_state_not_provisioned" })));
            }
        }

        [Fact]
        public async Task Bad_requests_are_refused_before_anything_is_sent()
        {
            using (var h = await Loaded())
            {
                var runner = new ActionRunner(h.Store, new MemoryKeptJsonStore(), () => h.Uid);
                var before = h.Game.Requests.Count;
                Assert.Equal(PlayerStateErrorKind.InvalidInput, PlayerStateErrors.KindOf((await runner.RunAsync("Skill Fuse")).Error));
                Assert.Equal(PlayerStateErrorKind.InvalidInput, PlayerStateErrors.KindOf((await runner.RunAsync("skill.fuse", new[] { 1, 2 })).Error));
                Assert.Equal(PlayerStateErrorKind.InvalidInput, PlayerStateErrors.KindOf((await runner.RunAsync("skill.fuse", null, "has spaces")).Error));
                h.Uid = null;
                Assert.Equal(PlayerStateErrorKind.Unauthorized, PlayerStateErrors.KindOf((await runner.RunAsync("skill.fuse")).Error));
                Assert.Equal(before, h.Game.Requests.Count);
            }
        }

        [Fact]
        public async Task An_actions_rewards_are_read_from_the_answer()
        {
            using (var h = await Loaded())
            {
                var runner = new ActionRunner(h.Store, new MemoryKeptJsonStore(), () => h.Uid);
                h.Game.Override = req => req.Url.Contains("/game/actions/")
                    ? FakeGame.Json(200, new
                    {
                        request_id = (string)FakeGame.Body(req)["request_id"], replayed = false, changed = new { },
                        balances = new { gold = 140 },
                        rewards = new object[]
                        {
                            new { xp = 25, currencies = new { gold = 40 }, items = new object[] { new { id = "ember_shard", amount = 2 } } },
                            new { xp = new { player = 10, mining = 5 }, currencies = new { }, items = new object[0] },
                        },
                    })
                    : null;
                var r = await runner.RunAsync("dungeon.pickup", new { chest = "c-7" });
                Assert.True(r.Ok, r.ToString());
                Assert.Equal(2, r.Value.Rewards.Count);
                Assert.Equal(25, r.Value.Rewards[0].Xp["xp"]);
                Assert.Equal(40, r.Value.Rewards[0].Currencies["gold"]);
                Assert.Equal("ember_shard", (string)r.Value.Rewards[0].Items.Single()["id"]);
                Assert.Equal(5, r.Value.Rewards[1].Xp["mining"]);
                Assert.Empty(r.Value.Rewards[1].Currencies);

                // No rewards in the answer: an empty list, never null.
                h.Game.Override = req => req.Url.Contains("/game/actions/")
                    ? FakeGame.Json(200, new { request_id = (string)FakeGame.Body(req)["request_id"], replayed = false, changed = new { } })
                    : null;
                var none = await runner.RunAsync("dungeon.pickup", new { chest = "c-8" });
                Assert.True(none.Ok, none.ToString());
                Assert.Empty(none.Value.Rewards);
            }
        }

        [Fact]
        public async Task Already_claimed_is_typed_with_its_claim_id_and_the_request_id_is_forgotten()
        {
            using (var h = await Loaded())
            {
                var runner = new ActionRunner(h.Store, new MemoryKeptJsonStore(), () => h.Uid);
                h.Game.Override = req => req.Url.Contains("/game/actions/")
                    ? FakeGame.Json(409, new { error = "already_claimed", message = "Paid before.", claim_id = "onboarding.reward:step-3" })
                    : null;
                var r = await runner.RunAsync("onboarding.reward", new { step = 3 });
                Assert.False(r.Ok);
                Assert.Equal(PlayerStateErrorKind.AlreadyClaimed, PlayerStateErrors.KindOf(r.Error));
                Assert.True(PlayerStateErrors.IsAlreadyClaimed(r.Error));
                Assert.Equal("onboarding.reward:step-3", PlayerStateErrors.ClaimId(r.Error));
                Assert.Empty(runner.Pending); // done: nothing to retry
            }
        }
    }

    public class PlayerStateErrorFieldTests
    {
        private static PlaifulError Answer(int status, string json)
        {
            return ApiClient.ErrorFrom(new HttpResponse(status, Encoding.UTF8.GetBytes(json.Replace('\'', '"'))));
        }

        [Fact]
        public void Insufficient_reads_kind_need_and_have_from_the_top_of_the_body()
        {
            var e = Answer(402, "{'error':'insufficient','message':'Not enough gold.','kind':'gold','need':500,'have':120}");
            Assert.Equal("insufficient", e.ServerCode);
            Assert.Equal("gold", (string)e.Details["kind"]); // Details is the whole body: the flat fields are on it
            var s = PlayerStateErrors.Shortfall(e);
            Assert.Equal("gold", s.Kind);
            Assert.Equal(500, s.Need);
            Assert.Equal(120, s.Have);
        }

        [Fact]
        public void Stale_version_reads_current_version()
        {
            var e = Answer(409, "{'error':'stale_version','message':'Another write came first.','current_version':7}");
            Assert.Equal(PlayerStateErrorKind.StaleVersion, PlayerStateErrors.KindOf(e));
            Assert.Equal(7, PlayerStateErrors.CurrentVersion(e));
        }

        [Fact]
        public void Invalid_and_invalid_input_read_errors()
        {
            var invalid = Answer(422, "{'error':'invalid','message':'Schema.','errors':[{'path':'value.hp','message':'must be a number'}]}");
            Assert.Equal(PlayerStateErrorKind.Invalid, PlayerStateErrors.KindOf(invalid));
            Assert.Equal("value.hp", PlayerStateErrors.Problems(invalid).Single().Path);
            Assert.Equal("must be a number", PlayerStateErrors.Problems(invalid).Single().Message);
            var input = Answer(400, "{'error':'invalid_input','message':'Bad.','errors':[{'path':'inputs.slot','message':'is above 4'}]}");
            Assert.Equal(PlayerStateErrorKind.InvalidInput, PlayerStateErrors.KindOf(input));
            Assert.Equal("inputs.slot", PlayerStateErrors.Problems(input).Single().Path);
        }

        [Fact]
        public void Precondition_failed_reads_failed()
        {
            var e = Answer(409, "{'error':'precondition_failed','message':'Can\\u0027t.','failed':[{'index':0,'check':'owns','message':'no such card'},{'read':'level','message':'too low'}]}");
            Assert.Equal(PlayerStateErrorKind.PreconditionFailed, PlayerStateErrors.KindOf(e));
            var failed = PlayerStateErrors.FailedChecks(e);
            Assert.Equal(2, failed.Count);
            Assert.Equal("owns", failed[0]);
        }

        [Fact]
        public void On_cooldown_reads_until_and_too_fast_reads_finish_after()
        {
            var cool = Answer(409, "{'error':'on_cooldown','message':'Resting.','until':'2026-12-29T10:05:00Z'}");
            Assert.Equal(PlayerStateErrorKind.OnCooldown, PlayerStateErrors.KindOf(cool));
            Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 5, 0, TimeSpan.Zero), PlayerStateErrors.CooldownUntil(cool));
            var fast = Answer(409, "{'error':'too_fast','message':'Too soon.','finish_after':'2026-12-29T10:00:30Z'}");
            Assert.Equal(PlayerStateErrorKind.TooFast, PlayerStateErrors.KindOf(fast));
            Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 0, 30, TimeSpan.Zero), PlayerStateErrors.FinishAfter(fast));
        }

        [Fact]
        public void Already_claimed_reads_claim_id()
        {
            var e = Answer(409, "{'error':'already_claimed','message':'Paid before.','claim_id':'clm-42'}");
            Assert.Equal(PlayerStateErrorKind.AlreadyClaimed, PlayerStateErrors.KindOf(e));
            Assert.True(PlayerStateErrors.IsAlreadyClaimed(e));
            Assert.Equal("clm-42", PlayerStateErrors.ClaimId(e));
            Assert.Null(PlayerStateErrors.ClaimId(Answer(409, "{'error':'busy'}")));
        }

        [Fact]
        public void The_old_nested_extra_shape_still_reads()
        {
            var poor = Answer(402, "{'error':'insufficient','message':'Not enough gold.','extra':{'kind':'gold','need':500,'have':120}}");
            var s = PlayerStateErrors.Shortfall(poor);
            Assert.Equal("gold", s.Kind);
            Assert.Equal(500, s.Need);
            Assert.Equal(120, s.Have);
            Assert.Equal(7, PlayerStateErrors.CurrentVersion(Answer(409, "{'error':'stale_version','extra':{'current_version':7}}")));
            Assert.Equal("value.hp", PlayerStateErrors.Problems(Answer(422, "{'error':'invalid','extra':{'errors':[{'path':'value.hp','message':'x'}]}}")).Single().Path);
            Assert.Equal(new[] { "owns" }, PlayerStateErrors.FailedChecks(Answer(409, "{'error':'precondition_failed','extra':{'failed':[{'check':'owns'}]}}")));
            Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 5, 0, TimeSpan.Zero), PlayerStateErrors.CooldownUntil(Answer(409, "{'error':'on_cooldown','extra':{'until':'2026-12-29T10:05:00Z'}}")));
            Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 0, 30, TimeSpan.Zero), PlayerStateErrors.FinishAfter(Answer(409, "{'error':'too_fast','extra':{'finish_after':'2026-12-29T10:00:30Z'}}")));
            Assert.Equal("clm-42", PlayerStateErrors.ClaimId(Answer(409, "{'error':'already_claimed','extra':{'claim_id':'clm-42'}}")));
        }

        [Fact]
        public void A_flat_field_wins_over_the_same_one_under_extra()
        {
            var e = Answer(409, "{'error':'stale_version','current_version':9,'extra':{'current_version':7}}");
            Assert.Equal(9, PlayerStateErrors.CurrentVersion(e));
        }
    }

    public class AttemptTests
    {
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero);

        private static (PsHarness H, AttemptOutbox Outbox, AttemptRunner Runner, MemoryKeptJsonStore Kept) Make(MemoryKeptJsonStore kept = null, PsHarness h = null)
        {
            h = h ?? new PsHarness(PlayerStateLoadTests.Game());
            kept = kept ?? new MemoryKeptJsonStore();
            var outbox = new AttemptOutbox(h.Store, kept, () => h.Uid);
            return (h, outbox, new AttemptRunner(h.Store, outbox, () => h.Uid, new AttemptRunnerOptions { Delay = h.Timer.Delay }), kept);
        }

        private static HttpResponse Started(HttpRequest req)
        {
            // The server's clock is 30 s ahead of the device's; the minigame takes at least 10 s.
            return FakeGame.Json(200, new
            {
                attempt_id = "att-1", finish_after = "2026-12-27T10:00:40Z", expires_at = "2026-12-27T10:10:30Z", min_duration_ms = 10000,
                server_time = "2026-12-27T10:00:30Z", reused = false, reward = new { currencies = new { gold = 12 }, items = new[] { new { id = "herb", amount = 2 } } },
            });
        }

        private static HttpResponse Paid(HttpRequest req)
        {
            return FakeGame.Json(200, new
            {
                result = "paid", rewards = new { currencies = new { gold = 12 }, xp = new { player = 5 } }, changed = new { },
                balances = new { gold = 112 }, progression = new { tracks = new { player = new { xp = 155, level = 2 } } },
                cooldown_until = "2026-12-27T10:30:30Z", server_time = "2026-12-27T10:00:45Z", replayed = false,
            });
        }

        [Fact]
        public async Task An_attempt_carries_its_finish_time_on_the_devices_clock()
        {
            var (h, _, runner, _) = Make();
            using (h)
            {
                h.Game.Override = req => req.Url.EndsWith("/game/attempts/start") ? Started(req) : null;
                var r = await runner.StartAsync("harvest", "node-7");
                Assert.True(r.Ok, r.ToString());
                var body = FakeGame.Body(h.Game.Requests.Last());
                Assert.Equal("harvest", (string)body["kind"]);
                Assert.Equal("node-7", (string)body["target_id"]);
                Assert.False(string.IsNullOrEmpty((string)body["request_id"]));
                var a = r.Value;
                Assert.Equal("att-1", a.Id);
                Assert.Equal(T0.AddSeconds(10).AddMilliseconds(100), a.FinishAfter); // 10:00:40 server = 10:00:10 device, plus the margin
                Assert.Equal(T0.AddMinutes(10), a.ExpiresAt);
                Assert.Equal(TimeSpan.FromSeconds(10), a.MinDuration);
                Assert.Equal(12, a.Reward.Currencies["gold"]);
                Assert.False(a.CanFinish(T0));
                Assert.Equal(TimeSpan.FromMilliseconds(10100), a.Remaining(T0));
            }
        }

        [Fact]
        public async Task A_win_before_the_minimum_time_is_refused_here_and_nothing_is_sent()
        {
            var (h, outbox, runner, _) = Make();
            using (h)
            {
                h.Game.Override = req => req.Url.EndsWith("/game/attempts/start") ? Started(req) : null;
                var a = (await runner.StartAsync("harvest", "node-7")).Value;
                var before = h.Game.Requests.Count;
                var early = await runner.FinishAsync(a, true);
                Assert.False(early.Ok);
                Assert.True(PlayerStateErrors.IsTooFast(early.Error));
                Assert.Equal(before, h.Game.Requests.Count);
                Assert.Equal(0, outbox.Count);
            }
        }

        [Fact]
        public async Task Finish_when_allowed_keeps_the_finish_first_waits_then_applies_the_result()
        {
            var (h, outbox, runner, kept) = Make();
            using (h)
            {
                Assert.True((await h.Store.LoadAsync()).Ok);
                IReadOnlyDictionary<string, long> balances = null;
                h.Store.BalancesReceived += b => balances = b;
                h.Game.Override = req => req.Url.EndsWith("/game/attempts/start") ? Started(req) : req.Url.EndsWith("/game/attempts/finish") ? Paid(req) : null;
                var a = (await runner.StartAsync("harvest", "node-7")).Value;
                var finishing = runner.FinishWhenAllowedAsync(a, true);
                Assert.False(finishing.IsCompleted);
                Assert.True(outbox.Contains("att-1"));                    // kept before the wait: sent even if the game closes
                Assert.Equal("att-1", (string)kept.Load().Single()["attempt_id"]);
                Assert.Empty(h.Game.To("POST", "/game/attempts/finish"));

                h.Clock.Advance(TimeSpan.FromMilliseconds(10100));
                h.Timer.Advance(TimeSpan.FromMilliseconds(10100));
                var r = await finishing;
                Assert.True(r.Ok, r.ToString());
                Assert.False(r.Value.Queued);
                Assert.True(r.Value.Paid);
                Assert.Equal(12, r.Value.Rewards.Currencies["gold"]);
                Assert.Equal(5, r.Value.Rewards.Xp["player"]);
                Assert.Equal(T0.AddMilliseconds(10100).AddMinutes(29).AddSeconds(45), r.Value.CooldownUntil); // 10:30:30 server; answered at 10:00:45 server, 10:00:10.1 device
                var finish = FakeGame.Body(h.Game.To("POST", "/game/attempts/finish").Single());
                Assert.Equal("att-1", (string)finish["attempt_id"]);
                Assert.True((bool)finish["success"]);
                Assert.Equal(112, balances["gold"]);
                Assert.Equal(155, h.Store.Progression.Track("player").Xp);
                Assert.Equal(0, outbox.Count);
                Assert.Empty(kept.Load());
            }
        }

        [Fact]
        public async Task An_unanswered_finish_is_queued_kept_across_a_restart_and_replayed()
        {
            var kept = new MemoryKeptJsonStore();
            var (h, outbox, runner, _) = Make(kept);
            using (h)
            {
                h.Game.Override = req => req.Url.EndsWith("/game/attempts/start") ? Started(req) : null;
                var a = (await runner.StartAsync("lockpick", "chest-3")).Value;
                h.Clock.Advance(TimeSpan.FromSeconds(11));
                h.Game.Offline = true;
                var r = await runner.FinishAsync(a, true);
                Assert.True(r.Ok, r.ToString());
                Assert.True(r.Value.Queued);
                Assert.True(outbox.IsBackingOff);

                // The next launch: a new outbox over the same store sends it.
                var (_, outbox2, _, _) = Make(kept, h);
                Assert.True(outbox2.Contains("att-1"));
                h.Game.Offline = false;
                h.Game.Override = req => req.Url.EndsWith("/game/attempts/finish") ? Paid(req) : null;
                AttemptResult later = null;
                outbox2.Finished += (item, result) => later = result;
                var f = await outbox2.FlushAsync();
                Assert.Equal(1, f.Sent);
                Assert.True(later.Paid);
                Assert.Equal(0, outbox2.Count);
                var sent = h.Game.To("POST", "/game/attempts/finish").Select(q => (string)FakeGame.Body(q)["attempt_id"]).Distinct();
                Assert.Equal(new[] { "att-1" }, sent);
            }
        }

        [Fact]
        public async Task A_kept_finish_is_not_sent_before_it_is_due_and_an_expired_one_is_dropped()
        {
            var (h, outbox, runner, _) = Make();
            using (h)
            {
                h.Game.Override = req => req.Url.EndsWith("/game/attempts/start") ? Started(req) : null;
                var a = (await runner.StartAsync("harvest", "node-7")).Value;
                Assert.True(outbox.Queue(a, true).Ok);
                Assert.Equal(a.FinishAfter.ToUnixTimeMilliseconds(), outbox.NextDueMs(h.Uid));
                var notYet = await outbox.FlushAsync();
                Assert.Equal(0, notYet.Sent);
                Assert.Empty(h.Game.To("POST", "/game/attempts/finish"));

                h.Clock.Advance(TimeSpan.FromMinutes(20));
                h.Game.Override = req => req.Url.EndsWith("/game/attempts/finish") ? FakeGame.Json(410, new { error = "attempt_expired", message = "Too late." }) : null;
                PlaifulError dropped = null;
                outbox.Dropped += (item, e) => dropped = e;
                var f = await outbox.FlushAsync();
                Assert.Equal(1, f.Dropped);
                Assert.Equal(PlayerStateErrorKind.AttemptExpired, PlayerStateErrors.KindOf(dropped));
                Assert.Equal(0, outbox.Count);
            }
        }

        [Fact]
        public async Task Start_refusals_are_typed_with_the_cooldown()
        {
            var (h, _, runner, _) = Make();
            using (h)
            {
                h.Game.Override = req => FakeGame.Json(409, new { error = "on_cooldown", message = "Wait.", until = "2026-12-27T10:05:00Z" });
                var r = await runner.StartAsync("harvest", "node-7");
                Assert.True(PlayerStateErrors.IsOnCooldown(r.Error));
                Assert.Equal(new DateTimeOffset(2026, 12, 27, 10, 5, 0, TimeSpan.Zero), PlayerStateErrors.CooldownUntil(r.Error));
                h.Game.Override = req => FakeGame.Json(429, new { error = "backstop_reached", message = "Enough for this hour." });
                Assert.Equal(PlayerStateErrorKind.BackstopReached, PlayerStateErrors.KindOf((await runner.StartAsync("harvest", "node-7")).Error));
            }
        }
    }

    public class ProgressionTests
    {
        private static (PsHarness H, ProgressionOutbox Outbox, ProgressionRunner Runner) Make(MemoryKeptJsonStore kept = null, PsHarness h = null)
        {
            h = h ?? new PsHarness(PlayerStateLoadTests.Game());
            var outbox = new ProgressionOutbox(h.Store, kept ?? new MemoryKeptJsonStore(), () => h.Uid);
            return (h, outbox, new ProgressionRunner(h.Store, outbox, () => h.Uid));
        }

        private static HttpResponse Committed(HttpRequest req, int xp, int level)
        {
            return FakeGame.Json(200, new
            {
                results = new object[]
                {
                    new { index = 0, type = "quest", result = "paid", rewards = new { xp = new { player = 200 }, currencies = new { gold = 40 } } },
                    new { index = 1, type = "harvest", result = "refused", reason = "already_claimed" },
                },
                progression = new { tracks = new { player = new { xp, level, cap = 50, next_level_xp = 600 } } },
                balances = new { gold = 140 },
            });
        }

        [Fact]
        public async Task A_per_key_track_reads_its_key_from_the_servers_keys_map()
        {
            var (h, _, runner) = Make();
            using (h)
            {
                h.Game.Override = req => req.Url.EndsWith("/game/progression")
                    ? FakeGame.Json(200, "{\"tracks\":{\"innate_skill\":{\"per_key\":true,\"keys\":{\"innate_battle_instinct\":{\"xp\":60,\"level\":4,\"cap\":50,\"next_level_xp\":100}}}}}")
                    : null;
                var r = await runner.LoadAsync();
                Assert.True(r.Ok, r.ToString());
                var one = runner.Store.Track("innate_skill", "innate_battle_instinct");
                Assert.NotNull(one);
                Assert.Equal(60, one.Xp);
                Assert.Equal(4, one.Level);
                Assert.Equal(50, one.Cap);
                Assert.Null(runner.Store.Track("innate_skill", "innate_foraging"));
            }
        }

        [Fact]
        public async Task Load_reads_tracks_and_curves()
        {
            var (h, _, runner) = Make();
            using (h)
            {
                h.Game.Override = req => req.Url.EndsWith("/game/progression")
                    ? FakeGame.Json(200, "{\"tracks\":{\"player\":{\"xp\":150,\"level\":2,\"cap\":50,\"next_level_xp\":300,\"points\":4},\"rune#fire\":{\"xp\":10,\"level\":1}},\"curves\":{\"player\":{\"table\":[0,100,300,600],\"cap\":50},\"rune\":{\"formula\":{\"base\":50,\"exponent\":1.5,\"round\":\"floor\"},\"cap\":10}}}")
                    : null;
                var r = await runner.LoadAsync();
                Assert.True(r.Ok, r.ToString());
                Assert.Equal(PlayerStateSource.Network, r.Value.Source);
                var player = runner.Store.Track("player");
                Assert.Equal(150, player.Xp);
                Assert.Equal(300, player.NextLevelXp);
                Assert.Equal(4, player.PointsOf("points"));
                Assert.Equal(1, runner.Store.Track("rune", "fire").Level);
                var table = runner.Store.Curve("player");
                Assert.Equal(0, table.XpForLevel(1));
                Assert.Equal(300, table.XpForLevel(3));
                Assert.Null(table.XpForLevel(5)); // past the table
                Assert.Equal(3, table.LevelForXp(350));
                var formula = runner.Store.Curve("rune#fire"); // a per-key track uses its track's curve
                Assert.Equal(50, formula.XpForLevel(2));
                Assert.Equal(141, formula.XpForLevel(3)); // 50 × 2^1.5 = 141.4, floored
                Assert.Null(formula.XpForLevel(11));
                Assert.Equal(2, formula.LevelForXp(140));

                // Offline: the device's copy, with the error.
                h.Game.Offline = true;
                var cached = await runner.LoadAsync();
                Assert.True(cached.Ok);
                Assert.Equal(PlayerStateSource.Cache, cached.Value.Source);
                Assert.NotNull(cached.Value.Error);
            }
        }

        [Fact]
        public async Task A_commit_applies_each_events_result_and_raises_level_up()
        {
            var (h, outbox, runner) = Make();
            using (h)
            {
                Assert.True((await h.Store.LoadAsync()).Ok); // player is level 2
                var ups = new List<ProgressionLevelUp>();
                IReadOnlyDictionary<string, long> balances = null;
                h.Store.Progression.LeveledUp += u => ups.Add(u);
                h.Store.BalancesReceived += b => balances = b;
                h.Game.Override = req => req.Url.EndsWith("/game/progression/commit") ? Committed(req, 350, 3) : null;
                var r = await runner.CommitAsync(new[]
                {
                    new ProgressionEvent("quest", new Dictionary<string, object> { ["quest_id"] = "q-9" }),
                    new ProgressionEvent("harvest", new { target_id = "node-7" }),
                });
                Assert.True(r.Ok, r.ToString());
                Assert.False(r.Value.Queued);
                var body = FakeGame.Body(h.Game.Requests.Last());
                Assert.Equal(r.Value.RequestId, (string)body["request_id"]);
                Assert.Equal("quest", (string)body["events"][0]["type"]);
                Assert.Equal("q-9", (string)body["events"][0]["quest_id"]);
                Assert.Equal("node-7", (string)body["events"][1]["target_id"]);
                Assert.Equal(2, r.Value.Results.Count);
                Assert.Equal(200, r.Value.Results[0].Rewards.Xp["player"]);
                Assert.Equal("already_claimed", r.Value.Results[1].Reason);
                Assert.Equal(140, balances["gold"]);
                var up = ups.Single();
                Assert.Equal("player", up.TrackId);
                Assert.Equal(2, up.From);
                Assert.Equal(3, up.To);
                Assert.Equal(0, outbox.Count);
            }
        }

        [Fact]
        public async Task An_unanswered_commit_is_queued_and_resent_with_the_same_request_id()
        {
            var kept = new MemoryKeptJsonStore();
            var (h, outbox, runner) = Make(kept);
            using (h)
            {
                h.Game.Offline = true;
                var r = await runner.CommitAsync(new[] { new ProgressionEvent("dungeon", new { run_id = "r-1" }) });
                Assert.True(r.Ok, r.ToString());
                Assert.True(r.Value.Queued);
                var id = r.Value.RequestId;
                Assert.Equal(id, (string)kept.Load().Single()["request_id"]);

                var queued = runner.QueueCommit(new[] { new ProgressionEvent("quest", new { quest_id = "q-1" }) });
                Assert.True(queued.Ok);

                // The next launch sends both, oldest first, each with its own kept id.
                var (_, outbox2, _) = Make(kept, h);
                h.Game.Offline = false;
                h.Game.Override = req => req.Url.EndsWith("/game/progression/commit") ? Committed(req, 160, 2) : null;
                var f = await outbox2.FlushAsync();
                Assert.Equal(2, f.Sent);
                var ids = h.Game.To("POST", "/game/progression/commit").Select(q => (string)FakeGame.Body(q)["request_id"]).Distinct().ToList();
                Assert.Equal(new[] { id, queued.Value }, ids);
                Assert.Empty(kept.Load());
            }
        }

        [Fact]
        public async Task A_refused_commit_is_dropped_and_a_bad_event_is_never_kept()
        {
            var (h, outbox, runner) = Make();
            using (h)
            {
                Assert.False(runner.QueueCommit(new ProgressionEvent[0]).Ok);
                Assert.False(runner.QueueCommit(new[] { new ProgressionEvent("Not A Type") }).Ok);
                Assert.Equal(0, outbox.Count);

                h.Game.Override = req => FakeGame.Json(400, new { error = "invalid_input", message = "Unknown event type.", errors = new[] { new { path = "events[0].type", message = "not declared" } } });
                var r = await runner.CommitAsync(new[] { new ProgressionEvent("mystery") });
                Assert.False(r.Ok);
                Assert.Equal(PlayerStateErrorKind.InvalidInput, PlayerStateErrors.KindOf(r.Error));
                Assert.Equal(0, outbox.Count);
            }
        }
    }

    public class KeptJsonStoreTests
    {
        [Fact]
        public void A_kept_file_round_trips_dates_as_text_and_a_damaged_file_reads_as_empty()
        {
            var dir = Path.Combine(Path.GetTempPath(), "plaiful-kept-tests", Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(dir, "x.json");
                var store = new FileKeptJsonStore(path);
                store.Save(new[] { new JObject { ["at"] = "2026-12-27T10:00:00Z", ["n"] = 1 } });
                var back = new FileKeptJsonStore(path).Load().Single();
                Assert.Equal(JTokenType.String, back["at"].Type);
                Assert.Equal("2026-12-27T10:00:00Z", (string)back["at"]);
                File.WriteAllText(path, "{ not json");
                Assert.Empty(new FileKeptJsonStore(path).Load());
                store.Save(new JObject[0]);
                Assert.False(File.Exists(path));
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, true);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
