using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    public class PlayerStateClientTests
    {
        private PlaifulConfig _config;

        [SetUp]
        public void SetUp()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            _config = ScriptableObject.CreateInstance<PlaifulConfig>();
            _config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://gw.example.com",
                assetCdnUrl = "https://cdn.example.net",
                firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "AIza-test", authDomain = "game-fb.firebaseapp.com" },
            });
        }

        [TearDown]
        public void TearDown()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            UnityEngine.Object.DestroyImmediate(_config);
        }

        private PlaifulStartOptions Options(FakeHttp http)
        {
            return new PlaifulStartOptions
            {
                Config = _config,
                Http = http,
                CacheDirectory = System.IO.Path.Combine(Application.temporaryCachePath, "plaiful-ps-" + Guid.NewGuid().ToString("N")),
                TokenProvider = new StaticTokenProvider("player-token", "uid-1"),
                Wallet = new WalletClientOptions { OutboxStore = new MemoryWalletOutboxStore(), AutoFlush = false },
                Activity = new ActivityClientOptions { OutboxStore = new MemoryActivityOutboxStore(), AutoFlush = false },
                PlayerState = new PlayerStateClientOptions { DraftStore = new MemoryKeptJsonStore(), SaveDebounce = TimeSpan.FromMilliseconds(50) },
                Actions = new ActionsClientOptions { RequestStore = new MemoryKeptJsonStore() },
                Attempts = new AttemptsClientOptions { OutboxStore = new MemoryKeptJsonStore(), AutoFlush = false },
                Progression = new ProgressionClientOptions { OutboxStore = new MemoryKeptJsonStore(), AutoFlush = false },
            };
        }

        private static string Bundle(long mapVersion = 4)
        {
            return new JObject
            {
                ["product"] = "game", ["environment"] = "dev", ["server_time"] = DateTimeOffset.UtcNow.ToString("o"), ["part_version"] = 1,
                ["sections"] = new JObject
                {
                    ["map"] = new JObject { ["mode"] = "client", ["version"] = mapVersion, ["value"] = new JObject { ["visited"] = new JArray("a") } },
                    ["inventory"] = new JObject { ["mode"] = "server", ["version"] = 9, ["value"] = new JObject { ["herb"] = 3 } },
                },
                ["progression"] = new JObject { ["tracks"] = new JObject { ["player"] = new JObject { ["xp"] = 150, ["level"] = 2 } } },
            }.ToString();
        }

        private static JObject Body(HttpRequest req)
        {
            return JObject.Parse(Encoding.UTF8.GetString(req.Body));
        }

        [UnityTest]
        public IEnumerator The_state_loads_on_the_main_thread_and_Player_State_is_the_same_client()
        {
            var http = new FakeHttp((req, i) => req.Url.EndsWith("/game/player-state") ? FakeHttp.Reply(200, Encoding.UTF8.GetBytes(Bundle()), "ETag", "\"ps-1\"") : FakeHttp.Json(404, "{\"error\":\"not_found\"}"));
            var start = Plaiful.StartAsync(Options(http));
            yield return TestSupport.Await(start);
            Assert.AreSame(Plaiful.PlayerState, Plaiful.Player.State);
            var main = Thread.CurrentThread.ManagedThreadId;
            var changedOn = -1;
            Plaiful.PlayerState.Changed += c => changedOn = Thread.CurrentThread.ManagedThreadId;

            var load = Plaiful.PlayerState.LoadAsync();
            yield return TestSupport.Await(load);
            Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
            Assert.IsTrue(load.Result.Ok, load.Result.ToString());
            Assert.AreEqual(PlayerStateSource.Network, load.Result.Value.Source);
            Assert.AreEqual(main, changedOn);
            Assert.AreEqual("a", (string)Plaiful.PlayerState.Get<JObject>("map")["visited"][0]);
            Assert.AreEqual(9, Plaiful.PlayerState.VersionOf("inventory"));
            Assert.AreEqual(2, Plaiful.Progression.Track("player").Level);
            Assert.Throws<InvalidOperationException>(() => Plaiful.PlayerState.CreateSaver<JObject>("inventory"));
        }

        [UnityTest]
        public IEnumerator A_saver_saves_a_client_section_after_its_debounce()
        {
            var http = new FakeHttp((req, i) =>
            {
                if (req.Url.EndsWith("/game/player-state")) return FakeHttp.Json(200, Bundle());
                if (req.Method == "PUT" && req.Url.EndsWith("/game/player-state/map")) return FakeHttp.Json(200, "{\"section\":\"map\",\"version\":5}");
                return FakeHttp.Json(404, "{\"error\":\"not_found\"}");
            });
            yield return TestSupport.Await(Plaiful.StartAsync(Options(http)));
            yield return TestSupport.Await(Plaiful.PlayerState.LoadAsync());
            var saver = Plaiful.PlayerState.CreateSaver<JObject>("map");
            saver.Set(new JObject { ["visited"] = new JArray("a", "b") });
            Assert.AreEqual(2, ((JArray)Plaiful.PlayerState.Get<JObject>("map")["visited"]).Count);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (saver.Status != SectionSaveStatus.Saved && DateTime.UtcNow < deadline) yield return null;
            Assert.AreEqual(SectionSaveStatus.Saved, saver.Status);
            var put = http.Requests.Single(r => r.Method == "PUT");
            Assert.AreEqual(4, (long)Body(put)["expected_version"]);
            Assert.AreEqual(5, Plaiful.PlayerState.VersionOf("map"));
            saver.Stop();
        }

        [UnityTest]
        public IEnumerator An_action_applies_its_balances_to_the_wallet_on_the_main_thread()
        {
            var http = new FakeHttp((req, i) =>
            {
                if (req.Url.EndsWith("/game/player-state")) return FakeHttp.Json(200, Bundle());
                if (req.Url.EndsWith("/game/actions/shop.buy"))
                {
                    return FakeHttp.Json(200, new JObject
                    {
                        ["request_id"] = Body(req)["request_id"], ["replayed"] = false, ["price"] = new JObject { ["kind"] = "gold", ["amount"] = 30 },
                        ["changed"] = new JObject { ["inventory"] = 10 },
                        ["sections"] = new JObject { ["inventory"] = new JObject { ["mode"] = "server", ["version"] = 10, ["value"] = new JObject { ["herb"] = 4 } } },
                        ["balances"] = new JObject { ["gold"] = 70 },
                    }.ToString());
                }

                return FakeHttp.Json(404, "{\"error\":\"not_found\"}");
            });
            yield return TestSupport.Await(Plaiful.StartAsync(Options(http)));
            yield return TestSupport.Await(Plaiful.PlayerState.LoadAsync());
            var main = Thread.CurrentThread.ManagedThreadId;
            WalletBalances balances = null;
            var balancesOn = -1;
            Plaiful.Wallet.BalancesChanged += b =>
            {
                balances = b;
                balancesOn = Thread.CurrentThread.ManagedThreadId;
            };

            var run = Plaiful.Actions.RunAsync("shop.buy", new Dictionary<string, object> { ["item"] = "herb" });
            yield return TestSupport.Await(run);
            yield return null; // a balance posted from another thread lands on the next frame
            Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
            Assert.IsTrue(run.Result.Ok, run.Result.ToString());
            Assert.AreEqual(30, run.Result.Value.Price["gold"]);
            Assert.AreEqual(4, (int)Plaiful.PlayerState.Get<JObject>("inventory")["herb"]);
            Assert.IsNotNull(balances);
            Assert.AreEqual(70, balances["gold"]);
            Assert.AreEqual(main, balancesOn);
            Assert.IsEmpty(Plaiful.Actions.Pending);
        }

        [UnityTest]
        public IEnumerator An_attempt_waits_for_its_finish_time_then_is_paid()
        {
            var http = new FakeHttp((req, i) =>
            {
                var now = DateTimeOffset.UtcNow;
                if (req.Url.EndsWith("/game/attempts/start"))
                {
                    return FakeHttp.Json(200, new JObject
                    {
                        ["attempt_id"] = "att-1", ["server_time"] = now.ToString("o"), ["finish_after"] = now.AddMilliseconds(300).ToString("o"),
                        ["expires_at"] = now.AddMinutes(5).ToString("o"), ["min_duration_ms"] = 300,
                    }.ToString());
                }

                if (req.Url.EndsWith("/game/attempts/finish")) return FakeHttp.Json(200, "{\"result\":\"paid\",\"rewards\":{\"currencies\":{\"gold\":5}},\"balances\":{\"gold\":105}}");
                return FakeHttp.Json(404, "{\"error\":\"not_found\"}");
            });
            yield return TestSupport.Await(Plaiful.StartAsync(Options(http)));
            var main = Thread.CurrentThread.ManagedThreadId;
            var started = Plaiful.Attempts.StartAsync("harvest", "node-7");
            yield return TestSupport.Await(started);
            Assert.IsTrue(started.Result.Ok, started.Result.ToString());
            var early = Plaiful.Attempts.FinishAsync(started.Result.Value, true);
            yield return TestSupport.Await(early);
            Assert.IsTrue(PlayerStateErrors.IsTooFast(early.Result.Error));

            var finished = Plaiful.Attempts.FinishWhenAllowedAsync(started.Result.Value, true);
            Assert.IsTrue(Plaiful.Attempts.Outbox.Contains("att-1"));
            yield return TestSupport.Await(finished);
            Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
            Assert.IsTrue(finished.Result.Ok, finished.Result.ToString());
            Assert.IsTrue(finished.Result.Value.Paid);
            Assert.AreEqual(5, finished.Result.Value.Rewards.Currencies["gold"]);
            Assert.AreEqual(0, Plaiful.Attempts.Outbox.Count);
        }

        [UnityTest]
        public IEnumerator A_commit_raises_level_up_on_the_main_thread()
        {
            var http = new FakeHttp((req, i) =>
            {
                if (req.Url.EndsWith("/game/player-state")) return FakeHttp.Json(200, Bundle());
                if (req.Url.EndsWith("/game/progression/commit"))
                {
                    return FakeHttp.Json(200, "{\"results\":[{\"index\":0,\"type\":\"quest\",\"result\":\"paid\"}],\"progression\":{\"tracks\":{\"player\":{\"xp\":320,\"level\":3}}}}");
                }

                return FakeHttp.Json(404, "{\"error\":\"not_found\"}");
            });
            yield return TestSupport.Await(Plaiful.StartAsync(Options(http)));
            yield return TestSupport.Await(Plaiful.PlayerState.LoadAsync());
            var main = Thread.CurrentThread.ManagedThreadId;
            ProgressionLevelUp up = null;
            var upOn = -1;
            Plaiful.Progression.LeveledUp += u =>
            {
                up = u;
                upOn = Thread.CurrentThread.ManagedThreadId;
            };

            var commit = Plaiful.Progression.CommitAsync(new[] { new ProgressionEvent("quest", new Dictionary<string, object> { ["quest_id"] = "q-1" }) });
            yield return TestSupport.Await(commit);
            Assert.IsTrue(commit.Result.Ok, commit.Result.ToString());
            Assert.IsFalse(commit.Result.Value.Queued);
            Assert.IsNotNull(up);
            Assert.AreEqual(2, up.From);
            Assert.AreEqual(3, up.To);
            Assert.AreEqual(main, upOn);
        }
    }
}
