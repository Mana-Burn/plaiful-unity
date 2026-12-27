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
    public class OnboardingClientTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            _dir = Path.Combine(Application.temporaryCachePath, "plaiful-onboarding-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        private static List<OnboardingStep> BuiltIn()
        {
            return new List<OnboardingStep>
            {
                new OnboardingStep { StepId = "welcome", DisplayName = "Welcome", Intent = "Teach", Children = new List<string> { "welcome.move" }, AnalyticsStepNumber = 1 },
                new OnboardingStep { StepId = "welcome.move", DisplayName = "Move", Intent = "Teach", ParentStepId = "welcome", AnalyticsStepNumber = 2 },
            };
        }

        private static string Profile(long version, JObject clientState)
        {
            return new JObject
            {
                ["profile"] = new JObject
                {
                    ["player_id"] = "uid-1", ["product"] = "game", ["auth_project_id"] = "game-fb", ["schema_version"] = 1,
                    ["profile_version"] = version, ["display_name"] = "Player", ["preferences"] = new JObject(), ["client_state"] = clientState,
                },
            }.ToString();
        }

        [UnityTest]
        public IEnumerator Plaiful_loads_onboarding_merges_it_and_saves_progress_on_the_main_thread()
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://gw.example.com",
                assetCdnUrl = "https://cdn.example.net",
                firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "AIza-test", authDomain = "game-fb.firebaseapp.com" },
            });
            var offline = false;
            var http = new FakeHttp((req, i) =>
            {
                if (offline) return HttpResponse.Failed("offline");
                if (req.Url.Contains("/game/onboarding"))
                {
                    return FakeHttp.Reply(200, Encoding.UTF8.GetBytes(
                        "{\"product\":\"game\",\"environment\":\"dev\",\"version\":4,\"steps\":[{\"step_id\":\"welcome\",\"origin\":\"override\",\"display_name\":\"Hello\"}," +
                        "{\"step_id\":\"welcome.jump\",\"origin\":\"added\",\"parent_step_id\":\"welcome\",\"display_name\":\"Jump\"}]," +
                        "\"cohort\":{\"experiment\":\"ftue\",\"cohort_id\":\"short\",\"name\":\"Short\",\"step_overrides\":{},\"disabled_steps\":[]}}"), "ETag", "\"v4-short\"");
                }

                if (req.Url.EndsWith("/game/player-profile") && req.Method == "PATCH")
                {
                    var body = JObject.Parse(Encoding.UTF8.GetString(req.Body));
                    return FakeHttp.Json(200, Profile(3, (JObject)body["client_state"]));
                }

                return FakeHttp.Json(404, "{\"error\":\"not_found\"}");
            });
            var start = Plaiful.StartAsync(new PlaifulStartOptions
            {
                Config = config,
                Http = http,
                CacheDirectory = Path.Combine(_dir, "cache"),
                TokenProvider = new StaticTokenProvider("player-token", "uid-1"),
            });
            yield return TestSupport.Await(start);
            Assert.IsNotNull(Plaiful.Onboarding);

            var main = Thread.CurrentThread.ManagedThreadId;
            var load = Plaiful.Onboarding.LoadAsync();
            yield return TestSupport.Await(load);
            Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
            Assert.IsTrue(load.Result.Ok);
            Assert.AreEqual(OnboardingSource.Network, load.Result.Value.Source);
            Assert.AreEqual(4, load.Result.Value.Version);
            var read = http.Requests.First(r => r.Url.Contains("/game/onboarding"));
            Assert.AreEqual("https://gw.example.com/game/onboarding?build=" + Uri.EscapeDataString(Application.version), read.Url);
            Assert.AreEqual("Bearer player-token", read.Headers["Authorization"]);
            Assert.AreEqual("short", Plaiful.Onboarding.Tracker.CohortId);

            var manifest = Plaiful.Onboarding.Merge(BuiltIn());
            Assert.AreEqual("Hello", manifest.Get("welcome").DisplayName);
            CollectionAssert.AreEqual(new[] { "welcome.move", "welcome.jump" }, manifest.Get("welcome").Children);
            Assert.AreEqual(OnboardingStepOrigin.Added, manifest.OriginOf("welcome.jump"));
            Assert.IsFalse(Plaiful.Onboarding.TrackTriggered(manifest.Get("welcome"))); // analytics is off without an ingest URL

            // Offline next launch: the kept copy.
            offline = true;
            var kept = Plaiful.Onboarding.LoadAsync();
            yield return TestSupport.Await(kept);
            Assert.AreEqual(OnboardingSource.Cache, kept.Result.Value.Source);
            Assert.AreEqual(4, kept.Result.Value.Version);
            Assert.IsTrue(Plaiful.Onboarding.TryGetCached(null, out var cached));
            Assert.AreEqual("short", cached.Cohort.CohortId);
            offline = false;

            var profile = PlayerProfile.Read(JObject.Parse(Profile(2, new JObject { ["save_slot"] = 1 })), null, null, null);
            var progress = Plaiful.Onboarding.Progress.Load(profile);
            progress.MarkCompleted("welcome", DateTime.UtcNow);
            var save = Plaiful.Onboarding.Progress.SaveAsync(profile, progress);
            yield return TestSupport.Await(save);
            Assert.AreEqual(main, Thread.CurrentThread.ManagedThreadId);
            Assert.IsTrue(save.Result.Ok, save.Result.ToString());
            Assert.AreEqual(3, save.Result.Value.Profile.ProfileVersion);
            var patch = JObject.Parse(Encoding.UTF8.GetString(http.Requests.Last(r => r.Method == "PATCH").Body));
            Assert.AreEqual(2, (long)patch["expected_version"]);
            Assert.AreEqual(1, (int)patch["client_state"]["save_slot"]);
            Assert.IsTrue((bool)patch["client_state"]["ftue"]["steps"]["welcome"]["completed"]);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [Test]
        public void Using_onboarding_before_start_throws()
        {
            Assert.Throws<InvalidOperationException>(() => _ = Plaiful.Onboarding);
        }
    }
}
