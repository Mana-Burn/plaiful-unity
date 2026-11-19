using System;
using System.Collections;
using System.IO;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlaifulSdk.Tests
{
    public class UnityHttpAndCacheTests
    {
        [UnityTest]
        public IEnumerator A_refused_connection_is_a_status_zero_response_not_an_exception()
        {
            // Port 9 (discard) on loopback: nothing listens, so the connection is refused at once, with no network.
            var send = new UnityHttp().SendAsync(new HttpRequest("GET", "http://127.0.0.1:9/") { TimeoutSeconds = 5 }, CancellationToken.None);
            yield return TestSupport.Await(send, 15);
            Assert.AreEqual(0, send.Result.Status);
            Assert.IsTrue(send.Result.IsTransportFailure);
            Assert.IsFalse(string.IsNullOrEmpty(send.Result.TransportError));
        }

        [UnityTest]
        public IEnumerator The_api_client_over_unity_http_reports_a_network_error()
        {
            var api = new ApiClient(new UnityHttp(), null, new ApiClientOptions { Retry = RetryPolicy.None, TimeoutSeconds = 5 });
            var r = api.GetJsonAsync("http://127.0.0.1:9/game/x", AuthMode.None);
            yield return TestSupport.Await(r, 15);
            Assert.AreEqual(PlaifulErrorCode.Network, r.Result.Error.Code);
        }

        [Test]
        public void The_disk_cache_works_in_the_players_data_folders()
        {
            var dir = Path.Combine(Application.temporaryCachePath, "plaiful-cache-" + Guid.NewGuid().ToString("N"));
            try
            {
                var cache = new DiskCache(dir, maxBytes: 8, maxEntries: 10);
                Assert.IsTrue(cache.Write("https://cdn/a.png", new byte[] { 1, 2, 3, 4 }, "\"a\""));
                Assert.IsTrue(cache.Write("https://cdn/b.png", new byte[] { 5, 6, 7, 8 }, "\"b\""));
                Assert.IsTrue(cache.Write("https://cdn/c.png", new byte[] { 9 }, null));
                Assert.AreEqual(2, cache.Count);
                Assert.IsNull(cache.Read("https://cdn/a.png"));
                CollectionAssert.AreEqual(new byte[] { 5, 6, 7, 8 }, new DiskCache(dir, 8, 10).Read("https://cdn/b.png"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
