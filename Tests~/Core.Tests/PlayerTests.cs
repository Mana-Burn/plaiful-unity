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
    internal static class Profiles
    {
        public const string Api = "https://api.example.com";

        public static JObject Profile(long version = 1, JObject clientState = null, Action<JObject> edit = null)
        {
            var p = new JObject
            {
                ["player_id"] = "uid-1",
                ["product"] = "contact",
                ["auth_project_id"] = "contact-fb",
                ["schema_version"] = 1,
                ["profile_version"] = version,
                ["display_name"] = "Player",
                ["preferences"] = new JObject(),
                ["client_state"] = clientState ?? new JObject(),
            };
            edit?.Invoke(p);
            return p;
        }

        public static string Reply(long version = 1, JObject clientState = null, Action<JObject> edit = null)
        {
            return new JObject { ["profile"] = Profile(version, clientState, edit) }.ToString();
        }

        public static PlayerProfile Model(long version, JObject clientState = null)
        {
            return PlayerProfile.Read(JObject.Parse(Reply(version, clientState)), null, null, null);
        }

        public static ProfileClient Client(FakeHttp http, StaticTokenProvider tokens = null, List<TimeSpan> delays = null)
        {
            var api = FakeHttp.Client(http, tokens ?? new StaticTokenProvider("old-token", "uid-1", () => "fresh-token"), null, delays);
            return new ProfileClient(api, Api + "/", () => "uid-1", "contact", "contact-fb");
        }
    }

    public class ProfileClientTests
    {
        public ProfileClientTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        [Fact]
        public async Task A_first_login_gets_404_profile_not_found_then_posts_an_empty_profile()
        {
            var http = new FakeHttp(FakeHttp.Json(404, "{\"error\":\"profile_not_found\"}"), FakeHttp.Json(201, Profiles.Reply()));
            var r = await Profiles.Client(http).LoadOrCreateAsync();
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("GET " + Profiles.Api + "/game/player-profile", http.Requests[0].Method + " " + http.Requests[0].Url);
            Assert.Equal("POST " + Profiles.Api + "/game/player-profile", http.Requests[1].Method + " " + http.Requests[1].Url);
            Assert.Equal("{}", Encoding.UTF8.GetString(http.Requests[1].Body));
            Assert.Equal("Bearer old-token", http.Requests[0].Headers["Authorization"]);
        }

        [Fact]
        public async Task An_arbitrary_404_is_not_a_missing_profile()
        {
            var http = new FakeHttp(FakeHttp.Json(404, "{\"message\":\"Not Found\"}"));
            var r = await Profiles.Client(http).LoadOrCreateAsync();
            Assert.Equal(PlaifulErrorCode.NotFound, r.Error.Code);
            Assert.Single(http.Requests);
        }

        [Fact]
        public async Task A_401_refreshes_once_and_retries_once()
        {
            var tokens = new StaticTokenProvider("old-token", "uid-1", () => "fresh-token");
            var http = new FakeHttp(FakeHttp.Json(401, "{\"message\":\"Unauthorized\"}"), FakeHttp.Json(200, Profiles.Reply()));
            var r = await Profiles.Client(http, tokens).LoadAsync();
            Assert.True(r.Ok);
            Assert.Equal(1, tokens.RefreshCount);
            Assert.Equal("Bearer fresh-token", http.Requests[1].Headers["Authorization"]);
        }

        [Fact]
        public async Task Not_approved_is_a_result_with_IsNotApproved()
        {
            var http = new FakeHttp(FakeHttp.Json(403, "{\"error\":\"not_approved\"}"));
            var r = await Profiles.Client(http).LoadOrCreateAsync();
            Assert.True(r.Error.IsNotApproved);
            Assert.Equal(403, r.Status);
            Assert.Single(http.Requests);
        }

        [Fact]
        public async Task Other_403s_are_forbidden_but_not_not_approved()
        {
            var http = new FakeHttp(FakeHttp.Json(403, "{\"error\":\"wrong_firebase_project\"}"));
            var r = await Profiles.Client(http).LoadAsync();
            Assert.Equal(PlaifulErrorCode.Forbidden, r.Error.Code);
            Assert.False(r.Error.IsNotApproved);
            Assert.Equal("wrong_firebase_project", r.Error.ServerCode);
        }

        [Fact]
        public async Task Patch_sends_expected_version_and_a_409_is_a_conflict()
        {
            var http = new FakeHttp(FakeHttp.Json(409, "{\"error\":\"profile_version_conflict\"}"));
            var r = await Profiles.Client(http).SaveAsync(3, new ProfileFields { ClientState = new JObject { ["level"] = 2 } });
            Assert.Equal("PATCH", http.Requests[0].Method);
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"client_state\":{\"level\":2},\"expected_version\":3}"), JObject.Parse(Encoding.UTF8.GetString(http.Requests[0].Body))));
            Assert.Equal(PlaifulErrorCode.Conflict, r.Error.Code);
            Assert.Equal(ProfileClient.ConflictCode, r.Error.ServerCode);
        }

        [Fact]
        public async Task A_save_is_never_retried_on_429()
        {
            var delays = new List<TimeSpan>();
            var http = new FakeHttp(FakeHttp.Json(429, "{}", ("Retry-After", "1")));
            var r = await Profiles.Client(http, null, delays).SaveAsync(1, new ProfileFields { DisplayName = "x" });
            Assert.Equal(PlaifulErrorCode.Throttled, r.Error.Code);
            Assert.Single(http.Requests);
            Assert.Empty(delays);
        }

        [Fact]
        public async Task A_read_and_the_create_back_off_on_429()
        {
            var delays = new List<TimeSpan>();
            var http = new FakeHttp(FakeHttp.Json(429, "{}", ("Retry-After", "2")), FakeHttp.Json(200, Profiles.Reply()));
            Assert.True((await Profiles.Client(http, null, delays).LoadAsync()).Ok);
            Assert.True(delays[0] >= TimeSpan.FromSeconds(2));

            var create = new FakeHttp(FakeHttp.Json(429, "{}", ("Retry-After", "1")), FakeHttp.Json(200, Profiles.Reply()));
            Assert.True((await Profiles.Client(create).CreateAsync()).Ok);
            Assert.Equal(2, create.Requests.Count);
        }

        [Fact]
        public async Task Checks_the_player_product_project_and_schema()
        {
            var bad = new Action<JObject>[]
            {
                p => p["player_id"] = "someone-else",
                p => p["product"] = "manaburn",
                p => p["schema_version"] = 2,
                p => p["auth_project_id"] = "other",
                p => p["client_state"] = null,
                p => p["profile_version"] = 0,
            };
            foreach (var edit in bad)
            {
                var http = new FakeHttp(FakeHttp.Json(200, Profiles.Reply(1, null, edit)));
                var r = await Profiles.Client(http).LoadAsync();
                Assert.Equal(PlaifulErrorCode.InvalidResponse, r.Error.Code);
                Assert.Equal("invalid_profile_response", r.Error.ServerCode);
            }
        }

        [Fact]
        public async Task Without_config_or_player_nothing_is_sent()
        {
            var http = new FakeHttp();
            var none = new ProfileClient(FakeHttp.Client(http), null);
            Assert.Equal(PlaifulErrorCode.NotConfigured, (await none.LoadAsync()).Error.Code);
            var signedOut = new ProfileClient(FakeHttp.Client(http, new StaticTokenProvider(null)), Profiles.Api);
            var r = await signedOut.LoadAsync();
            Assert.Equal("not_signed_in", r.Error.ServerCode);
            Assert.Empty(http.Requests);
        }

        [Fact]
        public void Reads_client_state_into_the_games_class_and_builds_fields()
        {
            var p = Profiles.Model(4, new JObject { ["level"] = 7, ["name"] = "Ada" });
            Assert.Equal(7, p.GetClientState<Save>().level);
            var fields = ProfileFields.WithClientState(new Save { level = 8, name = "Ada" });
            Assert.Equal(8, (int)fields.ToJson(4)["client_state"]["level"]);
            Assert.Equal(4, (int)fields.ToJson(4)["expected_version"]);
            var merged = new ProfileFields { DisplayName = "A", ClientState = new JObject { ["x"] = 1 } }.MergedWith(new ProfileFields { ClientState = new JObject { ["x"] = 2 } });
            Assert.Equal("A", merged.DisplayName);
            Assert.Equal(2, (int)merged.ClientState["x"]);
        }

        private sealed class Save
        {
            public int level;
            public string name;
        }
    }

    public class ProfileSaverTests
    {
        public ProfileSaverTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        private sealed class FakeStore : IProfileStore
        {
            public Func<long, ProfileFields, Task<PlaifulResult<PlayerProfile>>> Save { get; set; }

            public Func<Task<PlaifulResult<PlayerProfile>>> Load { get; set; } = () => Task.FromResult(PlaifulResult.Success(Profiles.Model(1)));

            public List<(long Version, ProfileFields Fields)> Saves { get; } = new List<(long, ProfileFields)>();

            public int Loads { get; private set; }

            public Task<PlaifulResult<PlayerProfile>> LoadAsync(CancellationToken cancellationToken = default)
            {
                Loads++;
                return Load();
            }

            public Task<PlaifulResult<PlayerProfile>> SaveAsync(long expectedVersion, ProfileFields fields, CancellationToken cancellationToken = default)
            {
                Saves.Add((expectedVersion, fields));
                return Save(expectedVersion, fields);
            }
        }

        private static Task<PlaifulResult<PlayerProfile>> Saved(long v, ProfileFields f = null)
        {
            return Task.FromResult(PlaifulResult.Success(Profiles.Model(v + 1, f?.ClientState)));
        }

        private static Task<PlaifulResult<PlayerProfile>> Failed(string code, int status, string serverCode)
        {
            return Task.FromResult(PlaifulResult.Failure<PlayerProfile>(new PlaifulError(code, status, serverCode, null)));
        }

        [Fact]
        public void Debounces_rapid_changes_into_one_patch_with_the_fields_merged()
        {
            var timer = new ManualTimer();
            var store = new FakeStore { Save = (v, f) => Saved(v, f) };
            var statuses = new List<ProfileSaveStatus>();
            var s = new ProfileSaver(Profiles.Model(1), store, new ProfileSaverOptions { Delay = timer.Delay, Debounce = TimeSpan.FromMilliseconds(600) });
            s.StatusChanged += (st, p, e) => statuses.Add(st);
            s.Change(new ProfileFields { ClientState = new JObject { ["a"] = 1 } });
            timer.Advance(TimeSpan.FromMilliseconds(300));
            s.Change(new ProfileFields { DisplayName = "New" });
            timer.Advance(TimeSpan.FromMilliseconds(300));
            Assert.Empty(store.Saves);
            timer.Advance(TimeSpan.FromMilliseconds(300));
            Assert.Single(store.Saves);
            Assert.Equal(1, store.Saves[0].Version);
            Assert.Equal("New", store.Saves[0].Fields.DisplayName);
            Assert.Equal(1, (int)store.Saves[0].Fields.ClientState["a"]);
            Assert.Equal(ProfileSaveStatus.Saved, statuses[statuses.Count - 1]);
            Assert.Equal(2, s.Current.ProfileVersion);
        }

        [Fact]
        public void Serializes_saves_a_change_during_a_save_goes_after_it_on_the_new_version()
        {
            var timer = new ManualTimer();
            var first = new TaskCompletionSource<PlaifulResult<PlayerProfile>>();
            var calls = 0;
            var store = new FakeStore { Save = (v, f) => ++calls == 1 ? first.Task : Saved(v, f) };
            var s = new ProfileSaver(Profiles.Model(1), store, new ProfileSaverOptions { Delay = timer.Delay });
            s.Change(new ProfileFields { ClientState = new JObject { ["step"] = 1 } });
            timer.Advance(TimeSpan.FromMilliseconds(600));
            Assert.Single(store.Saves);
            s.Change(new ProfileFields { ClientState = new JObject { ["step"] = 2 } });
            timer.Advance(TimeSpan.FromMilliseconds(600)); // fires while a save is in flight: no second save yet
            Assert.Single(store.Saves);
            first.SetResult(PlaifulResult.Success(Profiles.Model(2)));
            Assert.Equal(2, store.Saves.Count);
            Assert.Equal(2, store.Saves[1].Version);
            Assert.Equal(2, (int)store.Saves[1].Fields.ClientState["step"]);
        }

        [Fact]
        public async Task A_409_reloads_the_server_copy_reports_conflict_and_blocks_saves()
        {
            var timer = new ManualTimer();
            var store = new FakeStore
            {
                Save = (v, f) => Failed(PlaifulErrorCode.Conflict, 409, "profile_version_conflict"),
                Load = () => Task.FromResult(PlaifulResult.Success(Profiles.Model(7, new JObject { ["server"] = true }))),
            };
            var reports = new List<(ProfileSaveStatus, PlayerProfile, PlaifulError)>();
            var s = new ProfileSaver(Profiles.Model(1), store, new ProfileSaverOptions { Delay = timer.Delay });
            s.StatusChanged += (st, p, e) => reports.Add((st, p, e));
            s.Change(new ProfileFields { ClientState = new JObject { ["mine"] = true } });
            timer.Advance(TimeSpan.FromMilliseconds(600));
            Assert.Equal(1, store.Loads);
            var last = reports[reports.Count - 1];
            Assert.Equal(ProfileSaveStatus.Conflict, last.Item1);
            Assert.Equal(7, last.Item2.ProfileVersion);
            Assert.Equal(PlaifulErrorCode.Conflict, last.Item3.Code);
            Assert.Equal(7, s.Current.ProfileVersion);
            Assert.True(s.IsBlocked);

            s.Change(new ProfileFields { ClientState = new JObject { ["again"] = true } });
            timer.Advance(TimeSpan.FromMilliseconds(600));
            Assert.Single(store.Saves); // never overwrite

            await s.ReloadAsync();
            Assert.False(s.IsBlocked);
        }

        [Fact]
        public void A_429_keeps_the_draft_without_retrying_and_the_next_change_sends_it()
        {
            var timer = new ManualTimer();
            var calls = 0;
            var store = new FakeStore { Save = (v, f) => ++calls == 1 ? Failed(PlaifulErrorCode.Throttled, 429, null) : Saved(v, f) };
            var statuses = new List<ProfileSaveStatus>();
            var s = new ProfileSaver(Profiles.Model(1), store, new ProfileSaverOptions { Delay = timer.Delay });
            s.StatusChanged += (st, p, e) => statuses.Add(st);
            s.Change(new ProfileFields { ClientState = new JObject { ["a"] = 1 } });
            timer.Advance(TimeSpan.FromMilliseconds(600));
            Assert.Equal(ProfileSaveStatus.Throttled, statuses[statuses.Count - 1]);
            Assert.True(s.HasPendingChanges);
            timer.Advance(TimeSpan.FromMinutes(1));
            Assert.Single(store.Saves);
            s.Change(new ProfileFields { DisplayName = "B" });
            timer.Advance(TimeSpan.FromMilliseconds(600));
            Assert.Equal(2, store.Saves.Count);
            Assert.Equal(1, (int)store.Saves[1].Fields.ClientState["a"]);
            Assert.Equal("B", store.Saves[1].Fields.DisplayName);
        }

        [Fact]
        public async Task A_401_or_403_is_an_auth_error_and_a_network_failure_blocks_until_reload()
        {
            foreach (var (code, status, expected) in new[]
                     {
                         (PlaifulErrorCode.Unauthorized, 401, ProfileSaveStatus.AuthError),
                         (PlaifulErrorCode.Forbidden, 403, ProfileSaveStatus.AuthError),
                         (PlaifulErrorCode.Network, 0, ProfileSaveStatus.Error),
                     })
            {
                var store = new FakeStore { Save = (v, f) => Failed(code, status, status == 403 ? "not_approved" : null) };
                var s = new ProfileSaver(Profiles.Model(1), store, new ProfileSaverOptions { Delay = new ManualTimer().Delay });
                ProfileSaveStatus? last = null;
                s.StatusChanged += (st, p, e) => last = st;
                s.Change(new ProfileFields { DisplayName = "x" });
                await s.FlushAsync();
                Assert.Equal(expected, last);
                Assert.True(s.IsBlocked);
            }
        }

        [Fact]
        public void Stop_drops_the_draft_and_reports_nothing_more()
        {
            var timer = new ManualTimer();
            var store = new FakeStore { Save = (v, f) => Saved(v, f) };
            var s = new ProfileSaver(Profiles.Model(1), store, new ProfileSaverOptions { Delay = timer.Delay });
            var reports = 0;
            s.StatusChanged += (st, p, e) => reports++;
            s.Change(new ProfileFields { DisplayName = "x" });
            s.Stop();
            timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Empty(store.Saves);
            Assert.Equal(1, reports);
        }
    }

    public class CreationsClientTests
    {
        public CreationsClientTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        private static CreationsClient Client(FakeHttp http)
        {
            return new CreationsClient(FakeHttp.Client(http), Profiles.Api, "designs");
        }

        private static string One(long version)
        {
            return "{\"creation\":{\"creation_id\":\"v_12345678\",\"collection\":\"designs\",\"creation_version\":" + version +
                   ",\"name\":\"Bruiser\",\"meta\":{\"format\":1},\"size_bytes\":10,\"data\":{\"parts\":[1,2]}}}";
        }

        [Fact]
        public async Task Lists_every_page_by_cursor()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"creations\":[{\"creation_id\":\"v_aaaaaaaa\",\"creation_version\":1,\"name\":\"A\",\"meta\":{}}],\"cursor\":\"c 2\"}"),
                FakeHttp.Json(200, "{\"creations\":[{\"creation_id\":\"v_bbbbbbbb\",\"creation_version\":2,\"name\":\"B\",\"meta\":{}}]}"));
            var r = await Client(http).ListAsync();
            Assert.Equal(2, r.Value.Count);
            Assert.Equal(Profiles.Api + "/game/player-creations/designs", http.Requests[0].Url);
            Assert.Equal(Profiles.Api + "/game/player-creations/designs?cursor=c%202", http.Requests[1].Url);
        }

        [Fact]
        public async Task Create_has_no_version_replace_and_delete_do()
        {
            var http = new FakeHttp(FakeHttp.Json(201, One(1)), FakeHttp.Json(200, One(2)), FakeHttp.Json(204, ""));
            var c = Client(http);
            var body = new CreationBody("Bruiser", new JObject { ["format"] = 1 }, new JObject { ["parts"] = new JArray(1, 2) });
            var created = await c.CreateAsync("v_12345678", body);
            Assert.Equal(1, created.Value.CreationVersion);
            Assert.Equal(2, created.Value.Data["parts"].Count());
            Assert.Null(JObject.Parse(Encoding.UTF8.GetString(http.Requests[0].Body))["expected_version"]);
            Assert.Equal("PUT", http.Requests[0].Method);
            var replaced = await c.ReplaceAsync("v_12345678", 1, body);
            Assert.Equal(2, replaced.Value.CreationVersion);
            Assert.Equal(1, (int)JObject.Parse(Encoding.UTF8.GetString(http.Requests[1].Body))["expected_version"]);
            var deleted = await c.DeleteAsync("v_12345678", 2);
            Assert.True(deleted.Value);
            Assert.Equal("DELETE " + Profiles.Api + "/game/player-creations/designs/v_12345678?expected_version=2", http.Requests[2].Method + " " + http.Requests[2].Url);
        }

        [Fact]
        public async Task A_write_conflict_is_not_retried()
        {
            var http = new FakeHttp(FakeHttp.Json(409, "{\"error\":\"creation_version_conflict\"}"));
            var r = await Client(http).ReplaceAsync("v_12345678", 1, new CreationBody("x", null, new JObject()));
            Assert.Equal("creation_version_conflict", r.Error.ServerCode);
            Assert.Single(http.Requests);
        }

        [Fact]
        public void Bad_names_and_ids_are_programming_errors_and_new_ids_are_valid()
        {
            Assert.Throws<ArgumentException>(() => new CreationsClient(FakeHttp.Client(new FakeHttp()), Profiles.Api, "Designs"));
            Assert.Throws<ArgumentException>(() => new CreationsClient(FakeHttp.Client(new FakeHttp()), Profiles.Api, "random"));
            Assert.Throws<ArgumentException>(() => { _ = Client(new FakeHttp()).GetAsync("short"); });
            for (var i = 0; i < 20; i++) Assert.True(CreationsClient.IsCreationId(CreationsClient.NewId("v_")));
        }
    }
}
