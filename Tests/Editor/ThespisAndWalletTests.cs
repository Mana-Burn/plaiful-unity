using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    public class ThespisClientTests
    {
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
        public IEnumerator A_line_connects_the_socket_streams_on_the_main_thread_and_completes()
        {
            var transports = new List<ThreadedTransport>();
            var live = new LiveClient(new EnvironmentConfig { productId = "game", prismWsUrl = "wss://ws.example.com/dev" }, () => new StaticTokenProvider("tok", "uid-1"), new LiveClientOptions
            {
                Transport = () =>
                {
                    var t = new ThreadedTransport();
                    transports.Add(t);
                    return t;
                },
            });
            var http = new FakeHttp((req, i) => FakeHttp.Json(200, "{\"type\":\"threads_reset\",\"personas\":1,\"deleted\":3}"));
            var api = new ApiClient(http, new StaticTokenProvider("tok", "uid-1"));
            var thespis = new ThespisClient(live, new ThespisRestClient(api, "https://gw.example.com"));
            var main = Thread.CurrentThread.ManagedThreadId;
            var chunksOnMain = true;
            var pieces = new List<string>();

            var turn = thespis.SayAsync("vale", "Status?", new ThespisSayOptions { SituationId = "hard-landing" });
            turn.Chunk += p =>
            {
                chunksOnMain &= Thread.CurrentThread.ManagedThreadId == main;
                pieces.Add(p);
            };
            Assert.AreEqual(ThespisTurnState.Queued, turn.State);
            yield return WaitFor(() => transports.Count == 1 && transports[0].Actions().Length == 1);
            transports[0].ReceiveFromPool(new JObject { ["type"] = "auth_success", ["connectionId"] = "c1" });
            yield return WaitFor(() => transports[0].Actions().Contains("sendMessage"));
            var line = transports[0].Sent.Last();
            Assert.AreEqual("thespis", (string)line["engineId"]);
            Assert.AreEqual("uid-1", (string)line["userId"]);
            Assert.AreEqual("hard-landing", (string)line["situationId"]);

            // The frames arrive from a pool thread, one after another, as a socket's receive loop hands them over.
            transports[0].ReceiveFromPool(new JObject { ["type"] = "status", ["status"] = "thinking" });
            transports[0].ReceiveFromPool(new JObject { ["type"] = "chunk", ["text"] = "Manage" });
            transports[0].ReceiveFromPool(new JObject { ["type"] = "chunk", ["text"] = "able." });
            transports[0].ReceiveFromPool(new JObject { ["type"] = "complete", ["fullResponse"] = "Manageable.", ["delta"] = new JObject { ["alert"] = "Scrubber restored" } });
            yield return TestSupport.Await(turn.Completion);
            var r = turn.Completion.Result;
            Assert.IsTrue(r.Ok, r.ToString());
            Assert.AreEqual("Manageable.", r.Value.Text);
            Assert.AreEqual("Scrubber restored", r.Value.Delta.Alert);
            Assert.IsTrue(chunksOnMain);
            CollectionAssert.AreEqual(new[] { "Manage", "able." }, pieces); // every piece, in order, before the reply completed

            var reset = thespis.ResetMemoryAsync("vale");
            yield return TestSupport.Await(reset);
            Assert.IsTrue(reset.Result.Ok, reset.Result.ToString());
            Assert.AreEqual(3, reset.Result.Value.Deleted);
            Assert.AreEqual("https://gw.example.com/game/thespis/reset-threads", http.Requests[0].Url);

            thespis.Dispose();
            live.Dispose();
        }
    }

    public class WalletClientTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            _dir = Path.Combine(Application.temporaryCachePath, "plaiful-wallet-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        [UnityTest]
        public IEnumerator Plaiful_starts_the_wallet_and_thespis_and_a_claim_kept_offline_is_paid_after_the_next_start()
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://gw.example.com",
                assetCdnUrl = "https://cdn.example.net",
                firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "AIza-test", authDomain = "game-fb.firebaseapp.com" },
            });
            var store = new FileWalletOutboxStore(Path.Combine(_dir, "dev-game.json"));
            var offline = true;
            var http = new FakeHttp((req, i) =>
            {
                if (offline) return HttpResponse.Failed("offline");
                if (req.Url.EndsWith("/game/wallet/claim")) return FakeHttp.Json(200, "{\"granted\":{\"scrap\":40},\"already_claimed\":false,\"balances\":{\"scrap\":40}}");
                if (req.Url.EndsWith("/game/wallet")) return FakeHttp.Json(200, "{\"kinds\":[{\"id\":\"scrap\",\"label\":\"Scrap\",\"spendable\":true}],\"balances\":{\"scrap\":40}}");
                if (req.Url.EndsWith("/game/wallet/spend")) return FakeHttp.Json(402, "{\"error\":\"insufficient\",\"message\":\"not enough scrap\"}");
                return FakeHttp.Json(404, "{\"error\":\"not_found\"}");
            });
            var start = Plaiful.StartAsync(new PlaifulStartOptions
            {
                Config = config,
                Http = http,
                CacheDirectory = Path.Combine(_dir, "cache"),
                TokenProvider = new StaticTokenProvider("player-token", "uid-1"),
                Wallet = new WalletClientOptions { OutboxStore = store },
            });
            yield return TestSupport.Await(start);
            Assert.IsNotNull(Plaiful.Thespis);
            Assert.IsNotNull(Plaiful.Wallet);

            var queued = Plaiful.Wallet.QueueClaim("q-12");
            Assert.IsTrue(queued.Ok, queued.ToString());
            yield return TestSupport.Await(Plaiful.Wallet.FlushAsync());
            Assert.AreEqual(1, Plaiful.Wallet.Outbox.Count);

            // Next session, online: the kept claim is paid on start, on the main thread.
            Plaiful.Shutdown();
            offline = false;
            WalletClaim paid = null;
            var paidOnMain = false;
            var main = Thread.CurrentThread.ManagedThreadId;
            start = Plaiful.StartAsync(new PlaifulStartOptions
            {
                Config = config,
                Http = http,
                CacheDirectory = Path.Combine(_dir, "cache"),
                TokenProvider = new StaticTokenProvider("player-token", "uid-1"),
                Wallet = new WalletClientOptions { OutboxStore = store, AutoFlush = false },
            });
            yield return TestSupport.Await(start);
            Plaiful.Wallet.QueuedClaimPaid += c =>
            {
                paid = c;
                paidOnMain = Thread.CurrentThread.ManagedThreadId == main;
            };
            var flush = Plaiful.Wallet.FlushAsync();
            yield return TestSupport.Await(flush);
            Assert.AreEqual(1, flush.Result.Sent);
            Assert.AreEqual(40, paid.Granted["scrap"]);
            Assert.IsTrue(paidOnMain);
            Assert.AreEqual(0, Plaiful.Wallet.Outbox.Count);

            var balances = Plaiful.Wallet.GetAsync();
            yield return TestSupport.Await(balances);
            Assert.AreEqual(40, balances.Result.Value["scrap"]);
            var spend = Plaiful.Wallet.SpendAsync("scrap", 999, "shop");
            yield return TestSupport.Await(spend);
            Assert.IsTrue(WalletErrors.IsInsufficient(spend.Result.Error));
            var claim = http.Requests.Last(r => r.Url.EndsWith("/claim"));
            Assert.AreEqual("Bearer player-token", claim.Headers["Authorization"]);
            var body = JObject.Parse(Encoding.UTF8.GetString(claim.Body));
            Assert.AreEqual("q-12", (string)body["quest_id"]);
            StringAssert.StartsWith("c_", (string)body["instance_id"]); // one per completion (PLAI-246)
            UnityEngine.Object.DestroyImmediate(config);
        }
    }
}
