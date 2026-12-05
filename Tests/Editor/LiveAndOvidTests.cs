using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    /// <summary>
    /// A transport that answers from pool threads, as a real socket does: one frame at a time, in the order they were
    /// received (a socket's receive loop hands each frame over before it reads the next). Each frame used to go on its
    /// own Task.Run, so a reply's chunk could reach the session after its complete frame, which no real socket does.
    /// </summary>
    internal sealed class ThreadedTransport : ILiveTransport
    {
        private readonly object _gate = new object();
        private Task _inbound = Task.CompletedTask;

        public event Action<string> MessageReceived;

        public event Action<string> Closed;

        public string Url { get; private set; }

        public List<JObject> Sent { get; } = new List<JObject>();

        public bool ClosedByClient { get; private set; }

        public Task<string> ConnectAsync(string url, CancellationToken cancellationToken)
        {
            Url = url;
            return Task.Run(() => (string)null);
        }

        public Task<bool> SendAsync(string text)
        {
            lock (Sent) Sent.Add(JObject.Parse(text));
            return Task.FromResult(true);
        }

        public void Close()
        {
            ClosedByClient = true;
        }

        public void Dispose()
        {
        }

        public Task ReceiveFromPool(JObject frame)
        {
            var text = frame.ToString();
            return FromPool(() => MessageReceived?.Invoke(text));
        }

        public Task CloseFromPool()
        {
            return FromPool(() => Closed?.Invoke("gone"));
        }

        // On a pool thread, after everything received before it.
        private Task FromPool(Action deliver)
        {
            lock (_gate)
            {
                _inbound = _inbound.ContinueWith(_ => deliver(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                return _inbound;
            }
        }

        public string[] Actions()
        {
            lock (Sent) return Sent.Select(s => (string)s["action"]).ToArray();
        }
    }

    public class LiveClientTests
    {
        private static EnvironmentConfig Settings()
        {
            return new EnvironmentConfig { productId = "game", prismWsUrl = "wss://ws.example.com/dev", ovidApiUrl = "https://ovid.example.com" };
        }

        private static IEnumerator WaitFor(Func<bool> condition, double seconds = 10)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting.");
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator Events_arrive_on_the_main_thread_and_pushes_are_acked_first()
        {
            var transports = new List<ThreadedTransport>();
            var live = new LiveClient(Settings(), () => new StaticTokenProvider("tok", "uid-1"), new LiveClientOptions
            {
                Transport = () =>
                {
                    var t = new ThreadedTransport();
                    transports.Add(t);
                    return t;
                },
                ClientVersion = "9.9",
            });
            var mainThread = Thread.CurrentThread.ManagedThreadId;
            var connectedOnMain = false;
            var pushOnMain = false;
            var acksBeforePush = -1;
            EncounterPush pushed = null;
            live.Connected += _ => connectedOnMain = Thread.CurrentThread.ManagedThreadId == mainThread;
            live.EncounterPushed += p =>
            {
                pushOnMain = Thread.CurrentThread.ManagedThreadId == mainThread;
                acksBeforePush = transports[0].Actions().Count(a => a == "ackPush");
                pushed = p;
            };

            var connect = live.ConnectAsync();
            yield return WaitFor(() => transports.Count == 1 && transports[0].Actions().Length == 1);
            Assert.AreEqual("wss://ws.example.com/dev?playerId=uid-1&clientType=game", transports[0].Url);
            var auth = transports[0].Sent[0];
            Assert.AreEqual("game", (string)auth["product"]);
            Assert.AreEqual("tok", (string)auth["sessionToken"]);
            Assert.AreEqual("9.9", (string)auth["clientVersion"]);
            transports[0].ReceiveFromPool(new JObject { ["type"] = "auth_success", ["connectionId"] = "c1" });
            yield return TestSupport.Await(connect);
            Assert.IsTrue(connect.Result.Ok, connect.Result.ToString());
            Assert.IsTrue(connectedOnMain);
            Assert.IsTrue(live.IsConnected);

            Assert.IsTrue(live.ReportState(GameStates.Traveling, "q-12"));
            transports[0].ReceiveFromPool(new JObject
            {
                ["type"] = "encounter_push",
                ["pushId"] = "push-1",
                ["encounter"] = new JObject { ["questId"] = "enc-1", ["quest_context"] = "interstitial", ["entry"] = "a", ["nodes"] = new JObject { ["a"] = new JObject { ["type"] = "epilogue" } } },
            });
            yield return WaitFor(() => pushed != null);
            Assert.IsTrue(pushOnMain);
            Assert.AreEqual(1, acksBeforePush);
            Assert.AreEqual(new[] { "authenticate", "reportState", "ackPush" }, transports[0].Actions());
            Assert.AreEqual("enc-1", (string)transports[0].Sent[2]["questId"]);

            // Lost: reconnect after the first backoff (1 s), authenticate again, re-send the report.
            transports[0].CloseFromPool();
            yield return WaitFor(() => transports.Count == 2 && transports[1].Actions().Length == 1, 15);
            transports[1].ReceiveFromPool(new JObject { ["type"] = "auth_success", ["connectionId"] = "c2" });
            yield return WaitFor(() => transports[1].Actions().Length == 2);
            Assert.AreEqual(new[] { "authenticate", "reportState" }, transports[1].Actions());
            Assert.AreEqual("q-12", (string)transports[1].Sent[1]["activeQuests"][0]);

            live.Dispose();
            Assert.IsTrue(transports[1].ClosedByClient);
            Assert.AreEqual(LiveConnectionState.Disconnected, live.State);
        }

        [UnityTest]
        public IEnumerator Not_approved_is_reported_and_not_retried()
        {
            var transports = new List<ThreadedTransport>();
            var live = new LiveClient(Settings(), () => new StaticTokenProvider("tok", "uid-1"), new LiveClientOptions
            {
                Transport = () =>
                {
                    var t = new ThreadedTransport();
                    transports.Add(t);
                    return t;
                },
            });
            LiveAuthFailure failed = null;
            live.AuthFailed += f => failed = f;
            var connect = live.ConnectAsync();
            yield return WaitFor(() => transports.Count == 1 && transports[0].Actions().Length == 1);
            transports[0].ReceiveFromPool(new JObject { ["type"] = "auth_failed", ["error"] = "not_approved" });
            yield return TestSupport.Await(connect);
            Assert.AreEqual(PlaifulErrorCode.Forbidden, connect.Result.Error.Code);
            Assert.IsTrue(failed.IsNotApproved);
            Assert.AreEqual(LiveConnectionState.Refused, live.State);
            live.Dispose();
        }

        [UnityTest]
        public IEnumerator Without_a_socket_url_connect_says_not_configured()
        {
            var live = new LiveClient(new EnvironmentConfig { productId = "game" }, () => new StaticTokenProvider("tok", "uid-1"));
            var connect = live.ConnectAsync();
            yield return TestSupport.Await(connect);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, connect.Result.Error.Code);
            StringAssert.Contains("prismWsUrl", connect.Result.Error.Message);
            live.Dispose();
        }

        [UnityTest]
        public IEnumerator The_webgl_transport_says_it_cant_run_outside_webgl()
        {
            Assert.IsFalse(WebGLWebSocketTransport.IsSupported);
            var t = new WebGLWebSocketTransport();
            var r = t.ConnectAsync("wss://x", CancellationToken.None);
            yield return TestSupport.Await(r);
            StringAssert.Contains("WebGL", r.Result);
            Assert.IsInstanceOf<ClientWebSocketTransport>(LiveTransports.Default());
        }
    }

    public class CoreUnderUnityTests
    {
        [Test]
        public void Ovid_models_and_live_frames_read_the_same_under_unitys_runtime()
        {
            var tc = OvidJson.ToObject<TemporalContext>(JObject.Parse("{\"year\":2,\"season\":3,\"week\":4}"));
            Assert.AreEqual(2, tc.Macro);
            Assert.AreEqual(3, tc.Meso);
            CollectionAssert.AreEqual(new[] { "macro", "meso", "week" }, JObject.FromObject(tc).Properties().Select(p => p.Name).ToArray());

            var q = OvidJson.ToObject<OvidQuest>(JObject.Parse("{\"PK\":\"QUEST#game#q-7\",\"entry\":\"a\",\"nodes\":{\"a\":{\"type\":\"dialogue\",\"goto\":\"b\",\"dialogue_tree\":{\"root_node\":\"d\",\"nodes\":{\"d\":{\"text\":\"Hi\"}}}},\"b\":{\"type\":\"epilogue\"}},\"rewards\":{\"scrap\":5},\"stages\":\"bad\"}"));
            Assert.IsTrue(q.EnsureQuestId());
            Assert.AreEqual("q-7", q.QuestId);
            Assert.AreEqual("Hi", q.EntryNode.Dialogue.Get("d").Text);
            Assert.AreEqual(5, q.RewardAmounts()["scrap"]);
            Assert.IsTrue(q.Extra.ContainsKey("PK"));

            var push = new LiveMessageRouter().Route("{\"type\":\"encounter_push\",\"pushId\":\"p\",\"encounter\":{\"questId\":\"e\",\"entry\":\"a\",\"nodes\":{\"a\":{\"type\":\"epilogue\"}}}}");
            Assert.IsInstanceOf<EncounterPush>(push);
            var body = OvidRequests.QuestStage(new StageReport("q", QuestStages.Encounter, 1, true), "game", "uid-1");
            Assert.AreEqual("uid-1", (string)body.Value["player_id"]);
        }
    }

    public class OvidAndPlaifulTests
    {
        private string _cacheDir;

        [SetUp]
        public void SetUp()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            _cacheDir = Path.Combine(Application.temporaryCachePath, "plaiful-ovid-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            if (Directory.Exists(_cacheDir)) Directory.Delete(_cacheDir, true);
        }

        private PlaifulConfig Config(string ovid = "https://ovid.example.com/", string ws = "wss://ws.example.com/dev")
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://gw.example.com",
                assetCdnUrl = "https://cdn.example.net",
                ovidApiUrl = ovid,
                prismWsUrl = ws,
                firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "AIza-test", authDomain = "game-fb.firebaseapp.com" },
            });
            return config;
        }

        [Test]
        public void Live_and_Ovid_need_a_start()
        {
            Assert.Throws<InvalidOperationException>(() => _ = Plaiful.Live);
            Assert.Throws<InvalidOperationException>(() => _ = Plaiful.Ovid);
        }

        [UnityTest]
        public IEnumerator Ovid_calls_name_the_product_and_uid_and_complete_on_the_main_thread()
        {
            var config = Config();
            var http = new FakeHttp((req, i) => req.Url.EndsWith("/v1/narrative")
                ? FakeHttp.Json(200, "{\"response_id\":\"r1\",\"temporal_context\":{\"macro\":1,\"meso\":1,\"week\":1},\"quests\":[{\"questId\":\"q-1\",\"title\":\"T\",\"entry\":\"a\",\"nodes\":{\"a\":{\"type\":\"dialogue\",\"goto\":\"b\"},\"b\":{\"type\":\"epilogue\"}}},{\"title\":\"no id\",\"entry\":\"a\",\"nodes\":{\"a\":{\"type\":\"epilogue\"}}}],\"world_clock\":null}")
                : FakeHttp.Json(200, "{\"status\":\"ok\",\"eventId\":\"e\",\"questId\":\"q-1\"}"));
            var start = Plaiful.StartAsync(new PlaifulStartOptions
            {
                Config = config,
                Http = http,
                CacheDirectory = _cacheDir,
                TokenProvider = new StaticTokenProvider("player-token", "uid-1"),
            });
            yield return TestSupport.Await(start);
            Assert.IsTrue(start.Result.Ok, start.Result.ToString());
            Assert.AreEqual("https://ovid.example.com", Plaiful.Ovid.BaseUrl);

            var main = Thread.CurrentThread.ManagedThreadId;
            var narrative = Plaiful.Ovid.GetNarrativeAsync(new NarrativeRequest { TemporalContext = new TemporalContext(1, 1, 1) });
            yield return TestSupport.Await(narrative);
            Assert.IsTrue(narrative.Result.Ok, narrative.Result.ToString());
            Assert.AreEqual("q-1", narrative.Result.Value.Quests.Single().QuestId);
            Assert.AreEqual(1, narrative.Result.Value.Rejected.Count);
            var body = JObject.Parse(System.Text.Encoding.UTF8.GetString(http.Requests.Last().Body));
            Assert.AreEqual("game", (string)body["product"]);
            Assert.AreEqual("uid-1", (string)body["player_id"]);
            Assert.AreEqual("Bearer player-token", http.Requests.Last().Headers["Authorization"]);

            var started = Plaiful.Ovid.StartQuestAsync("q-1");
            var completedOn = -1;
            var check = started.ContinueWith(_ => completedOn = Thread.CurrentThread.ManagedThreadId, TaskContinuationOptions.ExecuteSynchronously);
            yield return TestSupport.Await(check);
            Assert.AreEqual(main, completedOn, "the call completed off the main thread");
            Assert.AreEqual("e", started.Result.Value.EventId);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator Without_ovid_and_socket_urls_their_calls_say_not_configured()
        {
            var config = Config("(not deployed in this environment)", "");
            var http = new FakeHttp((req, i) => FakeHttp.Json(200, "{}"));
            var start = Plaiful.StartAsync(new PlaifulStartOptions { Config = config, Http = http, CacheDirectory = _cacheDir, TokenProvider = new StaticTokenProvider("t", "u") });
            yield return TestSupport.Await(start);
            var codex = Plaiful.Ovid.GetCodexAsync();
            yield return TestSupport.Await(codex);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, codex.Result.Error.Code);
            var live = Plaiful.Live.ConnectAsync();
            yield return TestSupport.Await(live);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, live.Result.Error.Code);
            Assert.IsEmpty(http.Requests);
            UnityEngine.Object.DestroyImmediate(config);
        }
    }
}
