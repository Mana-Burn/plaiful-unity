using System;
using System.Collections;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    /// <summary>Start → anonymous sign-in → profile → saver → analytics, with a fake network (Firebase and the gateway).</summary>
    public class PlayersTests
    {
        private string _dir;
        private MemorySessionStore _store;
        private int _signUps;

        [SetUp]
        public void SetUp()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            _dir = Path.Combine(Application.temporaryCachePath, "plaiful-players-" + Guid.NewGuid().ToString("N"));
            _store = new MemorySessionStore();
            _signUps = 0;
        }

        [TearDown]
        public void TearDown()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        private static PlaifulConfig Config(string ingestKey = null)
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://gw.example.com",
                assetCdnUrl = "https://cdn.example.net",
                analyticsIngestUrl = "https://ingest.example.com/game/events",
                analyticsIngestKey = ingestKey,
                firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "AIza-test", authDomain = "game-fb.firebaseapp.com" },
            });
            return config;
        }

        private static string Jwt(string uid)
        {
            string B64(string s) => IdTokenClaims.Base64UrlEncode(Encoding.UTF8.GetBytes(s));
            var exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
            return B64("{\"alg\":\"none\"}") + "." + B64("{\"sub\":\"" + uid + "\",\"exp\":" + exp + ",\"firebase\":{\"sign_in_provider\":\"anonymous\",\"identities\":{}}}") + ".x";
        }

        private static string Profile(long version, string clientState = "{}")
        {
            return "{\"profile\":{\"player_id\":\"uid-anon\",\"product\":\"game\",\"auth_project_id\":\"game-fb\",\"schema_version\":1,\"profile_version\":" + version +
                   ",\"display_name\":\"Player\",\"preferences\":{},\"client_state\":" + clientState + "}}";
        }

        private HttpResponse Answer(HttpRequest req, int i)
        {
            if (req.Url.Contains("accounts:signUp"))
            {
                _signUps++;
                return FakeHttp.Json(200, "{\"idToken\":\"" + Jwt("uid-anon") + "\",\"refreshToken\":\"R1\",\"expiresIn\":\"3600\",\"localId\":\"uid-anon\"}");
            }

            if (req.Url.Contains("securetoken")) return FakeHttp.Json(200, "{\"id_token\":\"" + Jwt("uid-anon") + "\",\"refresh_token\":\"R2\",\"expires_in\":\"3600\",\"user_id\":\"uid-anon\"}");
            if (req.Url.EndsWith("/game/player-profile") && req.Method == "GET") return FakeHttp.Json(404, "{\"error\":\"profile_not_found\"}");
            if (req.Url.EndsWith("/game/player-profile") && req.Method == "POST") return FakeHttp.Json(201, Profile(1));
            if (req.Url.EndsWith("/game/player-profile") && req.Method == "PATCH")
            {
                var body = JObject.Parse(Encoding.UTF8.GetString(req.Body));
                return FakeHttp.Json(200, Profile((long)body["expected_version"] + 1, body["client_state"].ToString()));
            }

            if (req.Url.StartsWith("https://ingest.example.com")) return FakeHttp.Json(200, "{\"accepted\":1,\"rejected\":[],\"product\":\"game\",\"environment\":\"dev\"}");
            return FakeHttp.Json(404, "{\"message\":\"Not Found\"}");
        }

        [UnityTest]
        public IEnumerator Start_signs_an_anonymous_player_in_and_the_next_start_restores_them()
        {
            var config = Config();
            var http = new FakeHttp(Answer);
            var start = Plaiful.StartAsync(new PlaifulStartOptions { Config = config, Http = http, CacheDirectory = _dir, SessionStore = _store });
            yield return TestSupport.Await(start);
            Assert.IsTrue(start.Result.Ok, start.Result.ToString());
            Assert.IsTrue(Plaiful.Auth.IsSignedIn);
            Assert.IsTrue(Plaiful.Auth.IsAnonymous);
            Assert.AreEqual("uid-anon", Plaiful.Auth.Uid);
            Assert.AreSame(Plaiful.Auth.Provider, Plaiful.TokenProvider);
            Assert.AreEqual(1, _signUps);
            Assert.IsFalse(Plaiful.Analytics.Enabled); // no ingest key in this config

            Plaiful.Shutdown();
            var again = Plaiful.StartAsync(new PlaifulStartOptions { Config = config, Http = http, CacheDirectory = _dir, SessionStore = _store });
            yield return TestSupport.Await(again);
            Assert.AreEqual("uid-anon", Plaiful.Auth.Uid);
            Assert.AreEqual(1, _signUps, "the saved player came back; no second account");
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator The_profile_is_created_saved_by_the_saver_and_reloaded()
        {
            var config = Config();
            var http = new FakeHttp(Answer);
            var start = Plaiful.StartAsync(new PlaifulStartOptions { Config = config, Http = http, CacheDirectory = _dir, SessionStore = _store });
            yield return TestSupport.Await(start);

            var profile = Plaiful.Player.LoadOrCreateAsync();
            yield return TestSupport.Await(profile);
            Assert.IsTrue(profile.Result.Ok, profile.Result.ToString());
            Assert.AreEqual(1, profile.Result.Value.ProfileVersion);
            var get = http.Requests.Find(r => r.Method == "GET" && r.Url.EndsWith("/game/player-profile"));
            StringAssert.StartsWith("Bearer ", get.Headers["Authorization"]);

            var saver = Plaiful.Player.CreateSaver(profile.Result.Value, TimeSpan.FromMilliseconds(50));
            var saved = false;
            saver.StatusChanged += (status, p, e) => saved |= status == ProfileSaveStatus.Saved;
            saver.Change(new ProfileFields { ClientState = new JObject { ["clicks"] = 1 } });
            saver.Change(new ProfileFields { ClientState = new JObject { ["clicks"] = 2 } });
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!saved && DateTime.UtcNow < deadline) yield return null;
            Assert.IsTrue(saved, "the debounced save finished");
            Assert.AreEqual(1, http.Requests.FindAll(r => r.Method == "PATCH").Count);
            Assert.AreEqual(2, saver.Current.ProfileVersion);
            Assert.AreEqual(2, (int)saver.Current.ClientState["clicks"]);
            saver.Stop();
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator Analytics_sends_with_the_ingest_key_and_the_players_uid()
        {
            var config = Config("ik_dev");
            var http = new FakeHttp(Answer);
            var start = Plaiful.StartAsync(new PlaifulStartOptions
            {
                Config = config, Http = http, CacheDirectory = _dir, SessionStore = _store,
                Analytics = new AnalyticsClientOptions { QueueDirectory = _dir, DeviceId = "device-1" },
            });
            yield return TestSupport.Await(start);
            Assert.IsTrue(Plaiful.Analytics.Enabled, string.Join(", ", Plaiful.Analytics.Missing));
            Assert.IsTrue(Plaiful.Analytics.Track("level_started", new System.Collections.Generic.Dictionary<string, object> { ["level"] = 1 }));
            var flush = Plaiful.Analytics.FlushNowAsync();
            yield return TestSupport.Await(flush);
            var post = http.Requests.Find(r => r.Url.StartsWith("https://ingest.example.com"));
            Assert.IsNotNull(post);
            Assert.AreEqual("Bearer ik_dev", post.Headers["Authorization"]);
            Assert.AreEqual(0, Plaiful.Analytics.Backlog);
            Assert.AreEqual("uid-anon", Plaiful.Analytics.Queue.UserId);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator A_game_with_its_own_sign_in_keeps_it_and_the_sdk_sign_in_stays_off()
        {
            var config = Config();
            var http = new FakeHttp(Answer);
            var mine = new StaticTokenProvider("game-token", "uid-game");
            var start = Plaiful.StartAsync(new PlaifulStartOptions { Config = config, Http = http, CacheDirectory = _dir, TokenProvider = mine });
            yield return TestSupport.Await(start);
            Assert.IsNull(Plaiful.Auth.Provider);
            Assert.AreSame(mine, Plaiful.TokenProvider);
            Assert.AreEqual(0, _signUps);
            var link = Plaiful.Auth.LinkGoogleAsync();
            yield return TestSupport.Await(link);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, link.Result.Error.Code);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator Not_approved_reaches_the_game_as_IsNotApproved()
        {
            var config = Config();
            var http = new FakeHttp((req, i) => req.Url.EndsWith("/game/player-profile") ? FakeHttp.Json(403, "{\"error\":\"not_approved\"}") : Answer(req, i));
            var start = Plaiful.StartAsync(new PlaifulStartOptions { Config = config, Http = http, CacheDirectory = _dir, SessionStore = _store });
            yield return TestSupport.Await(start);
            var profile = Plaiful.Player.LoadOrCreateAsync();
            yield return TestSupport.Await(profile);
            Assert.IsTrue(profile.Result.Error.IsNotApproved);
            Assert.AreEqual(1, http.Requests.FindAll(r => r.Url.EndsWith("/game/player-profile")).Count);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator PlayerPrefs_keeps_a_session_between_launches()
        {
            var store = new PlayerPrefsSessionStore("PlaifulSdk.Test.");
            var save = store.SaveAsync("k", "{\"uid\":\"u\"}");
            yield return TestSupport.Await(save);
            var load = store.LoadAsync("k");
            yield return TestSupport.Await(load);
            Assert.AreEqual("{\"uid\":\"u\"}", load.Result);
            var delete = store.DeleteAsync("k");
            yield return TestSupport.Await(delete);
            var gone = store.LoadAsync("k");
            yield return TestSupport.Await(gone);
            Assert.IsNull(gone.Result);
        }

        [Test]
        public void Platform_names_are_lowercase_ids()
        {
            Assert.AreEqual("windows", AnalyticsClient.PlatformName(RuntimePlatform.WindowsEditor));
            Assert.AreEqual("webgl", AnalyticsClient.PlatformName(RuntimePlatform.WebGLPlayer));
            Assert.AreEqual("android", AnalyticsClient.PlatformName(RuntimePlatform.Android));
            Assert.AreEqual("ios", AnalyticsClient.PlatformName(RuntimePlatform.IPhonePlayer));
        }

        [UnityTest]
        public IEnumerator Outside_WebGL_the_js_provider_reports_not_configured()
        {
            Assert.IsFalse(FirebaseJsAuth.IsSupported);
            var js = new FirebaseJsAuth(new FirebaseWebConfig { projectId = "p", webApiKey = "k", authDomain = "p.firebaseapp.com" });
            var r = js.SignInAnonymouslyAsync();
            yield return TestSupport.Await(r);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, r.Result.Error.Code);
            Assert.AreEqual(FirebaseAuthErrors.CredentialInUse, FirebaseJsAuth.MapError("{\"code\":\"auth/credential-already-in-use\"}").ServerCode);
            Assert.AreEqual(PlaifulErrorCode.Cancelled, FirebaseJsAuth.MapError("{\"code\":\"auth/popup-closed-by-user\"}").Code);
        }

        [UnityTest]
        public IEnumerator Google_desktop_sign_in_without_a_client_id_says_what_to_set()
        {
            var r = new GoogleDesktopSignIn(null).GetCredentialAsync();
            yield return TestSupport.Await(r);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, r.Result.Error.Code);
            StringAssert.Contains("Desktop app OAuth client", r.Result.Error.Message);
        }

        [Test]
        public void The_default_provider_is_rest_and_needs_a_web_api_key()
        {
            var config = Config();
            var ctx = new PlaifulAuthContext { Settings = config.Get(PlaifulEnvironment.Dev).Clone(), Http = new FakeHttp((r, i) => null), Store = new MemorySessionStore() };
            Assert.IsInstanceOf<FirebaseRestAuth>(PlaifulAuthFactory.Create(ctx));
            ctx.Settings.firebase.webApiKey = null;
            Assert.IsNull(PlaifulAuthFactory.Create(ctx));
            UnityEngine.Object.DestroyImmediate(config);
        }
    }
}
