using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using PlaifulSdk.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    public class CliSessionTests
    {
        [Test]
        public void Reads_the_cli_credentials_shape_without_needing_the_file()
        {
            var c = CliSession.Parse("{\n  \"api_url\": \"https://p2rfkd5mn8.execute-api.us-west-1.amazonaws.com\",\n  \"token\": \"t-1\",\n  \"email\": \"a@studio.com\",\n  \"expires_at\": \"2099-01-01T00:00:00.000Z\"\n}\n");
            Assert.AreEqual("t-1", c.Token);
            Assert.AreEqual("a@studio.com", c.Email);
            Assert.AreEqual(new DateTime(2099, 1, 1, 0, 0, 0, DateTimeKind.Utc), c.ExpiresUtc);
            Assert.IsTrue(c.IsValidFor("https://p2rfkd5mn8.execute-api.us-west-1.amazonaws.com/", DateTime.UtcNow));
            Assert.IsFalse(c.IsValidFor("https://other.example.com", DateTime.UtcNow), "a login for another partner API isn't used");
            Assert.IsFalse(c.IsValidFor(c.ApiUrl, new DateTime(2100, 1, 1)), "an expired login isn't used");
            Assert.IsFalse(c.Marker.Contains("t-1"), "the sign-out marker never holds the token");
            Assert.IsNull(CliSession.Parse("{\"email\":\"x\"}"));
            Assert.IsNull(CliSession.Parse("not json"));
            StringAssert.EndsWith(Path.Combine(".plaiful", "credentials"), CliSession.CredentialsPath.Replace('/', Path.DirectorySeparatorChar));
        }
    }

    public class ProdGuardTests
    {
        [Test]
        public void Prod_asks_in_the_editor_and_needs_the_flag_in_batch_mode()
        {
            Assert.AreEqual(ProdDecision.Allow, ProdGuard.Decide(PlaifulEnvironment.Dev, true, false));
            Assert.AreEqual(ProdDecision.Allow, ProdGuard.Decide(PlaifulEnvironment.Staging, false, false));
            Assert.AreEqual(ProdDecision.Ask, ProdGuard.Decide(PlaifulEnvironment.Prod, false, true), "a person is always asked");
            Assert.AreEqual(ProdDecision.Refuse, ProdGuard.Decide(PlaifulEnvironment.Prod, true, false));
            Assert.AreEqual(ProdDecision.AllowFlagged, ProdGuard.Decide(PlaifulEnvironment.Prod, true, true));
            StringAssert.Contains("PLAIFUL_ALLOW_PROD=1", ProdGuard.RefusalMessage("siege"));
        }

        [Test]
        public void The_flag_is_the_variable_or_the_argument()
        {
            Assert.IsTrue(ProdGuard.IsAllowFlag("1", null));
            Assert.IsTrue(ProdGuard.IsAllowFlag(" true ", null));
            Assert.IsTrue(ProdGuard.IsAllowFlag(null, new[] { "Unity.exe", "-batchmode", "-plaifulAllowProd" }));
            Assert.IsFalse(ProdGuard.IsAllowFlag("0", new[] { "-batchmode" }));
            Assert.IsFalse(ProdGuard.IsAllowFlag(string.Empty, null));
        }

        [Test]
        public void The_build_targets_defines_name_its_environment()
        {
            Assert.AreEqual(PlaifulEnvironment.Prod, ProdGuard.EnvironmentFromDefines("FOO;PLAIFUL_ENV_PROD"));
            Assert.AreEqual(PlaifulEnvironment.Prod, ProdGuard.EnvironmentFromDefines("PLAIFUL_ENV_DEV;PLAIFUL_ENV_PROD"), "prod wins, as in PlaifulConfig");
            Assert.AreEqual(PlaifulEnvironment.Staging, ProdGuard.EnvironmentFromDefines(" PLAIFUL_ENV_STAGING "));
            Assert.IsNull(ProdGuard.EnvironmentFromDefines("PLAIFUL_ENV_PRODUCTION;UNITY_X"));
            Assert.IsNull(ProdGuard.EnvironmentFromDefines(null));
        }
    }

    public class ConfigFileImportTests
    {
        private const string File1 = @"{ ""format"": ""plaiful-client-config/1"", ""product"": ""roadforge"", ""written_by"": ""plaiful 0.18.0"",
  ""environments"": { ""dev"": { ""productId"": ""roadforge"", ""environment"": ""dev"", ""apiBaseUrl"": ""https://abc.example.com/"",
    ""assetCdnUrl"": ""https://d1.example.net"", ""analyticsIngestKey"": ""pak_dev_abc"",
    ""firebase"": { ""projectId"": ""roadforge-fb"", ""webApiKey"": ""AIza-test"", ""authDomain"": null } } },
  ""missing"": { ""staging"": ""its CDN isn't known yet"" } }";

        private string _path;
        private PlaifulConfig _config;

        [SetUp]
        public void SetUp()
        {
            _path = Path.Combine(Path.GetTempPath(), "plaiful-config-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(_path, File1);
            _config = ScriptableObject.CreateInstance<PlaifulConfig>();
        }

        [TearDown]
        public void TearDown()
        {
            File.Delete(_path);
            UnityEngine.Object.DestroyImmediate(_config);
        }

        [Test]
        public void Only_the_cli_files_path_is_watched()
        {
            Assert.IsTrue(ConfigFileImport.IsConfigFile("Assets/Plaiful/plaiful-config.json"));
            Assert.IsTrue(ConfigFileImport.IsConfigFile("Assets\\Plaiful\\plaiful-config.json"));
            Assert.IsFalse(ConfigFileImport.IsConfigFile("Assets/Other/plaiful-config.json"));
        }

        [UnityTest]
        public IEnumerator Writes_what_the_file_has_and_says_what_it_lacks()
        {
            var task = ConfigFileImport.ImportAsync(_path, _config, false);
            yield return TestSupport.Await(task);
            var dev = _config.Get(PlaifulEnvironment.Dev);
            Assert.AreEqual("https://abc.example.com", dev.apiBaseUrl);
            Assert.AreEqual("pak_dev_abc", dev.analyticsIngestKey);
            Assert.AreEqual("roadforge-fb.firebaseapp.com", dev.firebase.authDomain);
            var staging = task.Result.Find(l => l.Environment == PlaifulEnvironment.Staging);
            Assert.IsFalse(staging.Written);
            StringAssert.Contains("its CDN isn't known yet", staging.Detail);
            Assert.IsNull(ConfigValues.Clean(_config.Get(PlaifulEnvironment.Prod).apiBaseUrl), "an environment the file lacks stays as it was");
        }

        [UnityTest]
        public IEnumerator A_file_for_another_product_is_not_imported_unless_replacing()
        {
            _config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig { productId = "siege", apiBaseUrl = "https://siege.example.com" });
            var refused = ConfigFileImport.ImportAsync(_path, _config, false);
            yield return TestSupport.Await(refused);
            Assert.AreEqual("https://siege.example.com", _config.Get(PlaifulEnvironment.Dev).apiBaseUrl);
            StringAssert.Contains("not imported", refused.Result[0].Detail);

            var replaced = ConfigFileImport.ImportAsync(_path, _config, true);
            yield return TestSupport.Await(replaced);
            Assert.AreEqual("roadforge", _config.ProductId);
            Assert.AreEqual("https://abc.example.com", _config.Get(PlaifulEnvironment.Dev).apiBaseUrl);
        }

        [UnityTest]
        public IEnumerator A_file_that_isnt_one_writes_nothing()
        {
            File.WriteAllText(_path, "{ \"environments\": {} }");
            var task = ConfigFileImport.ImportAsync(_path, _config, false);
            yield return TestSupport.Await(task);
            Assert.IsFalse(task.Result[0].Written);
            StringAssert.Contains("format", task.Result[0].Detail);
            Assert.IsNull(_config.ProductId);
        }
    }

    public class BuildConfigStepTests
    {
        private const string Folder = "Assets/PlaifulBuildStepTemp";

        [TearDown]
        public void TearDown()
        {
            if (File.Exists(BuildConfigStep.BackupPath)) File.Delete(BuildConfigStep.BackupPath);
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void A_build_carries_only_its_environment_and_the_asset_is_restored()
        {
            AssetDatabase.CreateFolder("Assets", "PlaifulBuildStepTemp");
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            foreach (var env in PlaifulEnvironments.All)
            {
                config.Set(env, new EnvironmentConfig
                {
                    productId = "game",
                    apiBaseUrl = "https://" + env.ToId() + ".gw.example.com",
                    analyticsIngestUrl = "https://" + env.ToId() + ".ingest.example.com/game/events",
                    analyticsIngestKey = "key-" + env.ToId(),
                    firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "k", authDomain = "game-fb.firebaseapp.com" },
                });
            }

            config.SelectedEnvironment = PlaifulEnvironment.Dev;
            config.GoogleSignIn = new GoogleSignInConfig { desktopClientId = "cid" };
            AssetDatabase.CreateAsset(config, Folder + "/PlaifulConfig.asset");
            AssetDatabase.SaveAssets();

            BuildConfigStep.Strip(config, PlaifulEnvironment.Staging);
            Assert.AreEqual(PlaifulEnvironment.Staging, config.SelectedEnvironment);
            Assert.AreEqual("key-staging", config.Get(PlaifulEnvironment.Staging).analyticsIngestKey);
            Assert.IsNull(config.Get(PlaifulEnvironment.Dev).analyticsIngestKey);
            Assert.IsNull(config.Get(PlaifulEnvironment.Prod).apiBaseUrl);
            Assert.IsNull(config.Get(PlaifulEnvironment.Prod).analyticsIngestKey);
            Assert.AreEqual("cid", config.GoogleSignIn.desktopClientId);
            var onDisk = File.ReadAllText(Folder + "/PlaifulConfig.asset");
            StringAssert.DoesNotContain("key-dev", onDisk);
            StringAssert.DoesNotContain("key-prod", onDisk);
            Assert.IsTrue(File.Exists(BuildConfigStep.BackupPath));

            Assert.IsTrue(BuildConfigStep.RestoreIfBackedUp());
            Assert.AreEqual(PlaifulEnvironment.Dev, config.SelectedEnvironment);
            Assert.AreEqual("key-dev", config.Get(PlaifulEnvironment.Dev).analyticsIngestKey);
            Assert.AreEqual("https://prod.gw.example.com", config.Get(PlaifulEnvironment.Prod).apiBaseUrl);
            Assert.IsFalse(File.Exists(BuildConfigStep.BackupPath));
            Assert.IsFalse(BuildConfigStep.RestoreIfBackedUp());
        }
    }

    public class SampleReadTests
    {
        private static PlaifulConfig Config()
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://gw.example.com",
                assetCdnUrl = "https://cdn.example.net",
                firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "AIza-test", authDomain = "game-fb.firebaseapp.com" },
            });
            return config;
        }

        [UnityTest]
        public IEnumerator Explains_when_anonymous_sign_in_is_off()
        {
            var config = Config();
            var http = new FakeHttp((r, i) => FakeHttp.Json(400, "{\"error\":{\"code\":400,\"message\":\"ADMIN_ONLY_OPERATION\"}}"));
            var t = SetupValidator.CheckSampleReadAsync(config, null, http, new MemorySessionStore());
            yield return TestSupport.Await(t);
            var check = t.Result[0];
            Assert.AreEqual(CheckState.Warn, check.State);
            StringAssert.Contains("Anonymous sign-in is off in game-fb", check.Detail);
            StringAssert.Contains("Authentication > Sign-in method > Anonymous", check.Detail);
            UnityEngine.Object.DestroyImmediate(config);
        }

        [UnityTest]
        public IEnumerator Reports_an_access_mode_that_refuses_anonymous_players()
        {
            var config = Config();
            var http = new FakeHttp((r, i) =>
            {
                if (r.Url.Contains("accounts:signUp")) return FakeHttp.Json(200, "{\"idToken\":\"t\",\"refreshToken\":\"R\",\"expiresIn\":\"3600\",\"localId\":\"uid-v\"}");
                if (r.Url.EndsWith("/game/player-profile")) return FakeHttp.Json(403, "{\"error\":\"not_approved\"}");
                return FakeHttp.Json(404, "{}");
            });
            var t = SetupValidator.CheckSampleReadAsync(config, null, http, new MemorySessionStore());
            yield return TestSupport.Await(t);
            Assert.AreEqual(CheckState.Pass, t.Result[0].State, t.Result[0].Detail);
            Assert.AreEqual(CheckState.Skip, t.Result[1].State, "no partner session: no agent to read");
            Assert.AreEqual(CheckState.Warn, t.Result[2].State);
            StringAssert.Contains("403 not_approved", t.Result[2].Detail);
            UnityEngine.Object.DestroyImmediate(config);
        }
    }

    /// <summary>Analytics over the real UnityWebRequest transport, against a fake ingest on 127.0.0.1.</summary>
    public class AnalyticsLocalServerTests
    {
        private HttpListener _listener;
        private string _url;
        private string _dir;
        private readonly List<(string Auth, string Encoding, JObject Body)> _received = new List<(string, string, JObject)>();
        private Func<int, (int Status, string Body, string RetryAfter)> _reply;

        [SetUp]
        public void SetUp()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _url = "http://127.0.0.1:" + port + "/game/events";
            _listener = new HttpListener();
            _listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            _listener.Start();
            _dir = Path.Combine(Application.temporaryCachePath, "plaiful-ingest-" + Guid.NewGuid().ToString("N"));
            _ = Task.Run(ServeAsync); // off the main thread, so the fake ingest never waits on a frame
        }

        [TearDown]
        public void TearDown()
        {
            _listener.Stop();
            _listener.Close();
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await _listener.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }

                byte[] bytes;
                using (var ms = new MemoryStream())
                {
                    ctx.Request.InputStream.CopyTo(ms);
                    bytes = ms.ToArray();
                }

                var enc = ctx.Request.Headers["Content-Encoding"];
                if (enc == "gzip")
                {
                    using (var z = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress))
                    using (var o = new MemoryStream())
                    {
                        z.CopyTo(o);
                        bytes = o.ToArray();
                    }
                }

                JObject body;
                lock (_received)
                {
                    body = JObject.Parse(Encoding.UTF8.GetString(bytes));
                    _received.Add((ctx.Request.Headers["Authorization"], enc, body));
                }

                var (status, text, retryAfter) = _reply(_received.Count);
                if (text == null) text = "{\"accepted\":" + ((JArray)body["events"]).Count + ",\"rejected\":[],\"product\":\"game\",\"environment\":\"dev\",\"durability\":\"stored\"}";
                var reply = Encoding.UTF8.GetBytes(text);
                ctx.Response.StatusCode = status;
                if (retryAfter != null) ctx.Response.Headers["Retry-After"] = retryAfter;
                ctx.Response.ContentType = "application/json";
                ctx.Response.OutputStream.Write(reply, 0, reply.Length);
                ctx.Response.Close();
            }
        }

        private AnalyticsClient Client(DateTimeOffset[] clock)
        {
            var settings = new EnvironmentConfig { productId = "game", analyticsIngestUrl = _url, analyticsIngestKey = "ik_local" };
            return new AnalyticsClient(settings, PlaifulEnvironment.Dev, new UnityHttp(), new AnalyticsClientOptions
            {
                QueueDirectory = _dir,
                DeviceId = "device-1",
                Runtime = new AnalyticsRuntime { Clock = () => clock[0] },
            });
        }

        [UnityTest]
        public IEnumerator Sends_gzipped_batches_honours_Retry_After_and_keeps_the_queue_on_disk()
        {
            _reply = n => n == 1 ? (429, "{\"message\":\"Too Many Requests\"}", "20") : (200, null, null);
            var clock = new[] { DateTimeOffset.UtcNow };
            var client = Client(clock);
            Assert.IsTrue(client.Enabled, string.Join(", ", client.Missing));
            client.SetUser("uid-1");
            Assert.IsTrue(client.Track("level_started", new Dictionary<string, object> { ["level"] = 1 }));
            Assert.IsTrue(client.Track("level_won"));

            var first = client.FlushNowAsync();
            yield return TestSupport.Await(first);
            Assert.AreEqual(1, _received.Count);
            Assert.AreEqual("Bearer ik_local", _received[0].Auth);
            Assert.AreEqual("gzip", _received[0].Encoding);
            Assert.AreEqual("uid-1", (string)_received[0].Body["defaults"]["user_id"]);
            Assert.AreEqual(2, client.Backlog, "a 429 keeps the events");
            Assert.AreEqual(1, Directory.GetFiles(_dir, "dev-game-*.json").Length, "the queue is on disk");

            clock[0] = clock[0].AddSeconds(10);
            var early = client.FlushNowAsync();
            yield return TestSupport.Await(early);
            Assert.AreEqual(1, _received.Count, "nothing is sent before Retry-After");

            clock[0] = clock[0].AddSeconds(11);
            var later = client.FlushNowAsync();
            yield return TestSupport.Await(later);
            Assert.AreEqual(2, _received.Count);
            Assert.AreEqual((string)_received[0].Body["events"][0]["event_id"], (string)_received[1].Body["events"][0]["event_id"], "the same event ids are retried");
            Assert.AreEqual(0, client.Backlog);
            client.Stop();
        }
    }
}
