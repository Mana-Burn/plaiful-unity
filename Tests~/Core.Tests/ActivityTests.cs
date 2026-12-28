using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class ActivityRequestTests
    {
        private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 27, 18, 4, 11, TimeSpan.Zero);

        [Fact]
        public void A_type_is_sent_as_the_server_stores_it()
        {
            Assert.Equal("QUEST_START", ActivityRequests.CanonicalType("quest start"));
            Assert.Equal("ROOM_ENTERED", ActivityRequests.CanonicalType(" room-entered "));
            Assert.Equal("A", ActivityRequests.CanonicalType("a"));
            Assert.Null(ActivityRequests.CanonicalType("1st_room"));
            Assert.Null(ActivityRequests.CanonicalType("room.entered"));
            Assert.Null(ActivityRequests.CanonicalType(""));
            Assert.Null(ActivityRequests.CanonicalType(null));
            Assert.NotNull(ActivityRequests.CanonicalType("A" + new string('b', 63)));
            Assert.Null(ActivityRequests.CanonicalType("A" + new string('b', 64)));
        }

        [Fact]
        public void A_report_carries_its_details_and_its_time_or_now()
        {
            var r = ActivityRequests.Build(new ActivityReport("puzzle solved", new Dictionary<string, object> { ["puzzle_id"] = "p-12", ["seconds"] = 41 }), Now);
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("PUZZLE_SOLVED", (string)r.Value["activity_type"]);
            Assert.Equal("p-12", (string)r.Value["details"]["puzzle_id"]);
            Assert.Equal(41, (int)r.Value["details"]["seconds"]);
            Assert.Equal("2026-12-27T18:04:11.000Z", (string)r.Value["occurred_at"]);

            var at = new DateTimeOffset(2026, 12, 27, 10, 0, 0, 250, TimeSpan.FromHours(-8));
            var given = ActivityRequests.Build(new ActivityReport("FLED_FIGHT", null, at), Now).Value;
            Assert.Equal("2026-12-27T18:00:00.250Z", (string)given["occurred_at"]);
            Assert.Null(given["details"]);
            Assert.Null(ActivityRequests.Build(new ActivityReport("X", new JObject()), Now).Value["details"]); // an empty object isn't sent
        }

        [Fact]
        public void Details_are_checked_with_the_servers_limits()
        {
            var big = new JObject { ["blob"] = new string('x', 4100) };
            var tooBig = ActivityRequests.Build(new ActivityReport("X", big), Now);
            Assert.False(tooBig.Ok);
            Assert.True(ActivityErrors.IsInvalid(tooBig.Error));
            Assert.Equal("details", ActivityErrors.Problems(tooBig.Error)[0].Field);

            JToken deep = 1;
            for (var i = 0; i < 9; i++) deep = new JObject { ["d"] = deep };
            Assert.Equal(9, ActivityRequests.DepthOf(deep));
            Assert.Contains("nested", ActivityRequests.Build(new ActivityReport("X", deep), Now).Error.Message);
            JToken eight = 1;
            for (var i = 0; i < 8; i++) eight = new JObject { ["d"] = eight };
            Assert.True(ActivityRequests.Build(new ActivityReport("X", eight), Now).Ok);

            Assert.False(ActivityRequests.Build(new ActivityReport("X", "not an object"), Now).Ok);
            Assert.False(ActivityRequests.Build(new ActivityReport("X", new[] { 1, 2 }), Now).Ok);
        }

        [Fact]
        public void A_batch_is_all_or_nothing_and_names_each_problem_by_index()
        {
            var r = ActivityRequests.BuildAll(new[] { new ActivityReport("OK"), new ActivityReport("2bad"), new ActivityReport("ALSO OK"), new ActivityReport("bad.too") }, Now);
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.BadRequest, r.Error.Code);
            Assert.Equal(ActivityErrors.InvalidActivity, r.Error.ServerCode);
            var problems = ActivityErrors.Problems(r.Error);
            Assert.Equal(new int?[] { 1, 3 }, problems.Select(p => p.Index).ToArray());
            Assert.All(problems, p => Assert.Equal("activity_type", p.Field));
            Assert.Contains("activities[1]", r.Error.Message);
            Assert.False(ActivityRequests.BuildAll(new ActivityReport[0], Now).Ok);
            Assert.Equal(30, ActivityRequests.BuildAll(Enumerable.Range(0, 30).Select(i => new ActivityReport("T")), Now).Value.Count);
        }
    }

    public class ActivityRestClientTests
    {
        private static ActivityRestClient Client(FakeHttp http)
        {
            return new ActivityRestClient(FakeHttp.Client(http), "https://api.example.com/dev/");
        }

        [Fact]
        public async Task A_batch_is_posted_with_the_players_token_and_its_rows_and_unknown_types_read()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"accepted\":2,\"activities\":[{\"activity_id\":\"2026-12-27T18:04:11.000Z#ROOM_ENTERED#6f1c\",\"activity_type\":\"ROOM_ENTERED\",\"category\":\"EXPLORING\"},{\"activity_id\":\"2026-12-27T18:04:11.000Z#FLED_FIGHT#9a0e\",\"activity_type\":\"FLED_FIGHT\",\"category\":\"OTHER\"}],\"unknown\":{\"count\":1,\"types\":[\"FLED_FIGHT\"]}}"));
            var now = new DateTimeOffset(2026, 12, 27, 18, 4, 11, TimeSpan.Zero);
            var entries = ActivityRequests.BuildAll(new[] { new ActivityReport("ROOM_ENTERED", new JObject { ["kind"] = "treasure" }), new ActivityReport("FLED_FIGHT") }, now).Value;
            var r = await Client(http).SendAsync(entries);
            Assert.True(r.Ok, r.ToString());
            Assert.Equal(2, r.Value.Accepted);
            Assert.Equal("EXPLORING", r.Value.Activities[0].Category);
            Assert.True(r.Value.Activities[1].IsUnknown);
            Assert.Equal(new[] { "FLED_FIGHT" }, r.Value.UnknownTypes);
            var req = http.Requests[0];
            Assert.Equal("POST", req.Method);
            Assert.Equal("https://api.example.com/dev/game/activity", req.Url);
            Assert.Equal("Bearer tok", req.Headers["Authorization"]);
            var body = JObject.Parse(Encoding.UTF8.GetString(req.Body));
            Assert.Equal(2, ((JArray)body["activities"]).Count);
            Assert.Equal("treasure", (string)body["activities"][0]["details"]["kind"]);
        }

        [Fact]
        public async Task A_post_is_never_retried_here_and_the_errors_keep_their_codes()
        {
            var http = new FakeHttp(
                FakeHttp.Json(503, "{\"error\":\"internal\"}"),
                FakeHttp.Json(404, "{\"error\":\"activity_not_provisioned\"}"),
                FakeHttp.Json(400, "{\"error\":\"invalid_activity\",\"errors\":[{\"index\":1,\"field\":\"details\",\"message\":\"4096 bytes of JSON at most\"}]}"),
                FakeHttp.Json(413, "{\"error\":\"payload_too_large\"}"));
            var c = Client(http);
            var one = ActivityRequests.BuildAll(new[] { new ActivityReport("A"), new ActivityReport("B") }, DateTimeOffset.UtcNow).Value;
            var busy = await c.SendAsync(one);
            Assert.Equal(PlaifulErrorCode.Server, busy.Error.Code);
            Assert.Single(http.Requests);
            var missing = await c.SendAsync(one);
            Assert.True(ActivityErrors.IsNotProvisioned(missing.Error));
            var invalid = await c.SendAsync(one);
            Assert.True(ActivityErrors.IsInvalid(invalid.Error));
            Assert.Equal(1, ActivityErrors.Problems(invalid.Error)[0].Index);
            Assert.Equal("details", ActivityErrors.Problems(invalid.Error)[0].Field);
            var large = await c.SendAsync(one);
            Assert.Equal(ActivityErrors.PayloadTooLarge, large.Error.ServerCode);
            Assert.Equal(4, http.Requests.Count);

            Assert.False((await c.SendAsync(new List<JObject>())).Ok);
            Assert.Equal(PlaifulErrorCode.NotConfigured, (await new ActivityRestClient(FakeHttp.Client(http), null).SendAsync(one)).Error.Code);
            Assert.Equal(4, http.Requests.Count);
        }

        [Fact]
        public async Task Recent_reads_newest_first_with_since_and_a_limit_in_range()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"activities\":[{\"activity_id\":\"2026-12-27T18:04:11.000Z#ROOM_ENTERED#6f1c\",\"activity_type\":\"ROOM_ENTERED\",\"category\":\"EXPLORING\",\"occurred_at\":\"2026-12-27T18:04:11.000Z\",\"details\":{\"kind\":\"treasure\"},\"source\":\"game-client\",\"product\":\"roadforge\",\"created_at\":\"2026-12-27T18:04:12.000Z\"}],\"more\":true}"));
            var since = new DateTimeOffset(2026, 12, 27, 18, 0, 0, TimeSpan.Zero);
            var r = await Client(http).RecentAsync(since, 500);
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("https://api.example.com/dev/game/activity?since=2026-12-27T18%3A00%3A00.000Z&limit=100", http.Requests[0].Url);
            Assert.Equal("GET", http.Requests[0].Method);
            Assert.True(r.Value.More);
            var row = r.Value.Activities[0];
            Assert.Equal("ROOM_ENTERED", row.ActivityType);
            Assert.Equal("EXPLORING", row.Category);
            Assert.Equal(new DateTimeOffset(2026, 12, 27, 18, 4, 11, TimeSpan.Zero), row.OccurredAt);
            Assert.Equal("treasure", (string)row.Details["kind"]);
            Assert.Equal("game-client", row.Source);
            Assert.Equal("roadforge", row.Product);

            var plain = new FakeHttp(FakeHttp.Json(200, "{\"activities\":[],\"more\":false}"));
            await Client(plain).RecentAsync();
            Assert.Equal("https://api.example.com/dev/game/activity", plain.Requests[0].Url);
        }
    }

    public class ActivityOutboxTests
    {
        private static long _now = new DateTimeOffset(2026, 12, 27, 18, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

        private static string Accept(HttpRequest req, string category = "EXPLORING")
        {
            var entries = (JArray)JObject.Parse(Encoding.UTF8.GetString(req.Body))["activities"];
            var rows = new JArray(entries.Select((e, i) => (object)new JObject { ["activity_id"] = (string)e["occurred_at"] + "#" + (string)e["activity_type"] + "#" + i, ["activity_type"] = e["activity_type"], ["category"] = category }).ToArray());
            return new JObject { ["accepted"] = entries.Count, ["activities"] = rows, ["unknown"] = new JObject { ["count"] = 0, ["types"] = new JArray() } }.ToString();
        }

        private static int Count(HttpRequest req)
        {
            return ((JArray)JObject.Parse(Encoding.UTF8.GetString(req.Body))["activities"]).Count;
        }

        private static ActivityOutbox Outbox(FakeHttp http, IActivityOutboxStore store = null, Func<string> uid = null, int max = 1000, Func<long> clock = null)
        {
            return new ActivityOutbox(new ActivityRestClient(FakeHttp.Client(http), "https://api.example.com/dev"), store ?? new MemoryActivityOutboxStore(), uid ?? (() => "uid-1"), new ActivityOutboxOptions { MaxItems = max, NowMs = clock ?? (() => _now) });
        }

        private static IEnumerable<ActivityReport> Reports(int n, string type = "ROOM_ENTERED", object details = null)
        {
            return Enumerable.Range(0, n).Select(i => new ActivityReport(type, details));
        }

        [Fact]
        public async Task Reports_go_in_batches_of_25_oldest_first_with_the_time_they_were_queued()
        {
            var http = new FakeHttp((req, i) => FakeHttp.Json(200, Accept(req)));
            var outbox = Outbox(http);
            var queued = outbox.Queue(Reports(60));
            Assert.True(queued.Ok, queued.ToString());
            Assert.Equal(60, outbox.Count);
            Assert.All(outbox.Items, i => Assert.Equal("2026-12-27T18:00:00.000Z", (string)i.Entry["occurred_at"]));
            var r = await outbox.FlushAsync();
            Assert.Equal(new[] { 25, 25, 10 }, http.Requests.Select(Count).ToArray());
            Assert.Equal(60, r.Sent);
            Assert.Equal(0, r.Remaining);
            Assert.Null(r.StoppedBy);
            Assert.Equal(60, r.Accepted.Count);
            Assert.Equal(queued.Value[0], r.Accepted.Keys.First());
            Assert.Equal(0, outbox.Count);
        }

        [Fact]
        public async Task A_batch_stays_under_64_KiB()
        {
            var http = new FakeHttp((req, i) =>
            {
                Assert.True(req.Body.Length <= ActivityRequests.MaxBodyBytes, "a request of " + req.Body.Length + " bytes");
                return FakeHttp.Json(200, Accept(req));
            });
            var outbox = Outbox(http);
            outbox.Queue(Reports(25, "LOOTED", new JObject { ["notes"] = new string('n', 3900) }));
            var r = await outbox.FlushAsync();
            Assert.Equal(25, r.Sent);
            Assert.True(http.Requests.Count >= 2);
            Assert.Equal(25, http.Requests.Sum(Count));
        }

        [Fact]
        public async Task The_outbox_lasts_between_runs_and_sends_only_the_signed_in_players_reports()
        {
            var dir = Path.Combine(Path.GetTempPath(), "plaiful-activity-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(dir, "dev-game.json");
                var uid = "uid-1";
                var offline = new FakeHttp((req, i) => HttpResponse.Failed("offline"));
                var first = Outbox(offline, new FileActivityOutboxStore(path), () => uid);
                first.Queue(new[] { new ActivityReport("QUEST_START", new JObject { ["quest"] = "q-1" }) });
                uid = "uid-2";
                first.Queue(Reports(2, "CRAFT"));
                var failed = await first.FlushAsync();
                Assert.Equal(PlaifulErrorCode.Network, failed.StoppedBy.Code);
                Assert.Equal(3, failed.Remaining);
                Assert.True(File.Exists(path));

                var http = new FakeHttp((req, i) => FakeHttp.Json(200, Accept(req)));
                uid = "uid-1";
                var second = Outbox(http, new FileActivityOutboxStore(path), () => uid);
                Assert.Equal(3, second.Count);
                Assert.Equal(1, second.Items.First(i => i.Uid == "uid-2").Attempts);
                var r = await second.FlushAsync();
                Assert.Equal(1, r.Sent);
                Assert.Equal(2, r.Remaining);
                var sent = JObject.Parse(Encoding.UTF8.GetString(http.Requests[0].Body));
                Assert.Equal("QUEST_START", (string)sent["activities"][0]["activity_type"]);
                Assert.Equal("q-1", (string)sent["activities"][0]["details"]["quest"]);
                Assert.Contains("\"occurred_at\":\"2026-12-27T18:00:00.000Z\"", Encoding.UTF8.GetString(http.Requests[0].Body)); // the queued time, as it was kept
                Assert.Equal(2, new FileActivityOutboxStore(path).Load().Count);

                Assert.False(Outbox(http, null, () => null).Queue(Reports(1)).Ok); // nobody signed in: nothing kept
                Assert.Empty(FileActivityOutboxStore.Parse("{not json"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void A_full_outbox_drops_its_oldest_report_with_a_warning()
        {
            var warnings = new List<string>();
            var sink = PlaifulLog.Sink;
            PlaifulLog.Sink = (level, message) =>
            {
                if (level == PlaifulLogLevel.Warning) lock (warnings) warnings.Add(message);
            };
            try
            {
                var outbox = Outbox(new FakeHttp(), max: 3);
                var dropped = new List<(ActivityOutboxItem Item, PlaifulError Error)>();
                outbox.Dropped += (item, error) => dropped.Add((item, error));
                outbox.Queue(new[] { new ActivityReport("FIRST") });
                outbox.Queue(new[] { new ActivityReport("SECOND"), new ActivityReport("THIRD") });
                outbox.Queue(new[] { new ActivityReport("FOURTH") });
                Assert.Equal(new[] { "SECOND", "THIRD", "FOURTH" }, outbox.Items.Select(i => i.ActivityType).ToArray());
                Assert.Single(dropped);
                Assert.Equal("FIRST", dropped[0].Item.ActivityType);
                Assert.Equal(ActivityErrors.OutboxFull, dropped[0].Error.ServerCode);
                lock (warnings) Assert.Contains(warnings, w => w.Contains("holds 3 reports"));
            }
            finally
            {
                PlaifulLog.Sink = sink;
            }
        }

        [Fact]
        public async Task A_failure_that_may_pass_keeps_everything_and_backs_off_doubling()
        {
            var down = true;
            var http = new FakeHttp((req, i) => down ? FakeHttp.Json(503, "{\"error\":\"internal\"}") : FakeHttp.Json(200, Accept(req)));
            var outbox = Outbox(http);
            outbox.Queue(Reports(3));
            var r = await outbox.FlushAsync();
            Assert.Equal(PlaifulErrorCode.Server, r.StoppedBy.Code);
            Assert.Equal(3, r.Remaining);
            Assert.Equal(_now + 5000, outbox.RetryAtMs);
            Assert.True(outbox.IsBackingOff);
            await outbox.FlushAsync();
            Assert.Equal(_now + 10000, outbox.RetryAtMs);
            await outbox.FlushAsync();
            Assert.Equal(_now + 20000, outbox.RetryAtMs);
            Assert.Equal(3, http.Requests.Count); // one request a flush: a POST isn't retried inside it

            down = false;
            var ok = await outbox.FlushAsync();
            Assert.Equal(3, ok.Sent);
            Assert.Equal(0, outbox.RetryAtMs);
            Assert.Null(outbox.LastError);
        }

        [Fact]
        public async Task Activity_not_provisioned_keeps_the_reports_and_pauses()
        {
            var http = new FakeHttp((req, i) => FakeHttp.Json(404, "{\"error\":\"activity_not_provisioned\"}"));
            var outbox = Outbox(http);
            outbox.Queue(Reports(30));
            var r = await outbox.FlushAsync();
            Assert.True(ActivityErrors.IsNotProvisioned(r.StoppedBy));
            Assert.Equal(30, outbox.Count);
            Assert.Single(http.Requests);
            Assert.Equal(_now + (long)TimeSpan.FromMinutes(10).TotalMilliseconds, outbox.RetryAtMs);
        }

        [Fact]
        public async Task A_refused_report_is_dropped_and_the_rest_are_sent()
        {
            var http = new FakeHttp((req, i) =>
            {
                var entries = (JArray)JObject.Parse(Encoding.UTF8.GetString(req.Body))["activities"];
                var bad = entries.Select((e, k) => (e, k)).Where(x => (string)x.e["activity_type"] == "BAD").Select(x => x.k).ToList();
                if (bad.Count == 0) return FakeHttp.Json(200, Accept(req));
                var errors = new JArray(bad.Select(k => (object)new JObject { ["index"] = k, ["field"] = "details", ["message"] = "refused" }).ToArray());
                return FakeHttp.Json(400, new JObject { ["error"] = "invalid_activity", ["errors"] = errors }.ToString());
            });
            var outbox = Outbox(http);
            var dropped = new List<string>();
            outbox.Dropped += (item, error) => dropped.Add(item.ActivityType + ":" + error.ServerCode);
            outbox.Queue(new[] { new ActivityReport("GOOD"), new ActivityReport("BAD"), new ActivityReport("GOOD") });
            var r = await outbox.FlushAsync();
            Assert.Equal(2, r.Sent);
            Assert.Equal(1, r.Dropped);
            Assert.Equal(new[] { "BAD:invalid_activity" }, dropped);
            Assert.Equal(new[] { 3, 2 }, http.Requests.Select(Count).ToArray());
            Assert.Equal(0, outbox.Count);
        }

        [Fact]
        public async Task A_refusal_that_names_no_report_is_found_one_by_one_and_413_halves_the_batch()
        {
            var http = new FakeHttp((req, i) =>
            {
                var entries = (JArray)JObject.Parse(Encoding.UTF8.GetString(req.Body))["activities"];
                if (entries.Count > 4) return FakeHttp.Json(413, "{\"error\":\"payload_too_large\"}");
                if (entries.Any(e => (string)e["activity_type"] == "BAD")) return FakeHttp.Json(400, "{\"error\":\"invalid_json\"}");
                return FakeHttp.Json(200, Accept(req));
            });
            var outbox = Outbox(http);
            outbox.Queue(Reports(3, "GOOD").Concat(new[] { new ActivityReport("BAD") }).Concat(Reports(4, "GOOD")));
            var r = await outbox.FlushAsync();
            Assert.Equal(7, r.Sent);
            Assert.Equal(1, r.Dropped);
            Assert.Equal(8, http.Requests.Select(Count).First());
            Assert.Equal(4, http.Requests.Select(Count).ElementAt(1)); // halved after 413
            Assert.Equal(0, outbox.Count);
        }

        [Fact]
        public async Task Signed_out_and_unauthorized_keep_everything()
        {
            var outbox = Outbox(new FakeHttp((req, i) => FakeHttp.Json(401, "{\"error\":\"authentication_required\"}")));
            outbox.Queue(Reports(2));
            var r = await outbox.FlushAsync();
            Assert.Equal(PlaifulErrorCode.Unauthorized, r.StoppedBy.Code);
            Assert.Equal(2, outbox.Count);
        }
    }
}
