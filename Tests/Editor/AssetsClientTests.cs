using System;
using System.Collections;
using System.IO;
using System.Threading;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    public class AssetsClientTests
    {
        private const string Cdn = "https://cdn.example.net";
        private string _cacheDir;
        private byte[] _png;

        [SetUp]
        public void SetUp()
        {
            _cacheDir = Path.Combine(Application.temporaryCachePath, "plaiful-tests-" + Guid.NewGuid().ToString("N"));
            var source = new Texture2D(16, 8, TextureFormat.RGBA32, false);
            _png = source.EncodeToPNG();
            UnityEngine.Object.DestroyImmediate(source);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_cacheDir)) Directory.Delete(_cacheDir, true);
        }

        private AssetsClient Client(FakeHttp http)
        {
            return new AssetsClient(http, Cdn, new DiskCache(_cacheDir), new AssetsClientOptions { Retry = RetryPolicy.None });
        }

        [UnityTest]
        public IEnumerator Falls_back_png_jpg_and_resumes_on_the_main_thread()
        {
            var mainId = Thread.CurrentThread.ManagedThreadId;
            var http = new FakeHttp((req, i) => req.Url.Contains(".jpg") ? FakeHttp.Reply(200, _png, "ETag", "\"e1\"") : FakeHttp.Reply(403));
            var record = JObject.Parse("{\"uuid\":\"u1\",\"render_status\":\"success\"}");
            var task = Client(http).LoadTextureAsync(record);
            var resumedOn = -1;
            yield return TestSupport.Await(task);
            var r = task.Result;
            Assert.IsTrue(r.Ok, r.ToString());
            Assert.AreEqual(16, r.Value.width);
            Assert.AreEqual(8, r.Value.height);
            Assert.AreEqual(Cdn + "/u1/u1.png", http.Requests[0].Url);
            Assert.AreEqual(Cdn + "/u1/u1.jpg", http.Requests[1].Url);
            UnityEngine.Object.DestroyImmediate(r.Value);

            // Game code awaiting on the main thread continues on the main thread, though the transport answered on a pool thread.
            var check = AwaitAndRecordThread(Client(http), record, id => resumedOn = id);
            yield return TestSupport.Await(check);
            Assert.AreEqual(mainId, resumedOn);
        }

        [UnityTest]
        public IEnumerator Called_from_a_pool_thread_the_texture_is_still_made_on_the_main_thread()
        {
            var http = new FakeHttp((req, i) => FakeHttp.Reply(200, _png));
            var client = Client(http);
            var record = JObject.Parse("{\"uuid\":\"u9\",\"image_hash\":\"h9\"}");
            // Creating a Texture2D off the main thread throws; the dispatcher must hop back first.
            var task = System.Threading.Tasks.Task.Run(() => client.LoadTextureAsync(record));
            yield return TestSupport.Await(task);
            Assert.IsTrue(task.Result.Ok, task.Result.ToString());
            UnityEngine.Object.DestroyImmediate(task.Result.Value);
        }

        [UnityTest]
        public IEnumerator Revalidates_with_the_etag_and_serves_304_from_disk()
        {
            var http = new FakeHttp((req, i) =>
                req.Headers.TryGetValue("If-None-Match", out var etag) && etag == "\"e1\""
                    ? FakeHttp.Reply(304, null, "ETag", "\"e1\"")
                    : FakeHttp.Reply(200, _png, "ETag", "\"e1\""));
            var record = JObject.Parse("{\"uuid\":\"u2\",\"render_status\":\"success\"}");
            var client = Client(http);
            var first = client.LoadTextureAsync(record);
            yield return TestSupport.Await(first);
            Assert.IsTrue(first.Result.Ok);
            Assert.IsTrue(client.Cache.TryGetEntry(Cdn + "/u2/u2.png", out var entry));
            Assert.AreEqual("\"e1\"", entry.ETag);

            var second = client.LoadTextureAsync(record);
            yield return TestSupport.Await(second);
            Assert.IsTrue(second.Result.Ok);
            Assert.AreEqual(2, http.Requests.Count);
            Assert.AreEqual("\"e1\"", http.Requests[1].Headers["If-None-Match"]);
            UnityEngine.Object.DestroyImmediate(first.Result.Value);
            UnityEngine.Object.DestroyImmediate(second.Result.Value);
        }

        [UnityTest]
        public IEnumerator A_hash_versioned_url_is_served_from_disk_without_a_request()
        {
            var http = new FakeHttp((req, i) => FakeHttp.Reply(200, _png, "ETag", "\"e1\""));
            var record = JObject.Parse("{\"uuid\":\"u3\",\"image_hash\":\"abc\"}");
            var client = Client(http);
            var first = client.LoadTextureAsync(record);
            yield return TestSupport.Await(first);
            Assert.AreEqual(Cdn + "/u3/u3.png?v=abc", http.Requests[0].Url);
            var second = client.LoadTextureAsync(record);
            yield return TestSupport.Await(second);
            Assert.IsTrue(second.Result.Ok);
            Assert.AreEqual(1, http.Requests.Count);
            UnityEngine.Object.DestroyImmediate(first.Result.Value);
            UnityEngine.Object.DestroyImmediate(second.Result.Value);
        }

        [UnityTest]
        public IEnumerator Reports_missing_files_bad_bytes_and_records_without_an_image()
        {
            var missing = Client(new FakeHttp((req, i) => FakeHttp.Reply(403)));
            var a = missing.LoadTextureAsync(JObject.Parse("{\"uuid\":\"u4\",\"image_hash\":\"h\"}"));
            yield return TestSupport.Await(a);
            Assert.AreEqual(PlaifulErrorCode.NotFound, a.Result.Error.Code);
            Assert.AreEqual("asset_missing", a.Result.Error.ServerCode);

            var html = Client(new FakeHttp((req, i) => FakeHttp.Reply(200, System.Text.Encoding.UTF8.GetBytes("<html>error</html>"))));
            var b = html.LoadTextureAsync(JObject.Parse("{\"uuid\":\"u5\",\"image_hash\":\"h\"}"));
            yield return TestSupport.Await(b);
            Assert.AreEqual(PlaifulErrorCode.InvalidResponse, b.Result.Error.Code);
            Assert.IsFalse(html.Cache.TryGetEntry(Cdn + "/u5/u5.png?v=h", out _));

            var pending = Client(new FakeHttp((req, i) => FakeHttp.Reply(200, _png)));
            var c = pending.LoadTextureAsync(JObject.Parse("{\"uuid\":\"u6\",\"render_status\":\"pending\"}"));
            yield return TestSupport.Await(c);
            Assert.AreEqual("no_file", c.Result.Error.ServerCode);

            var offline = Client(new FakeHttp((req, i) => HttpResponse.Failed("offline")));
            var d = offline.LoadTextureAsync(JObject.Parse("{\"uuid\":\"u7\",\"image_hash\":\"h\"}"));
            yield return TestSupport.Await(d);
            Assert.AreEqual(PlaifulErrorCode.Network, d.Result.Error.Code);

            var unconfigured = new AssetsClient(new FakeHttp((req, i) => FakeHttp.Reply(200, _png)), null);
            var e = unconfigured.LoadTextureAsync(JObject.Parse("{\"uuid\":\"u8\",\"image_hash\":\"h\"}"));
            yield return TestSupport.Await(e);
            Assert.AreEqual(PlaifulErrorCode.NotConfigured, e.Result.Error.Code);
        }

        private static async System.Threading.Tasks.Task AwaitAndRecordThread(AssetsClient client, JObject record, Action<int> onResumed)
        {
            var r = await client.LoadTextureAsync(record);
            onResumed(Thread.CurrentThread.ManagedThreadId);
            if (r.Ok) UnityEngine.Object.DestroyImmediate(r.Value);
        }
    }
}
