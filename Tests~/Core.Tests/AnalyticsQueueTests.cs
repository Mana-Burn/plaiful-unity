using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class AnalyticsQueueTests
    {
        private const string Url = "https://ingest.example.com/game/events";
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

        public AnalyticsQueueTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        private static AnalyticsSettings Settings(Action<AnalyticsSettings> edit = null)
        {
            var s = new AnalyticsSettings
            {
                Url = Url, Key = "ik_test", Product = "game", Environment = "dev",
                DeviceId = "dev-1", SessionId = "s-1", Platform = "windows", AppVersion = "1.0",
            };
            edit?.Invoke(s);
            return s;
        }

        private static AnalyticsQueue Queue(IHttp http, FakeClock clock, IEventStore store = null, Action<AnalyticsSettings> edit = null, Func<double> random = null, Func<byte[], byte[]> compress = null)
        {
            var n = 0;
            return new AnalyticsQueue(Settings(edit), http, store ?? new MemoryEventStore(), new AnalyticsRuntime
            {
                Clock = () => clock.Now,
                Random = random ?? (() => 0.5),
                NewId = () => "e" + Interlocked.Increment(ref n),
                Compress = compress,
            });
        }

        private static HttpResponse Ack(int accepted, string rejected = "[]", string env = "dev")
        {
            return FakeHttp.Json(200, "{\"accepted\":" + accepted + ",\"rejected\":" + rejected + ",\"deduplicated\":[],\"product\":\"game\",\"environment\":\"" + env + "\",\"durability\":\"stored\"}");
        }

        private static HttpResponse AckAll(HttpRequest r, int i)
        {
            return Ack(((JArray)Sent(r)["events"]).Count);
        }

        private static JObject Sent(HttpRequest r)
        {
            var bytes = r.Body;
            if (r.Headers.TryGetValue("Content-Encoding", out var enc) && enc == "gzip")
            {
                using (var input = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    input.CopyTo(output);
                    bytes = output.ToArray();
                }
            }

            return JObject.Parse(Encoding.UTF8.GetString(bytes));
        }

        private static async Task Flush(AnalyticsQueue q)
        {
            q.RequestFlush();
            await q.PumpAsync();
        }

        [Fact]
        public async Task Without_a_key_or_url_it_is_a_no_op()
        {
            var http = new FakeHttp();
            var q = Queue(http, new FakeClock(T0), edit: s => s.Key = null);
            Assert.False(q.Enabled);
            Assert.Contains("analyticsIngestKey", q.Missing);
            Assert.False(q.Track("level_started"));
            await Flush(q);
            Assert.Empty(http.Requests);
            Assert.False(Queue(http, new FakeClock(T0), edit: s => s.Url = "http://ingest.example.com/game/events").Enabled);
            Assert.True(Queue(http, new FakeClock(T0), edit: s => s.Url = "http://127.0.0.1:8080/game/events").Enabled);
            Assert.False(Queue(http, new FakeClock(T0), edit: s => s.Url = Url + "?x=1").Enabled);
        }

        [Fact]
        public async Task Sends_a_gzipped_batch_with_the_ingest_key_and_hoisted_defaults()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp(AckAll);
            var q = Queue(http, clock);
            var statuses = new List<AnalyticsStatus>();
            q.StatusChanged += statuses.Add;
            q.SetUser("uid-1");
            Assert.True(q.Track("level_started", new Dictionary<string, object> { ["level"] = 3 }));
            Assert.True(q.Track("level_won", new JObject { ["stars"] = 2 }));
            Assert.True(q.Track("shop_opened", new { tab = "weapons" }));
            await Flush(q);

            var r = Assert.Single(http.Requests);
            Assert.Equal("POST", r.Method);
            Assert.Equal(Url, r.Url);
            Assert.Equal("Bearer ik_test", r.Headers["Authorization"]);
            Assert.Equal("gzip", r.Headers["Content-Encoding"]);
            Assert.Equal("application/json", r.Headers["Content-Type"]);
            Assert.False(r.Headers.ContainsKey(ContractVersion.HeaderName));
            var body = Sent(r);
            Assert.Equal("dev", (string)body["environment"]);
            var defaults = (JObject)body["defaults"];
            Assert.Equal("dev-1", (string)defaults["device_id"]);
            Assert.Equal("uid-1", (string)defaults["user_id"]);
            Assert.Equal("s-1", (string)defaults["session_id"]);
            Assert.Equal("windows", (string)defaults["platform"]);
            Assert.Equal("1.0", (string)defaults["app_version"]);
            var events = (JArray)body["events"];
            Assert.Equal(3, events.Count);
            Assert.Equal("e1", (string)events[0]["event_id"]);
            Assert.Equal("level_started", (string)events[0]["event_type"]);
            Assert.Equal(T0.ToUnixTimeMilliseconds(), (long)events[0]["event_time_ms"]);
            Assert.Equal(3, (int)events[0]["event_properties"]["level"]);
            Assert.Equal("weapons", (string)events[2]["event_properties"]["tab"]);
            Assert.Null(events[0]["device_id"]);
            Assert.Equal(0, q.Backlog);
            Assert.Contains(statuses, s => s.Kind == AnalyticsStatusKind.Acknowledged && s.Count == 3);
        }

        [Fact]
        public async Task Waits_for_the_interval_or_twenty_events()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp(AckAll);
            var q = Queue(http, clock);
            q.Track("one");
            await q.PumpAsync();
            Assert.Empty(http.Requests); // first send 1 to 5 s after start
            clock.Advance(TimeSpan.FromSeconds(6));
            await q.PumpAsync();
            Assert.Single(http.Requests);

            for (var i = 0; i < 19; i++) q.Track("e");
            clock.Advance(TimeSpan.FromSeconds(2));
            await q.PumpAsync();
            Assert.Single(http.Requests); // 19 queued and the 30 s interval not over
            q.Track("e");
            await q.PumpAsync();
            Assert.Equal(2, http.Requests.Count);
            Assert.Equal(20, ((JArray)Sent(http.Requests[1])["events"]).Count);
        }

        [Fact]
        public async Task A_batch_holds_at_most_500_events()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp(AckAll);
            var q = Queue(http, clock, edit: s =>
            {
                s.MaxPending = 2000;
                s.MaxQueued = 2000;
            });
            for (var i = 0; i < 600; i++) q.Track("e");
            await Flush(q);
            Assert.Equal(500, ((JArray)Sent(http.Requests[0])["events"]).Count);
            await Flush(q);
            Assert.Single(http.Requests); // the next send waits the minimum gap
            clock.Advance(TimeSpan.FromSeconds(1));
            await q.PumpAsync();
            Assert.Equal(100, ((JArray)Sent(http.Requests[1])["events"]).Count);
        }

        [Fact]
        public async Task A_batch_stays_under_one_megabyte_of_json()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp(AckAll);
            var q = Queue(http, clock, edit: s => s.MaxPending = 500);
            var big = new string('x', 10000);
            for (var i = 0; i < 200; i++) q.Track("e", new Dictionary<string, object> { ["blob"] = big });
            await Flush(q);
            var r = http.Requests[0];
            var raw = Encoding.UTF8.GetByteCount(Sent(r).ToString(Newtonsoft.Json.Formatting.None));
            Assert.InRange(raw, 900000, 1000000);
            Assert.True(r.Body.Length < raw / 10); // gzipped
            Assert.Equal(200 - ((JArray)Sent(r)["events"]).Count, q.Backlog);
        }

        [Fact]
        public void Counts_what_fits_by_events_and_bytes()
        {
            Assert.Equal(3, AnalyticsQueue.CountThatFits(new[] { 10, 10, 10 }, 500, 1000000));
            Assert.Equal(2, AnalyticsQueue.CountThatFits(new[] { 10, 10, 10 }, 2, 1000000));
            Assert.Equal(1, AnalyticsQueue.CountThatFits(new[] { 999000, 10 }, 500, 1000000));
            Assert.Equal(0, AnalyticsQueue.CountThatFits(new int[0], 500, 1000000));
        }

        [Fact]
        public async Task Drops_events_too_large_bad_names_and_overflow()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp(AckAll);
            var q = Queue(http, clock, edit: s => s.MaxQueued = 5);
            var drops = new List<string>();
            q.StatusChanged += s =>
            {
                if (s.Kind == AnalyticsStatusKind.Dropped) drops.Add(s.Reason);
            };
            Assert.False(q.Track("bad name!"));
            Assert.False(q.Track(new string('a', 129)));
            q.Track("huge", new Dictionary<string, object> { ["blob"] = new string('x', 40000) });
            q.Track("list", new[] { 1, 2 });
            for (var i = 0; i < 8; i++) q.Track("e");
            await q.PumpAsync();
            Assert.Equal(5, q.Backlog);
            Assert.Contains(drops, d => d.Contains("larger than 32768"));
            Assert.Contains(drops, d => d.Contains("must be an object"));
            Assert.Equal(3, drops.Count(d => d.Contains("queue is full")));
            Assert.Equal(2, drops.Count(d => d.Contains("event name")));
        }

        [Fact]
        public async Task The_admission_queue_is_bounded()
        {
            var q = Queue(new FakeHttp(AckAll), new FakeClock(T0), edit: s => s.MaxPending = 3);
            Assert.True(q.Track("a"));
            Assert.True(q.Track("b"));
            Assert.True(q.Track("c"));
            Assert.False(q.Track("d"));
            await q.PumpAsync();
            Assert.True(q.Track("e"));
        }

        [Fact]
        public async Task A_429_waits_for_Retry_After_and_the_gate_is_saved()
        {
            var clock = new FakeClock(T0);
            var store = new MemoryEventStore();
            var http = new FakeHttp((r, i) => i == 0 ? FakeHttp.Json(429, "{\"message\":\"Too Many Requests\"}", ("Retry-After", "30")) : AckAll(r, i));
            var q = Queue(http, clock, store);
            AnalyticsStatus retry = null;
            q.StatusChanged += s =>
            {
                if (s.Kind == AnalyticsStatusKind.Retry) retry = s;
            };
            q.Track("e");
            await Flush(q);
            Assert.Equal(TimeSpan.FromSeconds(30), retry.Delay);
            Assert.Equal(429, retry.HttpStatus);
            Assert.Equal(T0.AddSeconds(30).ToUnixTimeMilliseconds(), store.Load().RetryUntilMs);
            Assert.Single(store.Load().Events);

            clock.Advance(TimeSpan.FromSeconds(20));
            await Flush(q);
            Assert.Single(http.Requests);
            clock.Advance(TimeSpan.FromSeconds(11));
            await Flush(q);
            Assert.Equal(2, http.Requests.Count);
            Assert.Equal("e1", (string)((JArray)Sent(http.Requests[1])["events"])[0]["event_id"]); // the same id is retried
            Assert.Equal(0, q.Backlog);
        }

        [Fact]
        public async Task A_restart_respects_a_saved_retry_gate()
        {
            var clock = new FakeClock(T0);
            var store = new MemoryEventStore();
            var first = Queue(new FakeHttp(FakeHttp.Json(429, "{}", ("Retry-After", "60"))), clock, store);
            first.Track("e");
            await Flush(first);

            var http = new FakeHttp(AckAll);
            var second = Queue(http, clock, store);
            clock.Advance(TimeSpan.FromSeconds(10));
            await Flush(second);
            Assert.Empty(http.Requests);
            clock.Advance(TimeSpan.FromSeconds(51));
            await Flush(second);
            Assert.Single(http.Requests);
        }

        [Fact]
        public async Task Backoff_doubles_with_full_jitter_up_to_a_minute()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp((r, i) => FakeHttp.Json(503, "{}"));
            var q = Queue(http, clock, random: () => 0.999);
            var delays = new List<double>();
            q.StatusChanged += s =>
            {
                if (s.Kind == AnalyticsStatusKind.Retry) delays.Add(Math.Round(s.Delay.Value.TotalSeconds));
            };
            q.Track("e");
            for (var i = 0; i < 9; i++)
            {
                await Flush(q);
                clock.Advance(TimeSpan.FromMinutes(2));
            }

            Assert.Equal(new double[] { 1, 2, 4, 8, 16, 32, 60, 60, 60 }, delays);
            Assert.Equal(1, q.Backlog);
        }

        [Fact]
        public async Task Offline_keeps_the_events_and_retries()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp((r, i) => i == 0 ? HttpResponse.Failed("offline") : AckAll(r, i));
            var q = Queue(http, clock);
            q.Track("e");
            await Flush(q);
            Assert.Equal(1, q.Backlog);
            clock.Advance(TimeSpan.FromSeconds(2));
            await Flush(q);
            Assert.Equal(0, q.Backlog);
        }

        [Fact]
        public async Task A_413_halves_the_batch_and_a_single_oversized_event_is_dropped()
        {
            var clock = new FakeClock(T0);
            var sizes = new List<int>();
            var http = new FakeHttp((r, i) =>
            {
                var n = ((JArray)Sent(r)["events"]).Count;
                sizes.Add(n);
                return n > 1 ? FakeHttp.Json(413, "{}") : FakeHttp.Json(413, "{}");
            });
            var q = Queue(http, clock);
            for (var i = 0; i < 4; i++) q.Track("e");
            for (var i = 0; i < 4; i++)
            {
                await Flush(q);
                clock.Advance(TimeSpan.FromSeconds(1));
            }

            Assert.Equal(new[] { 4, 2, 1, 1 }, sizes);
            Assert.Equal(2, q.Backlog); // two single events refused as too large were dropped
        }

        [Fact]
        public async Task A_refused_key_pauses_sending_and_keeps_the_queue()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp((r, i) => i == 0 ? FakeHttp.Json(401, "{\"message\":\"Unauthorized\"}") : AckAll(r, i));
            var q = Queue(http, clock);
            AnalyticsStatus paused = null;
            q.StatusChanged += s =>
            {
                if (s.Kind == AnalyticsStatusKind.Paused) paused = s;
            };
            q.Track("e");
            await Flush(q);
            Assert.True(q.IsPaused);
            Assert.Contains("analyticsIngestKey", paused.Reason);
            clock.Advance(TimeSpan.FromMinutes(5));
            await Flush(q);
            Assert.Single(http.Requests);
            q.Resume();
            await q.PumpAsync();
            Assert.Equal(2, http.Requests.Count);
            Assert.Equal(0, q.Backlog);
        }

        [Fact]
        public async Task A_bad_acknowledgement_is_retried_not_released()
        {
            foreach (var bad in new[] { FakeHttp.Json(200, "{\"ok\":true}"), Ack(1, "[]", "prod"), Ack(5), Ack(1, "[{\"index\":7}]") })
            {
                var clock = new FakeClock(T0);
                var q = Queue(new FakeHttp(bad), clock);
                q.Track("e");
                await Flush(q);
                Assert.Equal(1, q.Backlog);
            }
        }

        [Fact]
        public async Task Rejected_events_are_reported_and_released()
        {
            var clock = new FakeClock(T0);
            var q = Queue(new FakeHttp(Ack(1, "[{\"index\":1,\"event_id\":\"e2\",\"error\":\"event_time too old\"}]")), clock);
            AnalyticsStatus ack = null;
            q.StatusChanged += s =>
            {
                if (s.Kind == AnalyticsStatusKind.Acknowledged) ack = s;
            };
            q.Track("a");
            q.Track("b");
            await Flush(q);
            Assert.Equal(0, q.Backlog);
            var rejected = Assert.Single(ack.Rejected);
            Assert.Equal("e2", rejected.EventId);
            Assert.Equal("event_time too old", rejected.Reason);
            Assert.Equal(1, q.Diagnostics.Rejected);
        }

        [Fact]
        public async Task The_queue_survives_a_restart_on_disk_and_never_crosses_environments()
        {
            var dir = Path.Combine(Path.GetTempPath(), "plaiful-analytics-" + Guid.NewGuid().ToString("N"));
            try
            {
                var file = Path.Combine(dir, "dev-game.json");
                var clock = new FakeClock(T0);
                var first = Queue(new FakeHttp(), clock, new FileEventStore(file));
                first.Track("a");
                first.Track("b");
                first.PersistNow();
                Assert.True(File.Exists(file));

                var http = new FakeHttp(AckAll);
                var second = Queue(http, clock, new FileEventStore(file));
                await Flush(second);
                var ids = ((JArray)Sent(http.Requests[0])["events"]).Select(e => (string)e["event_id"]).ToArray();
                Assert.Equal(new[] { "e1", "e2" }, ids);

                first = Queue(new FakeHttp(), clock, new FileEventStore(file));
                first.Track("c");
                first.PersistNow();
                var other = Queue(new FakeHttp(AckAll), clock, new FileEventStore(file), s => s.Environment = "prod");
                var dropped = 0;
                other.StatusChanged += s =>
                {
                    if (s.Kind == AnalyticsStatusKind.Dropped) dropped += s.Count;
                };
                await Flush(other);
                Assert.Equal(1, dropped);
                Assert.Equal(0, other.Backlog);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task Events_older_than_thirty_days_are_dropped()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp(AckAll);
            var store = new MemoryEventStore();
            var q = Queue(http, clock, store);
            q.Track("old");
            q.PersistNow();
            clock.Advance(TimeSpan.FromDays(31));
            var later = Queue(http, clock, store);
            await Flush(later);
            Assert.Empty(http.Requests);
            Assert.Equal(1, later.Diagnostics.Dropped);
        }

        [Fact]
        public async Task Without_gzip_the_body_is_plain_json()
        {
            var http = new FakeHttp(AckAll);
            var q = Queue(http, new FakeClock(T0), compress: _ => throw new DllNotFoundException("zlib"));
            q.Track("e");
            await Flush(q);
            Assert.False(http.Requests[0].Headers.ContainsKey("Content-Encoding"));
            Assert.Equal("e", (string)JObject.Parse(Encoding.UTF8.GetString(http.Requests[0].Body))["events"][0]["event_type"]);
        }

        [Fact]
        public void Only_shared_fields_are_hoisted()
        {
            var rows = new List<JObject>
            {
                new JObject { ["event_id"] = "1", ["device_id"] = "d", ["user_id"] = "u1" },
                new JObject { ["event_id"] = "2", ["device_id"] = "d", ["user_id"] = "u2" },
            };
            var p = AnalyticsQueue.BuildPayload(rows, "dev");
            Assert.Equal("d", (string)p["defaults"]["device_id"]);
            Assert.Null(p["defaults"]["user_id"]);
            Assert.Equal("u2", (string)p["events"][1]["user_id"]);
            Assert.Null(p["events"][1]["device_id"]);
        }

        [Fact]
        public async Task The_offload_hook_runs_the_disk_work()
        {
            var offloaded = 0;
            var q = new AnalyticsQueue(Settings(), new FakeHttp(AckAll), new MemoryEventStore(), new AnalyticsRuntime
            {
                Clock = () => T0,
                Offload = work =>
                {
                    offloaded++;
                    return Task.Run(work);
                },
            });
            q.Track("e");
            await Flush(q);
            Assert.True(offloaded >= 2);
            Assert.Equal(0, q.Backlog);
        }
    }
}
