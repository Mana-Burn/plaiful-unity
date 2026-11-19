using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    /// <summary>A transport the test drives: it records sends and delivers frames and closes on demand.</summary>
    internal sealed class FakeTransport : ILiveTransport
    {
        private readonly string _connectError;

        public FakeTransport(string connectError = null)
        {
            _connectError = connectError;
        }

        public event Action<string> MessageReceived;

        public event Action<string> Closed;

        public string Url { get; private set; }

        public List<JObject> Sent { get; } = new List<JObject>();

        public bool ClosedByClient { get; private set; }

        public Task<string> ConnectAsync(string url, CancellationToken cancellationToken)
        {
            Url = url;
            return Task.FromResult(_connectError);
        }

        public Task<bool> SendAsync(string text)
        {
            Sent.Add(JObject.Parse(text));
            return Task.FromResult(true);
        }

        public void Close()
        {
            ClosedByClient = true;
        }

        public void Dispose()
        {
        }

        public void Receive(string frame)
        {
            MessageReceived?.Invoke(frame);
        }

        public void Receive(JObject frame)
        {
            Receive(frame.ToString());
        }

        public void ServerClose(string reason = "gone")
        {
            Closed?.Invoke(reason);
        }

        public IEnumerable<string> Actions => Sent.Select(s => (string)s["action"]);
    }

    internal sealed class LiveRig
    {
        public LiveRig(Func<int, string> connectErrors = null, StaticTokenProvider tokens = null, Action<LiveSessionOptions> configure = null)
        {
            Tokens = tokens ?? new StaticTokenProvider("token-1", "uid-1", () => "token-2");
            var options = new LiveSessionOptions
            {
                TransportFactory = () =>
                {
                    var t = new FakeTransport(connectErrors?.Invoke(Transports.Count));
                    Transports.Add(t);
                    return t;
                },
                Delay = Timer.Delay,
                Jitter = () => 0,
                ClientVersion = "1.2.3",
            };
            configure?.Invoke(options);
            Session = new LiveSession("wss://ws.example.com/dev/", "game", () => Tokens, options);
            Session.StateChanged += s => States.Add(s);
        }

        public ManualTimer Timer { get; } = new ManualTimer();

        public StaticTokenProvider Tokens { get; set; }

        public LiveSession Session { get; }

        public List<FakeTransport> Transports { get; } = new List<FakeTransport>();

        public List<LiveConnectionState> States { get; } = new List<LiveConnectionState>();

        public FakeTransport Current => Transports[Transports.Count - 1];

        public static JObject AuthSuccess(string id = "conn-1")
        {
            return new JObject { ["type"] = "auth_success", ["connectionId"] = id, ["serverTime"] = "2026-11-18T12:00:00Z" };
        }

        public static JObject Push(string pushId = "push-1", string questId = "enc-1")
        {
            return new JObject
            {
                ["type"] = "encounter_push",
                ["pushId"] = pushId,
                ["timestamp"] = "2026-11-18T12:00:00Z",
                ["playerId"] = "uid-1",
                ["encounter"] = new JObject
                {
                    ["questId"] = questId,
                    ["title"] = "Ambush on the road",
                    ["quest_context"] = "interstitial",
                    ["entry"] = "n1",
                    ["nodes"] = new JObject
                    {
                        ["n1"] = new JObject { ["type"] = "combat", ["goto"] = "n2", ["enemy"] = new JObject { ["name"] = "Bandit" } },
                        ["n2"] = new JObject { ["type"] = "epilogue", ["close"] = "The road is clear." },
                    },
                    ["trigger"] = new JObject { ["parent_quest_id"] = "QUEST#game#q-12", ["phase"] = "travel_outbound" },
                },
            };
        }

        public async Task<PlaifulResult<LiveAuthSuccess>> Connect()
        {
            var task = Session.ConnectAsync();
            Assert.False(task.IsCompleted);
            Current.Receive(AuthSuccess());
            return await task;
        }
    }

    public class LiveProtocolTests
    {
        [Fact]
        public void The_socket_url_carries_the_uid_and_the_game_client_type()
        {
            Assert.Equal("wss://x.example.com/dev?playerId=uid%2B1&clientType=game", LiveMessages.ConnectUrl("wss://x.example.com/dev/", "uid+1"));
            Assert.Equal("wss://x/dev?a=1&playerId=u&clientType=game", LiveMessages.ConnectUrl("wss://x/dev?a=1", "u"));
            Assert.Throws<ArgumentException>(() => LiveMessages.ConnectUrl("(pending)", "u"));
            Assert.Throws<ArgumentException>(() => LiveMessages.ConnectUrl("wss://x", ""));
        }

        [Fact]
        public void Authenticate_names_the_product_the_uid_and_a_real_token()
        {
            var a = LiveMessages.Authenticate("uid-1", "game", "id-token", "1.0");
            Assert.Equal("authenticate", (string)a["action"]);
            Assert.Equal("uid-1", (string)a["playerId"]);
            Assert.Equal("game", (string)a["product"]);
            Assert.Equal("id-token", (string)a["sessionToken"]);
            Assert.Equal("1.0", (string)a["clientVersion"]);
            Assert.Equal("game", (string)a["clientType"]);
        }

        [Fact]
        public void Ack_and_nack_carry_the_quest_id_and_the_product()
        {
            var ack = LiveMessages.AckPush("p1", "uid-1", "enc-1", "game");
            Assert.Equal("ackPush", (string)ack["action"]);
            Assert.Equal("enc-1", (string)ack["questId"]);
            Assert.Equal("game", (string)ack["product"]);
            var nack = LiveMessages.NackPush("p1", "uid-1", "enc-1", null, "game");
            Assert.Equal("nackPush", (string)nack["action"]);
            Assert.Equal("enc-1", (string)nack["questId"]);
            Assert.Equal("unknown", (string)nack["reason"]);
            Assert.Null(LiveMessages.AckPush("p1", "uid-1", null, "game")["questId"]);
        }

        [Fact]
        public void A_state_report_has_the_active_quests_and_drops_empty_ids()
        {
            var r = LiveMessages.ReportState(new GameStateReport
            {
                State = GameStates.Traveling,
                ActiveQuests = new List<string> { "q-12", "", null },
                Position = new LivePosition(10, 20.5),
                Kingdom = "north",
            }, "uid-1", "game");
            Assert.Equal("reportState", (string)r["action"]);
            Assert.Equal("traveling", (string)r["state"]);
            Assert.Equal(new[] { "q-12" }, r["activeQuests"].ToObject<string[]>());
            Assert.Equal(20.5, (double)r["position"]["y"]);
            Assert.Equal("north", (string)r["kingdom"]);
            Assert.Null(r["currentBiome"]);
            Assert.Equal("game", (string)r["product"]);
            Assert.Equal("uid-1", (string)r["playerId"]);
        }
    }

    public class LiveMessageRouterTests
    {
        [Fact]
        public void Each_type_raises_its_own_event()
        {
            var router = new LiveMessageRouter();
            var seen = new List<string>();
            router.MessageReceived += m => seen.Add("any:" + m.Type);
            router.AuthSucceeded += m => seen.Add("auth:" + m.ConnectionId);
            router.AuthFailed += m => seen.Add("failed:" + m.Error);
            router.Pong += () => seen.Add("pong");
            router.EncounterPushed += p => seen.Add("push:" + p.QuestId);
            router.QuestUpdated += q => seen.Add("quest:" + q.UpdateType);
            router.WorldEvent += w => seen.Add("world:" + w.EventType);
            router.ArchetypeUpdated += a => seen.Add("arch:" + a.Label + ":" + a.Confidence);
            router.Error += e => seen.Add("error:" + e.Error);

            router.Route(LiveRig.AuthSuccess("c1").ToString());
            router.Route("{\"type\":\"auth_failed\",\"error\":\"not_approved\"}");
            router.Route("{\"type\":\"pong\"}");
            router.Route(LiveRig.Push().ToString());
            router.Route("{\"type\":\"quest_update\",\"update_type\":\"new\"}");
            router.Route("{\"type\":\"world_event\",\"event_type\":\"storm\"}");
            router.Route("{\"type\":\"archetype_update\",\"playerId\":\"u\",\"archetype\":{\"archetype\":\"explorer\",\"confidence\":0.75,\"sample_size\":12}}");
            router.Route("{\"type\":\"error\",\"error\":\"playerId is required\"}");
            router.Route("{\"type\":\"chunk\",\"text\":\"hi\"}");

            Assert.Equal(new[]
            {
                "any:auth_success", "auth:c1", "any:auth_failed", "failed:not_approved", "any:pong", "pong",
                "any:encounter_push", "push:enc-1", "any:quest_update", "quest:new", "any:world_event", "world:storm",
                "any:archetype_update", "arch:explorer:0.75", "any:error", "error:playerId is required", "any:chunk",
            }, seen);
        }

        [Fact]
        public void A_push_deserializes_its_encounter_graph_and_trigger()
        {
            var m = Assert.IsType<EncounterPush>(new LiveMessageRouter().Route(LiveRig.Push("p9", "enc-9").ToString()));
            Assert.Equal("p9", m.PushId);
            Assert.Equal("enc-9", m.QuestId);
            Assert.True(m.Encounter.IsInterstitial);
            Assert.True(m.Encounter.IsGraph);
            Assert.Equal("combat", m.Encounter.EntryNode.Type);
            Assert.Equal("encounter", m.Encounter.EntryNode.StageType);
            Assert.Equal("q-12", m.Encounter.Trigger.ParentQuestUuid);
            Assert.Equal("travel_outbound", m.Encounter.Trigger.Phase);
        }

        [Theory]
        [InlineData("{\"type\":\"encounter_push\",\"pushId\":\"p1\"}", "null_encounter")]
        [InlineData("{\"type\":\"encounter_push\",\"pushId\":\"p1\",\"encounter\":\"oops\"}", "deserialize_failed: encounter isn't an object")]
        [InlineData("{\"type\":\"encounter_push\",\"pushId\":\"p1\",\"encounter\":{\"title\":\"no id\"}}", "missing_quest_id")]
        public void An_unreadable_push_is_rejected_not_raised(string frame, string reason)
        {
            var router = new LiveMessageRouter();
            PushRejection rejected = null;
            var raised = false;
            router.PushRejected += r => rejected = r;
            router.EncounterPushed += p => raised = true;
            router.Route(frame);
            Assert.False(raised);
            Assert.Equal("p1", rejected.PushId);
            Assert.Equal(reason, rejected.Reason);
        }

        [Fact]
        public void A_handler_that_throws_doesnt_stop_the_others_and_junk_is_dropped()
        {
            var router = new LiveMessageRouter();
            var second = false;
            router.Pong += () => throw new InvalidOperationException("boom");
            router.Pong += () => second = true;
            router.Route("{\"type\":\"pong\"}");
            Assert.True(second);
            Assert.Null(router.Route("not json"));
            Assert.Null(router.Route("[1,2]"));
            Assert.Null(router.Route(""));
        }

        [Theory]
        [InlineData("invalid_token", PlaifulErrorCode.Unauthorized)]
        [InlineData("auth_token_required", PlaifulErrorCode.Unauthorized)]
        [InlineData("not_approved", PlaifulErrorCode.Forbidden)]
        [InlineData("access_not_configured", PlaifulErrorCode.Forbidden)]
        public void Auth_failures_map_to_errors(string error, string code)
        {
            var f = new LiveAuthFailure(new JObject { ["type"] = "auth_failed", ["error"] = error });
            var e = f.ToError();
            Assert.Equal(code, e.Code);
            Assert.Equal(error, e.ServerCode);
            Assert.Equal(error == "not_approved", f.IsNotApproved);
        }
    }

    public class ReconnectBackoffTests
    {
        [Fact]
        public void It_doubles_from_one_second_to_thirty()
        {
            var b = new ReconnectBackoff();
            var delays = Enumerable.Range(0, 8).Select(_ => b.Next(0).TotalSeconds).ToArray();
            Assert.Equal(new double[] { 1, 2, 4, 8, 16, 30, 30, 30 }, delays);
            Assert.Equal(8, b.Attempt);
            b.Reset();
            Assert.Equal(1, b.Next().TotalSeconds);
        }

        [Fact]
        public void Jitter_takes_up_to_a_fifth_off_and_never_exceeds_the_cap()
        {
            var b = new ReconnectBackoff();
            Assert.Equal(30 * 0.8, b.DelayFor(10, 0.999999).TotalSeconds, 3);
            Assert.Equal(0.9, b.DelayFor(0, 0.5).TotalSeconds, 3);
            Assert.True(b.DelayFor(100, 0).TotalSeconds <= 30);
            Assert.Equal(1, b.DelayFor(-3).TotalSeconds);
        }
    }

    public class LiveSessionTests
    {
        public LiveSessionTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        [Fact]
        public async Task It_connects_with_the_uid_and_authenticates_with_the_product_and_token()
        {
            var rig = new LiveRig();
            var connected = 0;
            rig.Session.Connected += _ => connected++;
            var r = await rig.Connect();
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("conn-1", r.Value.ConnectionId);
            Assert.Equal("wss://ws.example.com/dev?playerId=uid-1&clientType=game", rig.Current.Url);
            var auth = rig.Current.Sent.Single();
            Assert.Equal("authenticate", (string)auth["action"]);
            Assert.Equal("uid-1", (string)auth["playerId"]);
            Assert.Equal("game", (string)auth["product"]);
            Assert.Equal("token-1", (string)auth["sessionToken"]);
            Assert.Equal("1.2.3", (string)auth["clientVersion"]);
            Assert.Equal(LiveConnectionState.Connected, rig.Session.State);
            Assert.Equal(new[] { LiveConnectionState.Connecting, LiveConnectionState.Authenticating, LiveConnectionState.Connected }, rig.States);
            Assert.Equal(1, connected);
            Assert.Equal("uid-1", rig.Session.PlayerId);
        }

        [Fact]
        public async Task Without_a_url_product_or_player_nothing_is_sent()
        {
            var noUrl = new LiveSession("(not deployed in this environment)", "game", () => new StaticTokenProvider("t", "u"), new LiveSessionOptions { TransportFactory = () => throw new InvalidOperationException() });
            Assert.Equal(PlaifulErrorCode.NotConfigured, (await noUrl.ConnectAsync()).Error.Code);
            var noProduct = new LiveSession("wss://x", "", () => new StaticTokenProvider("t", "u"));
            Assert.Equal(PlaifulErrorCode.NotConfigured, (await noProduct.ConnectAsync()).Error.Code);
            var noTokens = new LiveSession("wss://x", "game", () => null);
            Assert.Equal(PlaifulErrorCode.NotConfigured, (await noTokens.ConnectAsync()).Error.Code);

            var rig = new LiveRig(tokens: new StaticTokenProvider(null, null));
            var r = await rig.Session.ConnectAsync();
            Assert.Equal(PlaifulErrorCode.Unauthorized, r.Error.Code);
            Assert.Empty(rig.Transports);
            Assert.Equal(LiveConnectionState.Disconnected, rig.Session.State);
        }

        [Fact]
        public async Task An_invalid_token_is_refreshed_once_then_the_handshake_is_sent_again()
        {
            var rig = new LiveRig();
            var task = rig.Session.ConnectAsync();
            rig.Current.Receive("{\"type\":\"auth_failed\",\"error\":\"invalid_token\"}");
            Assert.Equal(1, rig.Tokens.RefreshCount);
            Assert.Equal(new[] { "token-1", "token-2" }, rig.Current.Sent.Select(s => (string)s["sessionToken"]));
            rig.Current.Receive(LiveRig.AuthSuccess());
            Assert.True((await task).Ok);
            Assert.Single(rig.Transports);
        }

        [Fact]
        public async Task A_second_token_refusal_stops_and_never_reconnects()
        {
            var rig = new LiveRig();
            LiveAuthFailure failed = null;
            rig.Session.AuthFailed += f => failed = f;
            var task = rig.Session.ConnectAsync();
            rig.Current.Receive("{\"type\":\"auth_failed\",\"error\":\"invalid_token\"}");
            rig.Current.Receive("{\"type\":\"auth_failed\",\"error\":\"invalid_token\"}");
            var r = await task;
            Assert.Equal(PlaifulErrorCode.Unauthorized, r.Error.Code);
            Assert.Equal("invalid_token", r.Error.ServerCode);
            Assert.Equal(LiveConnectionState.Refused, rig.Session.State);
            Assert.Equal("invalid_token", failed.Error);
            Assert.True(rig.Current.ClosedByClient);
            rig.Timer.Advance(TimeSpan.FromMinutes(5));
            Assert.Single(rig.Transports);
        }

        [Fact]
        public async Task Not_approved_stops_at_once()
        {
            var rig = new LiveRig();
            var task = rig.Session.ConnectAsync();
            rig.Current.Receive("{\"type\":\"auth_failed\",\"error\":\"not_approved\"}");
            var r = await task;
            Assert.Equal(PlaifulErrorCode.Forbidden, r.Error.Code);
            Assert.Equal(0, rig.Tokens.RefreshCount);
            Assert.True(rig.Session.LastAuthFailure.IsNotApproved);
            Assert.Equal(LiveConnectionState.Refused, rig.Session.State);
        }

        [Fact]
        public async Task A_lost_socket_reconnects_with_backoff_reauthenticates_and_resends_the_last_report()
        {
            var rig = new LiveRig(connectErrors: i => i == 1 || i == 2 ? "refused" : null);
            await rig.Connect();
            rig.Session.ReportState(new GameStateReport { State = GameStates.Traveling, ActiveQuests = new List<string> { "q-12" } });
            Assert.Equal(new[] { "authenticate", "reportState" }, rig.Current.Actions);
            var lost = new List<string>();
            rig.Session.Disconnected += r => lost.Add(r);

            rig.Current.ServerClose("bye");
            Assert.Equal(new[] { "bye" }, lost);
            Assert.Equal(LiveConnectionState.Reconnecting, rig.Session.State);
            Assert.Single(rig.Transports);
            rig.Timer.Advance(TimeSpan.FromMilliseconds(999));
            Assert.Single(rig.Transports);
            rig.Timer.Advance(TimeSpan.FromMilliseconds(1)); // 1 s: attempt 2 fails to connect
            Assert.Equal(2, rig.Transports.Count);
            rig.Timer.Advance(TimeSpan.FromSeconds(2));      // 2 s: attempt 3 fails
            Assert.Equal(3, rig.Transports.Count);
            rig.Timer.Advance(TimeSpan.FromSeconds(3.9));
            Assert.Equal(3, rig.Transports.Count);
            rig.Timer.Advance(TimeSpan.FromSeconds(0.1));    // 4 s: attempt 4 connects
            Assert.Equal(4, rig.Transports.Count);
            Assert.Equal(LiveConnectionState.Authenticating, rig.Session.State);
            rig.Current.Receive(LiveRig.AuthSuccess("conn-2"));
            Assert.Equal(new[] { "authenticate", "reportState" }, rig.Current.Actions);
            Assert.Equal(new[] { "q-12" }, rig.Current.Sent[1]["activeQuests"].ToObject<string[]>());
            Assert.Equal("conn-2", rig.Session.ConnectionId);

            // A success resets the schedule.
            rig.Current.ServerClose();
            rig.Timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(5, rig.Transports.Count);
        }

        [Fact]
        public async Task It_pings_every_300_seconds_and_reconnects_when_no_pong_comes()
        {
            var rig = new LiveRig();
            await rig.Connect();
            rig.Timer.Advance(TimeSpan.FromSeconds(299));
            Assert.Equal(new[] { "authenticate" }, rig.Current.Actions);
            rig.Timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(new[] { "authenticate", "ping" }, rig.Current.Actions);
            rig.Current.Receive("{\"type\":\"pong\"}");
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(LiveConnectionState.Connected, rig.Session.State);
            rig.Timer.Advance(TimeSpan.FromSeconds(270));
            Assert.Equal(new[] { "authenticate", "ping", "ping" }, rig.Current.Actions);
            rig.Timer.Advance(TimeSpan.FromSeconds(30)); // no pong
            Assert.Equal(LiveConnectionState.Reconnecting, rig.Session.State);
            Assert.True(rig.Transports[0].ClosedByClient);
            rig.Timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(2, rig.Transports.Count);
        }

        [Fact]
        public async Task A_handshake_with_no_answer_times_out_and_retries()
        {
            var rig = new LiveRig();
            var task = rig.Session.ConnectAsync();
            rig.Timer.Advance(TimeSpan.FromSeconds(20));
            var r = await task;
            Assert.Equal(PlaifulErrorCode.Timeout, r.Error.Code);
            Assert.Equal(LiveConnectionState.Reconnecting, rig.Session.State);
            rig.Timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(2, rig.Transports.Count);
        }

        [Fact]
        public async Task A_push_is_acked_before_the_game_hears_of_it_and_raised_once_per_session()
        {
            var rig = new LiveRig();
            await rig.Connect();
            var sentWhenRaised = -1;
            var raised = new List<EncounterPush>();
            rig.Session.EncounterPushed += p =>
            {
                sentWhenRaised = rig.Current.Sent.Count;
                raised.Add(p);
            };
            rig.Current.Receive(LiveRig.Push("push-1", "enc-1"));
            Assert.Equal(new[] { "authenticate", "ackPush" }, rig.Current.Actions);
            Assert.Equal(2, sentWhenRaised);
            var ack = rig.Current.Sent[1];
            Assert.Equal("push-1", (string)ack["pushId"]);
            Assert.Equal("enc-1", (string)ack["questId"]);
            Assert.Equal("uid-1", (string)ack["playerId"]);
            Assert.Equal("game", (string)ack["product"]);

            rig.Current.Receive(LiveRig.Push("push-2", "enc-1"));
            Assert.Single(raised);
            Assert.Equal(new[] { "authenticate", "ackPush", "ackPush" }, rig.Current.Actions);

            rig.Session.ForgetPush("enc-1");
            rig.Current.Receive(LiveRig.Push("push-3", "enc-1"));
            Assert.Equal(2, raised.Count);
        }

        [Fact]
        public async Task An_unreadable_push_is_nacked_with_its_quest_id_when_known()
        {
            var rig = new LiveRig();
            await rig.Connect();
            rig.Current.Receive("{\"type\":\"encounter_push\",\"pushId\":\"p1\",\"encounter\":{\"questId\":\"\",\"title\":\"x\"}}");
            var nack = rig.Current.Sent.Last();
            Assert.Equal("nackPush", (string)nack["action"]);
            Assert.Equal("p1", (string)nack["pushId"]);
            Assert.Equal("missing_quest_id", (string)nack["reason"]);
            Assert.Equal("game", (string)nack["product"]);
        }

        [Fact]
        public async Task The_game_can_nack_a_push_it_cant_play()
        {
            var rig = new LiveRig();
            await rig.Connect();
            EncounterPush push = null;
            rig.Session.EncounterPushed += p => push = p;
            rig.Current.Receive(LiveRig.Push());
            Assert.True(rig.Session.NackPush(push, "no_combat_atom"));
            var nack = rig.Current.Sent.Last();
            Assert.Equal("nackPush", (string)nack["action"]);
            Assert.Equal("enc-1", (string)nack["questId"]);
            Assert.Equal("no_combat_atom", (string)nack["reason"]);
        }

        [Fact]
        public async Task Disconnect_stops_reconnecting_and_reports_are_kept_for_the_next_connection()
        {
            var rig = new LiveRig();
            await rig.Connect();
            rig.Session.Disconnect();
            Assert.Equal(LiveConnectionState.Disconnected, rig.Session.State);
            Assert.True(rig.Current.ClosedByClient);
            Assert.False(rig.Session.ReportState(new GameStateReport { State = "idle", ActiveQuests = new List<string> { "q-1" } }));
            rig.Timer.Advance(TimeSpan.FromMinutes(10));
            Assert.Single(rig.Transports);

            await rig.Connect();
            Assert.Equal(new[] { "authenticate", "reportState" }, rig.Current.Actions);
        }

        [Fact]
        public async Task Reconnect_reopens_for_the_new_player()
        {
            var rig = new LiveRig();
            await rig.Connect();
            rig.Tokens = new StaticTokenProvider("token-b", "uid-b");
            rig.Session.Reconnect();
            Assert.Equal(2, rig.Transports.Count);
            Assert.Equal("wss://ws.example.com/dev?playerId=uid-b&clientType=game", rig.Current.Url);
            Assert.Equal("uid-b", (string)rig.Current.Sent[0]["playerId"]);
            Assert.Equal("token-b", (string)rig.Current.Sent[0]["sessionToken"]);
        }

        [Fact]
        public async Task CheckAlive_pings_now_and_a_later_message_refusal_with_auth_required_reauthenticates()
        {
            var rig = new LiveRig();
            await rig.Connect();
            rig.Session.CheckAlive();
            Assert.Equal("ping", rig.Current.Actions.Last());
            rig.Current.Receive("{\"type\":\"pong\"}");
            rig.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(LiveConnectionState.Connected, rig.Session.State);

            rig.Current.Receive("{\"type\":\"auth_error\",\"error\":\"auth_required\"}");
            Assert.Equal("authenticate", rig.Current.Actions.Last());
            Assert.Equal("token-2", (string)rig.Current.Sent.Last()["sessionToken"]);
            Assert.Equal(LiveConnectionState.Connected, rig.Session.State);
        }

        [Fact]
        public async Task Send_adds_the_product_and_player()
        {
            var rig = new LiveRig();
            Assert.False(rig.Session.Send(new JObject { ["action"] = "sendMessage" }));
            await rig.Connect();
            Assert.True(rig.Session.Send(new JObject { ["action"] = "sendMessage", ["engineId"] = "thespis" }));
            var m = rig.Current.Sent.Last();
            Assert.Equal("game", (string)m["product"]);
            Assert.Equal("uid-1", (string)m["playerId"]);
        }
    }

    public class ClientWebSocketTransportTests
    {
        [Fact]
        public async Task It_sends_and_receives_text_frames_against_a_real_socket()
        {
            var port = new Random().Next(42000, 48000);
            var prefix = "http://localhost:" + port + "/";
            using var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
            }
            catch (HttpListenerException)
            {
                return; // no listener on this machine
            }

            var server = Task.Run(async () =>
            {
                var ctx = await listener.GetContextAsync();
                Assert.Equal("uid-1", ctx.Request.QueryString["playerId"]);
                var ws = (await ctx.AcceptWebSocketAsync(null)).WebSocket;
                var buffer = new byte[64 * 1024];
                var r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                var text = Encoding.UTF8.GetString(buffer, 0, r.Count);
                var big = new string('x', 20000); // more than one receive buffer
                var reply = Encoding.UTF8.GetBytes("{\"type\":\"echo\",\"got\":" + text + ",\"big\":\"" + big + "\"}");
                await ws.SendAsync(new ArraySegment<byte>(reply), WebSocketMessageType.Text, true, CancellationToken.None);
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            });

            var t = new ClientWebSocketTransport();
            var got = new TaskCompletionSource<string>();
            var closed = new TaskCompletionSource<string>();
            t.MessageReceived += m => got.TrySetResult(m);
            t.Closed += r => closed.TrySetResult(r);
            Assert.Null(await t.ConnectAsync("ws://localhost:" + port + "/?playerId=uid-1&clientType=game", CancellationToken.None));
            Assert.True(await t.SendAsync("{\"action\":\"ping\"}"));
            var frame = JObject.Parse(await got.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal("ping", (string)frame["got"]["action"]);
            Assert.Equal(20000, ((string)frame["big"]).Length);
            Assert.Contains("closed", await closed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            await server;
            Assert.False(await t.SendAsync("late"));
            t.Dispose();
        }

        [Fact]
        public async Task A_refused_connection_reports_why()
        {
            var t = new ClientWebSocketTransport(TimeSpan.FromSeconds(5));
            var error = await t.ConnectAsync("ws://localhost:1/", CancellationToken.None);
            Assert.False(string.IsNullOrEmpty(error));
            t.Dispose();
        }
    }
}
