using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class SessionRestClientTests
    {
        private const string Device = "b1f6c2d06d1e4b8e9d3a2f0c1a7e5b44";

        private static SessionRestClient Client(FakeHttp http)
        {
            return new SessionRestClient(FakeHttp.Client(http), "https://api.example.com/dev/");
        }

        [Fact]
        public async Task A_claim_sends_the_device_and_version_and_reads_the_lease()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"session_id\":\"s-1\",\"heartbeat_interval_seconds\":30,\"stale_after_seconds\":120,\"server_time\":1798394651}"));
            var r = await Client(http).ClaimAsync(Device, "1.4.2 (412)", false);
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("s-1", r.Value.SessionId);
            Assert.Equal(TimeSpan.FromSeconds(30), r.Value.HeartbeatInterval);
            Assert.Equal(TimeSpan.FromSeconds(120), r.Value.StaleAfter);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798394651), r.Value.ServerTime);
            Assert.False(r.Value.TookOver);
            var req = http.Requests[0];
            Assert.Equal("https://api.example.com/dev/game/session/claim", req.Url);
            Assert.Equal("Bearer tok", req.Headers["Authorization"]);
            var body = JObject.Parse(Encoding.UTF8.GetString(req.Body));
            Assert.Equal(Device, (string)body["device_id"]);
            Assert.Equal("1.4.2 (412)", (string)body["client_version"]);
            Assert.False((bool)body["takeover"]);
        }

        [Fact]
        public async Task Already_active_and_rate_limited_carry_last_seen_and_retry_after_and_are_never_waited_for()
        {
            var http = new FakeHttp(
                FakeHttp.Json(409, "{\"error\":\"session_already_active\",\"last_seen_seconds\":40}"),
                FakeHttp.Json(429, "{\"error\":\"session_takeover_rate_limited\",\"retry_after_seconds\":1800}", ("Retry-After", "1800")));
            var c = Client(http);
            var active = await c.ClaimAsync(Device, null, false);
            Assert.True(SessionErrors.IsAlreadyActive(active.Error));
            Assert.Equal(40, SessionErrors.LastSeenSeconds(active.Error));
            Assert.Null(SessionErrors.RetryAfterSeconds(active.Error));
            var limited = await c.ClaimAsync(Device, null, true);
            Assert.True(SessionErrors.IsTakeoverRateLimited(limited.Error));
            Assert.Equal(PlaifulErrorCode.Throttled, limited.Error.Code);
            Assert.Equal(1800, SessionErrors.RetryAfterSeconds(limited.Error));
            Assert.True((bool)JObject.Parse(Encoding.UTF8.GetString(http.Requests[1].Body))["takeover"]);
            Assert.Equal(2, http.Requests.Count);
        }

        [Fact]
        public async Task A_bad_device_id_is_refused_before_sending()
        {
            var http = new FakeHttp();
            var r = await Client(http).ClaimAsync("short", null, false);
            Assert.Equal(PlaifulErrorCode.BadRequest, r.Error.Code);
            Assert.False((await Client(http).ClaimAsync("has a space in it", null, false)).Ok);
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task A_heartbeat_follows_the_servers_interval_and_maps_supersede_and_not_found()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"ok\":true,\"server_time\":1798394700,\"heartbeat_interval_seconds\":10}"),
                FakeHttp.Json(409, "{\"error\":\"session_superseded\"}"),
                FakeHttp.Json(404, "{\"error\":\"session_not_found\"}"),
                FakeHttp.Json(200, "{\"ok\":true}"));
            var c = Client(http);
            var beat = await c.HeartbeatAsync("s-1");
            Assert.Equal(TimeSpan.FromSeconds(10), beat.Value.HeartbeatInterval);
            Assert.Equal("s-1", (string)JObject.Parse(Encoding.UTF8.GetString(http.Requests[0].Body))["session_id"]);
            Assert.Equal("https://api.example.com/dev/game/session/heartbeat", http.Requests[0].Url);
            Assert.True(SessionErrors.IsSuperseded((await c.HeartbeatAsync("s-1")).Error));
            Assert.True(SessionErrors.IsNotFound((await c.HeartbeatAsync("s-1")).Error));
            Assert.True((await c.ReleaseAsync("s-1")).Ok);
            Assert.Equal("https://api.example.com/dev/game/session/release", http.Requests[3].Url);
            Assert.True((await c.ReleaseAsync(null)).Ok); // nothing to give back: no request
            Assert.Equal(4, http.Requests.Count);
        }

        [Fact]
        public async Task Status_says_whether_this_install_holds_the_lease()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"active\":true,\"last_seen_seconds\":12,\"device_id_prefix\":\"b1f6c2d06d1e\",\"client_version\":\"1.4.2\",\"stale_after_seconds\":120,\"server_time\":1798394651}"),
                FakeHttp.Json(200, "{\"active\":true,\"last_seen_seconds\":12,\"device_id_prefix\":\"ffffffffffff\"}"),
                FakeHttp.Json(200, "{\"active\":false}"));
            var c = Client(http);
            var mine = await c.StatusAsync(Device);
            Assert.True(mine.Value.Active);
            Assert.True(mine.Value.IsThisDevice);
            Assert.Equal(12, mine.Value.LastSeenSeconds);
            Assert.Equal("1.4.2", mine.Value.ClientVersion);
            Assert.Equal(120, mine.Value.StaleAfterSeconds);
            Assert.Equal("https://api.example.com/dev/game/session", http.Requests[0].Url);
            Assert.Equal("GET", http.Requests[0].Method);
            Assert.Null(http.Requests[0].Body); // the device id is never sent here
            Assert.False((await c.StatusAsync(Device)).Value.IsThisDevice);
            Assert.False((await c.StatusAsync(Device)).Value.Active);
        }

        [Fact]
        public void A_device_id_is_made_once_and_kept()
        {
            string kept = null;
            var saves = 0;
            var first = SessionDeviceIds.GetOrCreate(() => kept, id =>
            {
                kept = id;
                saves++;
            });
            Assert.Matches("^[0-9a-f]{32}$", first);
            Assert.Equal(first, SessionDeviceIds.GetOrCreate(() => kept, id => saves++));
            Assert.Equal(1, saves);
            kept = "bad id";
            Assert.NotEqual("bad id", SessionDeviceIds.GetOrCreate(() => kept, id => kept = id));
            Assert.True(SessionDeviceIds.IsValid(kept));
            Assert.NotEqual(SessionDeviceIds.New(), SessionDeviceIds.New());
        }
    }

    public class SessionKeeperTests
    {
        private const string Device = "b1f6c2d06d1e4b8e9d3a2f0c1a7e5b44";

        private sealed class Rig
        {
            public Rig(Func<HttpRequest, int, HttpResponse> answer, bool reclaim = true)
            {
                Http = new FakeHttp(answer);
                Keeper = new SessionKeeper(new SessionRestClient(FakeHttp.Client(Http), "https://api.example.com/dev"), () =>
                {
                    DeviceReads++;
                    return Device;
                }, () => Uid, new SessionKeeperOptions { ClientVersion = "2.0.0", Delay = Timer.Delay, ReclaimWhenNotFound = reclaim });
                Keeper.Superseded += e => Superseded.Add(e);
                Keeper.Lost += e => Lost.Add(e);
                Keeper.Claimed += r => Claims.Add(r);
            }

            public FakeHttp Http { get; }

            public ManualTimer Timer { get; } = new ManualTimer();

            public SessionKeeper Keeper { get; }

            public string Uid { get; set; } = "uid-1";

            public int DeviceReads { get; private set; }

            public List<PlaifulError> Superseded { get; } = new List<PlaifulError>();

            public List<PlaifulError> Lost { get; } = new List<PlaifulError>();

            public List<PlaifulResult<SessionLease>> Claims { get; } = new List<PlaifulResult<SessionLease>>();

            public int Beats => Http.Requests.Count(r => r.Url.EndsWith("/heartbeat"));

            public string LastBeatSession => (string)JObject.Parse(Encoding.UTF8.GetString(Http.Requests.Last(r => r.Url.EndsWith("/heartbeat")).Body))["session_id"];
        }

        private static HttpResponse Lease(string id, int interval = 30)
        {
            return FakeHttp.Json(200, "{\"session_id\":\"" + id + "\",\"heartbeat_interval_seconds\":" + interval + ",\"stale_after_seconds\":120,\"server_time\":1798394651}");
        }

        private static HttpResponse Ok(int? interval = null)
        {
            return FakeHttp.Json(200, "{\"ok\":true,\"server_time\":1798394700" + (interval.HasValue ? ",\"heartbeat_interval_seconds\":" + interval : string.Empty) + "}");
        }

        // The keeper's continuations run inline when the timer fires, outside the test runner's context.
        private static Task Run(Func<Task> body)
        {
            return Task.Run(body);
        }

        [Fact]
        public Task A_claim_starts_the_heartbeat_at_the_servers_interval() => Run(async () =>
        {
            var rig = new Rig((req, i) => req.Url.EndsWith("/claim") ? Lease("s-1") : Ok());
            var r = await rig.Keeper.ClaimAsync();
            Assert.True(r.Ok, r.ToString());
            Assert.Equal(SessionState.Active, rig.Keeper.State);
            Assert.Equal("s-1", rig.Keeper.SessionId);
            Assert.Equal("uid-1", rig.Keeper.LeaseUid);
            Assert.Single(rig.Claims);
            Assert.Equal("2.0.0", (string)JObject.Parse(Encoding.UTF8.GetString(rig.Http.Requests[0].Body))["client_version"]);
            rig.Timer.Advance(TimeSpan.FromSeconds(29));
            Assert.Equal(0, rig.Beats);
            rig.Timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(1, rig.Beats);
            Assert.Equal("s-1", rig.LastBeatSession);
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(2, rig.Beats);
            Assert.Equal(1, rig.DeviceReads); // read once, kept
        });

        [Fact]
        public Task The_heartbeat_follows_a_new_interval_from_the_server() => Run(async () =>
        {
            var beats = 0;
            var rig = new Rig((req, i) => req.Url.EndsWith("/claim") ? Lease("s-1") : Ok(++beats == 1 ? 10 : (int?)null));
            await rig.Keeper.ClaimAsync();
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(1, rig.Beats);
            Assert.Equal(TimeSpan.FromSeconds(10), rig.Keeper.HeartbeatInterval);
            rig.Timer.Advance(TimeSpan.FromSeconds(9));
            Assert.Equal(1, rig.Beats);
            rig.Timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(2, rig.Beats);
            rig.Timer.Advance(TimeSpan.FromSeconds(10)); // no interval in the answer: it stays
            Assert.Equal(3, rig.Beats);
        });

        [Fact]
        public Task Superseded_raises_the_event_and_stops_the_heartbeat() => Run(async () =>
        {
            var rig = new Rig((req, i) => req.Url.EndsWith("/claim") ? Lease("s-1") : FakeHttp.Json(409, "{\"error\":\"session_superseded\"}"));
            await rig.Keeper.ClaimAsync();
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Single(rig.Superseded);
            Assert.True(SessionErrors.IsSuperseded(rig.Superseded[0]));
            Assert.Equal(SessionState.Superseded, rig.Keeper.State);
            Assert.Null(rig.Keeper.Lease);
            Assert.Empty(rig.Lost);
            rig.Timer.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(1, rig.Beats);
            Assert.Equal(0, rig.Timer.Waiting);
        });

        [Fact]
        public Task No_answer_or_a_5xx_keeps_the_lease_and_tries_at_the_next_interval() => Run(async () =>
        {
            var beats = 0;
            var rig = new Rig((req, i) =>
            {
                if (req.Url.EndsWith("/claim")) return Lease("s-1");
                beats++;
                return beats <= 2 ? HttpResponse.Failed("offline") : beats <= 4 ? FakeHttp.Json(502, "{\"message\":\"Bad gateway\"}") : Ok();
            });
            await rig.Keeper.ClaimAsync();
            rig.Timer.Advance(TimeSpan.FromSeconds(30)); // offline (the one retry too)
            Assert.Equal(SessionState.Active, rig.Keeper.State);
            Assert.Equal(PlaifulErrorCode.Network, rig.Keeper.LastHeartbeatError.Code);
            rig.Timer.Advance(TimeSpan.FromSeconds(30)); // 502 twice
            Assert.Equal(PlaifulErrorCode.Server, rig.Keeper.LastHeartbeatError.Code);
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Null(rig.Keeper.LastHeartbeatError);
            Assert.Equal(SessionState.Active, rig.Keeper.State);
            Assert.Empty(rig.Superseded);
            Assert.Empty(rig.Lost);
        });

        [Fact]
        public Task Not_found_claims_the_lease_back_and_beats_with_the_new_one() => Run(async () =>
        {
            var claims = 0;
            var rig = new Rig((req, i) =>
            {
                if (req.Url.EndsWith("/claim")) return Lease("s-" + ++claims);
                var body = JObject.Parse(Encoding.UTF8.GetString(req.Body));
                return (string)body["session_id"] == "s-1" ? FakeHttp.Json(404, "{\"error\":\"session_not_found\"}") : Ok();
            });
            await rig.Keeper.ClaimAsync();
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(2, claims);
            Assert.False((bool)JObject.Parse(Encoding.UTF8.GetString(rig.Http.Requests.Last(r => r.Url.EndsWith("/claim")).Body))["takeover"]);
            Assert.Equal("s-2", rig.Keeper.SessionId);
            Assert.Equal(2, rig.Claims.Count);
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal("s-2", rig.LastBeatSession);
            Assert.Equal(2, rig.Beats);
            Assert.Equal(1, rig.Timer.Waiting); // one loop: the first lease's ended
            Assert.Empty(rig.Lost);
        });

        [Fact]
        public Task Not_found_then_another_device_holds_it_is_lost_with_last_seen() => Run(async () =>
        {
            var claims = 0;
            var rig = new Rig((req, i) =>
            {
                if (req.Url.EndsWith("/claim")) return ++claims == 1 ? Lease("s-1") : FakeHttp.Json(409, "{\"error\":\"session_already_active\",\"last_seen_seconds\":20}");
                return FakeHttp.Json(404, "{\"error\":\"session_not_found\"}");
            });
            await rig.Keeper.ClaimAsync();
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Single(rig.Lost);
            Assert.Equal(20, SessionErrors.LastSeenSeconds(rig.Lost[0]));
            Assert.Equal(SessionState.Lost, rig.Keeper.State);
            rig.Timer.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(1, rig.Beats);

            var plain = new Rig((req, i) => req.Url.EndsWith("/claim") ? Lease("s-1") : FakeHttp.Json(404, "{\"error\":\"session_not_found\"}"), reclaim: false);
            await plain.Keeper.ClaimAsync();
            plain.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.True(SessionErrors.IsNotFound(plain.Lost.Single()));
            Assert.Equal(1, plain.Http.Requests.Count(r => r.Url.EndsWith("/claim")));
        });

        [Fact]
        public Task A_failed_claim_back_that_may_pass_tries_again_at_the_next_interval() => Run(async () =>
        {
            var claims = 0;
            var rig = new Rig((req, i) =>
            {
                if (req.Url.EndsWith("/claim"))
                {
                    claims++;
                    return claims == 1 ? Lease("s-1") : claims <= 3 ? HttpResponse.Failed("offline") : Lease("s-2");
                }

                return (string)JObject.Parse(Encoding.UTF8.GetString(req.Body))["session_id"] == "s-1" ? FakeHttp.Json(404, "{\"error\":\"session_not_found\"}") : Ok();
            });
            await rig.Keeper.ClaimAsync();
            rig.Timer.Advance(TimeSpan.FromSeconds(30)); // not found, claim back offline (and its retry)
            Assert.Empty(rig.Lost);
            Assert.Equal("s-1", rig.Keeper.SessionId);
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal("s-2", rig.Keeper.SessionId);
            Assert.Empty(rig.Lost);
        });

        private sealed class PickHttp : IHttp
        {
            public List<(HttpRequest Request, TaskCompletionSource<HttpResponse> Reply)> Pending { get; } = new List<(HttpRequest, TaskCompletionSource<HttpResponse>)>();

            public Task<HttpResponse> SendAsync(HttpRequest request, System.Threading.CancellationToken cancellationToken)
            {
                var tcs = new TaskCompletionSource<HttpResponse>();
                Pending.Add((request, tcs));
                return tcs.Task;
            }
        }

        [Fact]
        public Task A_refusal_for_a_replaced_lease_is_ignored() => Run(async () =>
        {
            var http = new PickHttp();
            var keeper = new SessionKeeper(new SessionRestClient(new ApiClient(http, new StaticTokenProvider("tok", "uid-1"), new ApiClientOptions { Retry = RetryPolicy.None }), "https://api.example.com/dev"), () => Device, () => "uid-1", new SessionKeeperOptions { Delay = new ManualTimer().Delay });
            var superseded = 0;
            keeper.Superseded += e => superseded++;
            var claim = keeper.ClaimAsync();
            http.Pending[0].Reply.SetResult(Lease("s-1"));
            await claim;
            var beat = keeper.HeartbeatAsync();               // out on the wire for s-1
            var again = keeper.ClaimAsync(takeover: true);     // the player claims again meanwhile
            Assert.EndsWith("/heartbeat", http.Pending[1].Request.Url);
            Assert.EndsWith("/claim", http.Pending[2].Request.Url);
            http.Pending[2].Reply.SetResult(Lease("s-2"));
            await again;
            http.Pending[1].Reply.SetResult(FakeHttp.Json(409, "{\"error\":\"session_superseded\"}")); // the old heartbeat's answer
            await beat;
            Assert.Equal(0, superseded);
            Assert.Equal(SessionState.Active, keeper.State);
            Assert.Equal("s-2", keeper.SessionId);
            Assert.True(keeper.Lease.TookOver);
        });

        [Fact]
        public Task Release_gives_the_lease_back_and_stops_the_heartbeat() => Run(async () =>
        {
            var rig = new Rig((req, i) => req.Url.EndsWith("/claim") ? Lease("s-1") : Ok());
            await rig.Keeper.ClaimAsync();
            var r = await rig.Keeper.ReleaseAsync();
            Assert.True(r.Ok);
            var release = rig.Http.Requests.Last();
            Assert.EndsWith("/game/session/release", release.Url);
            Assert.Equal("s-1", (string)JObject.Parse(Encoding.UTF8.GetString(release.Body))["session_id"]);
            Assert.Equal(SessionState.None, rig.Keeper.State);
            rig.Timer.Advance(TimeSpan.FromMinutes(5));
            Assert.Equal(0, rig.Beats);
            var count = rig.Http.Requests.Count;
            Assert.True((await rig.Keeper.ReleaseAsync()).Ok); // nothing held: no request
            Assert.Equal(count, rig.Http.Requests.Count);
        });

        [Fact]
        public Task Already_active_leaves_no_lease_and_says_how_long_ago() => Run(async () =>
        {
            var rig = new Rig((req, i) => FakeHttp.Json(409, "{\"error\":\"session_already_active\",\"last_seen_seconds\":30}"));
            var r = await rig.Keeper.ClaimAsync();
            Assert.Equal(30, SessionErrors.LastSeenSeconds(r.Error));
            Assert.Equal(SessionState.None, rig.Keeper.State);
            Assert.Same(r, rig.Keeper.LastClaim);
            Assert.Equal(0, rig.Timer.Waiting);
        });

        [Fact]
        public Task Signed_out_claims_nothing_and_a_new_player_drops_the_old_lease() => Run(async () =>
        {
            var rig = new Rig((req, i) => req.Url.EndsWith("/claim") ? Lease("s-1") : Ok()) { Uid = null };
            var none = await rig.Keeper.ClaimAsync();
            Assert.Equal(PlaifulErrorCode.Unauthorized, none.Error.Code);
            Assert.Empty(rig.Http.Requests);
            rig.Uid = "uid-1";
            await rig.Keeper.ClaimAsync();
            rig.Keeper.OnUserChanged("uid-1");
            Assert.True(rig.Keeper.IsActive);
            rig.Keeper.OnUserChanged("uid-2");
            Assert.Equal(SessionState.None, rig.Keeper.State);
            rig.Timer.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(0, rig.Beats);
        });

        [Fact]
        public Task A_claim_while_one_runs_returns_that_one() => Run(async () =>
        {
            var http = new GatedHttp();
            var keeper = new SessionKeeper(new SessionRestClient(new ApiClient(http, new StaticTokenProvider("tok", "uid-1")), "https://api.example.com/dev"), () => Device, () => "uid-1", new SessionKeeperOptions { Delay = new ManualTimer().Delay });
            var a = keeper.ClaimAsync();
            var b = keeper.ClaimAsync();
            Assert.Same(a, b);
            http.Release(Lease("s-1"));
            await a;
            Assert.Single(http.Requests);
        });
    }
}
