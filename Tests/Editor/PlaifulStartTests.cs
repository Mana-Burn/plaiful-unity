using System;
using System.Collections;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    public class PlaifulStartTests
    {
        private string _cacheDir;

        [SetUp]
        public void SetUp()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            _cacheDir = Path.Combine(Application.temporaryCachePath, "plaiful-start-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            Plaiful.Shutdown();
            Plaiful.TokenProvider = null;
            if (Directory.Exists(_cacheDir)) Directory.Delete(_cacheDir, true);
        }

        [Test]
        public void Using_a_module_before_start_throws()
        {
            Assert.Throws<InvalidOperationException>(() => _ = Plaiful.Content);
            Assert.Throws<InvalidOperationException>(() => _ = Plaiful.Assets);
        }

        [UnityTest]
        public IEnumerator An_incomplete_config_starts_and_every_call_says_not_configured()
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig { productId = "game" });
            var http = new FakeHttp((req, i) => FakeHttp.Json(200, "{}"));
            var start = Plaiful.StartAsync(new PlaifulStartOptions { Config = config, Http = http, CacheDirectory = _cacheDir });
            yield return TestSupport.Await(start);
            Assert.IsFalse(start.Result.Ok);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, start.Result.Error.Code);
            StringAssert.Contains("apiBaseUrl", start.Result.Error.Message);
            Assert.IsTrue(Plaiful.IsStarted);

            var list = Plaiful.Content.ListAsync("npc-portraits");
            yield return TestSupport.Await(list);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, list.Result.Error.Code);
            Assert.IsEmpty(http.Requests);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator A_complete_config_lists_records_from_the_product_gateway_with_the_players_token()
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Staging, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://gw.example.com/",
                assetCdnUrl = "https://cdn.example.net",
                firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "AIza-test", authDomain = "game-fb.firebaseapp.com" },
            });
            var http = new FakeHttp((req, i) => FakeHttp.Json(200, "{\"items\":[{\"uuid\":\"a\"},{\"uuid\":\"b\"}],\"count\":2}"));
            var start = Plaiful.StartAsync(new PlaifulStartOptions
            {
                Config = config,
                Environment = PlaifulEnvironment.Staging,
                Http = http,
                CacheDirectory = _cacheDir,
                TokenProvider = new StaticTokenProvider("player-token", "uid-1"),
            });
            yield return TestSupport.Await(start);
            Assert.IsTrue(start.Result.Ok, start.Result.ToString());
            Assert.AreEqual(PlaifulEnvironment.Staging, Plaiful.Environment);
            Assert.AreEqual("https://gw.example.com", Plaiful.Settings.apiBaseUrl);

            var list = Plaiful.Content.ListAsync("npc-portraits");
            yield return TestSupport.Await(list);
            Assert.IsTrue(list.Result.Ok, list.Result.ToString());
            Assert.AreEqual(2, list.Result.Value.Count);
            StringAssert.StartsWith("https://gw.example.com/game/npc-portraits?limit=", http.Requests[0].Url);
            Assert.AreEqual("Bearer player-token", http.Requests[0].Headers["Authorization"]);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator Records_and_the_map_are_kept_on_the_disk_cache_and_revalidated()
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://gw.example.com",
                assetCdnUrl = "https://cdn.example.net",
                ovidApiUrl = "https://ovid.example.com",
            });
            var http = new FakeHttp((req, i) =>
            {
                if (req.Headers.ContainsKey("If-None-Match")) return FakeHttp.Reply(304, null, "ETag", req.Headers["If-None-Match"]);
                return req.Url.Contains("/game/ovid/map")
                    ? FakeHttp.Reply(200, Encoding.UTF8.GetBytes("{\"locations\":[{\"source_uuid\":\"s1\",\"name\":\"Haven\"}],\"count\":1}"), "ETag", "W/\"m1\"")
                    : FakeHttp.Reply(200, Encoding.UTF8.GetBytes("{\"items\":[{\"uuid\":\"a\"}],\"count\":1}"), "ETag", "\"v1\"");
            });
            var start = Plaiful.StartAsync(new PlaifulStartOptions
            {
                Config = config,
                Http = http,
                CacheDirectory = _cacheDir,
                TokenProvider = new StaticTokenProvider("player-token", "uid-1"),
            });
            yield return TestSupport.Await(start);

            Assert.IsFalse(Plaiful.Content.TryGetCached("monsters", out _));
            var first = Plaiful.Content.ListAsync("monsters");
            yield return TestSupport.Await(first);
            Assert.IsFalse(first.Result.FromCache);
            Assert.IsTrue(Plaiful.Content.TryGetCached("monsters", out var kept));
            Assert.AreEqual("a", (string)kept[0]["uuid"]);
            var again = Plaiful.Content.ListAsync("monsters");
            yield return TestSupport.Await(again);
            Assert.AreEqual(CacheSource.Revalidated, again.Result.Cache.Source);
            Assert.AreEqual("\"v1\"", http.Requests[1].Headers["If-None-Match"]);

            var map = Plaiful.Ovid.GetMapAsync("SETTLEMENT");
            yield return TestSupport.Await(map);
            Assert.IsTrue(map.Result.Ok, map.Result.ToString());
            Assert.IsTrue(Plaiful.Ovid.TryGetCachedMap("SETTLEMENT", out var places));
            Assert.AreEqual("Haven", places.Locations[0].Name);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator Without_a_signed_in_player_record_reads_are_refused_locally()
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig { productId = "game", apiBaseUrl = "https://gw.example.com", assetCdnUrl = "https://cdn.example.net" });
            var http = new FakeHttp((req, i) => FakeHttp.Json(200, "[]"));
            var start = Plaiful.StartAsync(new PlaifulStartOptions { Config = config, Http = http, CacheDirectory = _cacheDir });
            yield return TestSupport.Await(start);
            var list = Plaiful.Content.ListAsync("npc-portraits");
            yield return TestSupport.Await(list);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, list.Result.Error.Code);
            Assert.IsEmpty(http.Requests);
            UnityEngine.Object.DestroyImmediate(config);
        }
    }
}
