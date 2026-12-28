using System;
using System.Collections;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    public class ActivityAndSessionClientTests
    {
        private const string Device = "test-device-0123456789";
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

        private PlaifulStartOptions Options(FakeHttp http, bool autoClaim = false)
        {
            return new PlaifulStartOptions
            {
                Config = _config,
                Http = http,
                CacheDirectory = System.IO.Path.Combine(Application.temporaryCachePath, "plaiful-as-" + Guid.NewGuid().ToString("N")),
                TokenProvider = new StaticTokenProvider("player-token", "uid-1"),
                Activity = new ActivityClientOptions { OutboxStore = new MemoryActivityOutboxStore(), AutoFlush = false },
                Session = new SessionClientOptions { AutoClaim = autoClaim, DeviceId = () => Device, ClientVersion = "9.9.9" },
            };
        }

        [UnityTest]
        public IEnumerator Activity_reports_send_on_the_main_thread_and_wait_offline()
        {
            var offline = false;
            var http = new FakeHttp((req, i) =>
            {
                if (offline) return HttpResponse.Failed("offline");
                if (req.Url.EndsWith("/game/activity") && req.Method == "POST")
                {
                    var entries = (JArray)JObject.Parse(Encoding.UTF8.GetString(req.Body))["activities"];
                    var rows = new JArray(entries.Select(e => (object)new JObject { ["activity_id"] = "id-" + (string)e["activity_type"], ["activity_type"] = e["activity_type"], ["category"] = "OTHER" }).ToArray());
                    return FakeHttp.Json(200, new JObject { ["accepted"] = entries.Count, ["activities"] = rows, ["unknown"] = new JObject { ["count"] = entries.Count, ["types"] = new JArray(entries.Select(e => (object)(string)e["activity_type"]).ToArray()) } }.ToString());
                }

                if (req.Url.Contains("/game/activity?")) return FakeHttp.Json(200, "{\"activities\":[{\"activity_id\":\"a1\",\"activity_type\":\"PUZZLE_SOLVED\",\"category\":\"PUZZLING\",\"occurred_at\":\"2026-12-27T18:04:11.000Z\"}],\"more\":false}");
                return FakeHttp.Json(404, "{\"error\":\"not_found\"}");
            });
            var start = Plaiful.StartAsync(Options(http));
            yield return TestSupport.Await(start);
            var main = Thread.CurrentThread.ManagedThreadId;

            var sent = Plaiful.Activity.ReportAsync("puzzle solved", new System.Collections.Generic.Dictionary<string, object> { ["puzzle_id"] = "p-12" });
            yield return TestSupport.Await(sent);
            Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
            Assert.IsTrue(sent.Result.Ok, sent.Result.ToString());
            Assert.IsTrue(sent.Result.Value.Sent);
            Assert.AreEqual("id-PUZZLE_SOLVED", sent.Result.Value.Activities[0].ActivityId);
            CollectionAssert.AreEqual(new[] { "PUZZLE_SOLVED" }, sent.Result.Value.UnknownTypes);
            var post = http.Requests.First(r => r.Method == "POST");
            Assert.AreEqual("https://gw.example.com/game/activity", post.Url);
            Assert.AreEqual("Bearer player-token", post.Headers["Authorization"]);

            var invalid = Plaiful.Activity.ReportAsync("2 bad");
            yield return TestSupport.Await(invalid);
            Assert.IsFalse(invalid.Result.Ok);
            Assert.IsTrue(ActivityErrors.IsInvalid(invalid.Result.Error));
            Assert.AreEqual("activity_type", ActivityErrors.Problems(invalid.Result.Error)[0].Field);

            offline = true;
            var kept = Plaiful.Activity.ReportAsync("ROOM_ENTERED");
            yield return TestSupport.Await(kept);
            Assert.IsTrue(kept.Result.Ok);
            Assert.IsFalse(kept.Result.Value.Sent);
            Assert.AreEqual(1, kept.Result.Value.Queued);
            Assert.AreEqual(PlaifulErrorCode.Network, kept.Result.Value.DeferredBy.Code);
            Assert.AreEqual(1, Plaiful.Activity.Outbox.Count);
            Assert.IsTrue(Plaiful.Activity.Queue("CRAFT").Ok);

            offline = false;
            var flush = Plaiful.Activity.FlushAsync();
            yield return TestSupport.Await(flush);
            Assert.AreEqual(2, flush.Result.Sent);
            Assert.AreEqual(0, Plaiful.Activity.Outbox.Count);

            var recent = Plaiful.Activity.RecentAsync(limit: 5);
            yield return TestSupport.Await(recent);
            Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
            Assert.AreEqual("PUZZLING", recent.Result.Value.Activities[0].Category);
        }

        [UnityTest]
        public IEnumerator A_session_is_claimed_superseded_on_the_main_thread_and_released_at_shutdown()
        {
            var http = new FakeHttp((req, i) =>
            {
                if (req.Url.EndsWith("/game/session/claim")) return FakeHttp.Json(200, "{\"session_id\":\"s-1\",\"heartbeat_interval_seconds\":30,\"stale_after_seconds\":120,\"server_time\":1798394651}");
                if (req.Url.EndsWith("/game/session/heartbeat")) return FakeHttp.Json(409, "{\"error\":\"session_superseded\"}");
                if (req.Url.EndsWith("/game/session/release")) return FakeHttp.Json(200, "{\"ok\":true}");
                return FakeHttp.Json(404, "{\"error\":\"not_found\"}");
            });
            var start = Plaiful.StartAsync(Options(http, autoClaim: true));
            yield return TestSupport.Await(start);
            Assert.IsTrue(Plaiful.Session.IsActive, Plaiful.Session.LastClaim?.ToString());
            Assert.AreEqual("s-1", Plaiful.Session.Lease.SessionId);
            var claim = JObject.Parse(Encoding.UTF8.GetString(http.Requests.First(r => r.Url.EndsWith("/claim")).Body));
            Assert.AreEqual(Device, (string)claim["device_id"]);
            Assert.AreEqual("9.9.9", (string)claim["client_version"]);

            var main = Thread.CurrentThread.ManagedThreadId;
            var onMain = false;
            PlaifulError superseded = null;
            Plaiful.Session.OnSuperseded += e =>
            {
                onMain = Thread.CurrentThread.ManagedThreadId == main;
                superseded = e;
            };
            var beat = Plaiful.Session.Keeper.HeartbeatAsync();
            yield return TestSupport.Await(beat);
            Assert.IsTrue(onMain);
            Assert.IsTrue(SessionErrors.IsSuperseded(superseded));
            Assert.AreEqual(SessionState.Superseded, Plaiful.Session.State);

            var again = Plaiful.Session.ClaimAsync(takeover: true);
            yield return TestSupport.Await(again);
            Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
            Assert.IsTrue(again.Result.Ok);
            Assert.IsTrue((bool)JObject.Parse(Encoding.UTF8.GetString(http.Requests.Last(r => r.Url.EndsWith("/claim")).Body))["takeover"]);

            Plaiful.Shutdown();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!http.Requests.Any(r => r.Url.EndsWith("/release")))
            {
                if (DateTime.UtcNow > deadline) Assert.Fail("No release at shutdown.");
                yield return null;
            }

            Assert.AreEqual("s-1", (string)JObject.Parse(Encoding.UTF8.GetString(http.Requests.First(r => r.Url.EndsWith("/release")).Body))["session_id"]);
        }

        [Test]
        public void Using_activity_or_session_before_start_throws()
        {
            Assert.Throws<InvalidOperationException>(() => _ = Plaiful.Activity);
            Assert.Throws<InvalidOperationException>(() => _ = Plaiful.Session);
        }
    }
}
