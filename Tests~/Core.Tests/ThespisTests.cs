using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class ThespisMessagesTests
    {
        [Fact]
        public void A_line_names_thespis_the_product_the_persona_and_the_uid_as_user_id()
        {
            var r = ThespisMessages.SendMessage("vale", "Can you get the scrubber running?", new ThespisSayOptions
            {
                SituationId = "hard-landing",
                LiveState = new ThespisLiveState { Concerns = { "oxygen falling" } }.Reading("o2", "O2", "43%", "low", "down"),
                FreshContext = true,
            }, "marooned", "uid-1", 2000);
            Assert.True(r.Ok, r.ToString());
            var f = r.Value;
            Assert.Equal("sendMessage", (string)f["action"]);
            Assert.Equal("thespis", (string)f["engineId"]);
            Assert.Equal("marooned", (string)f["product"]);
            Assert.Equal("vale", (string)f["personaId"]);
            Assert.Equal("hard-landing", (string)f["situationId"]);
            Assert.Equal("uid-1", (string)f["userId"]);
            Assert.Equal("Can you get the scrubber running?", (string)f["message"]);
            Assert.Equal("43%", (string)f["liveState"]["readings"]["o2"]["value"]);
            Assert.Equal("down", (string)f["liveState"]["readings"]["o2"]["trend"]);
            Assert.Equal("oxygen falling", (string)f["liveState"]["concerns"][0]);
            Assert.True((bool)f["freshContext"]);
            Assert.Null(f["event"]);
            Assert.Null(f["generation"]);
            Assert.Null(f["personaOverride"]);
            Assert.Matches("^[0-9a-f]{32}$", (string)f["turnId"]);
            Assert.True((bool)f["stream"], "word by word unless the game turns it off");
        }

        [Fact]
        public void A_line_keeps_the_games_turn_id_and_can_ask_for_one_piece()
        {
            var r = ThespisMessages.SendMessage("vale", "Hi", new ThespisSayOptions
            {
                TurnId = "line-7",
                Stream = false,
                Extra = new JObject { ["turnId"] = "other", ["stream"] = true },
            }, "game", "uid-1", 2000);
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("line-7", (string)r.Value["turnId"]);
            Assert.Null(r.Value["stream"]);
            Assert.NotEqual((string)ThespisMessages.SendMessage("vale", "Hi", null, "game", "uid-1", 0).Value["turnId"],
                (string)ThespisMessages.SendMessage("vale", "Hi", null, "game", "uid-1", 0).Value["turnId"]);
            var bad = ThespisMessages.SendMessage("vale", "Hi", new ThespisSayOptions { TurnId = "has space" }, "game", "uid-1", 0);
            Assert.False(bad.Ok);
            Assert.Equal(ThespisErrors.InvalidRequest, bad.Error.ServerCode);
        }

        [Fact]
        public void The_servers_hourly_line_cap_is_throttled()
        {
            var e = ThespisMessages.ErrorFrom(new LiveMessage(JObject.Parse("{\"type\":\"error\",\"code\":\"throttled\",\"error\":\"This player has sent 120 lines\",\"retryAfterS\":61}")));
            Assert.Equal(PlaifulErrorCode.Throttled, e.Code);
            Assert.Equal(ThespisErrors.ServerLineCap, e.ServerCode);
            Assert.Equal(61, (int)e.Details["retryAfterS"]);
            Assert.Equal(PlaifulErrorCode.Server, ThespisMessages.ErrorFrom(new LiveMessage(JObject.Parse("{\"type\":\"error\",\"error\":\"x\"}"))).Code);
        }

        [Fact]
        public void A_world_event_has_an_empty_message_and_extras_cant_override_the_sdks_fields()
        {
            var r = ThespisMessages.SendMessage("vale", null, new ThespisSayOptions
            {
                Event = "The hull groans as the storm hits.",
                Extra = new JObject { ["appraisal"] = "x", ["personaOverride"] = new JObject(), ["engineId"] = "ovid", ["userId"] = "someone" },
                SituationOverride = new JObject { ["present"] = "The lights flicker." },
                LocalRelease = "foreman-turn-llamaserver-qwen3.5-4b",
            }, "marooned", "uid-1", 2000);
            Assert.True(r.Ok, r.ToString());
            Assert.Equal(string.Empty, (string)r.Value["message"]);
            Assert.Equal("The hull groans as the storm hits.", (string)r.Value["event"]);
            Assert.Equal("x", (string)r.Value["appraisal"]);
            Assert.Null(r.Value["personaOverride"]);
            Assert.Equal("thespis", (string)r.Value["engineId"]);
            Assert.Equal("uid-1", (string)r.Value["userId"]);
            Assert.Equal("The lights flicker.", (string)r.Value["situationOverride"]["present"]);
            Assert.Equal("local", (string)r.Value["generation"]);
            Assert.Equal("foreman-turn-llamaserver-qwen3.5-4b", (string)r.Value["release"]);
            var plain = ThespisMessages.WithoutLocal(r.Value);
            Assert.Null(plain["generation"]);
            Assert.Null(plain["release"]);
            Assert.Equal("local", (string)r.Value["generation"]);
        }

        [Theory]
        [InlineData("vale guard", "hi", null, null)]
        [InlineData("", "hi", null, null)]
        [InlineData("vale", "  ", null, null)]
        [InlineData("vale", "hi", "bad situation", null)]
        [InlineData("vale", "hi", null, "Not A Release")]
        public void A_line_the_server_would_refuse_isnt_built(string persona, string message, string situation, string release)
        {
            var r = ThespisMessages.SendMessage(persona, message, new ThespisSayOptions { SituationId = situation, LocalRelease = release }, "game", "uid-1", 2000);
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.BadRequest, r.Error.Code);
            Assert.Equal(ThespisErrors.InvalidRequest, r.Error.ServerCode);
        }

        [Fact]
        public void Caps_tasks_and_overrides_are_checked_before_sending()
        {
            Assert.False(ThespisMessages.SendMessage("vale", new string('a', 2001), null, "game", "uid-1", 2000).Ok);
            Assert.True(ThespisMessages.SendMessage("vale", new string('a', 2001), null, "game", "uid-1", 0).Ok);
            var noSteps = new ThespisSayOptions { LiveState = new ThespisLiveState { Task = new ThespisTask { Id = "reseat" } } };
            Assert.Contains("step", ThespisMessages.SendMessage("vale", "go", noSteps, "game", "uid-1", 0).Error.Message);
            var big = new ThespisSayOptions { SituationOverride = new JValue(new string('x', 33000)) };
            Assert.Contains("32 KB", ThespisMessages.SendMessage("vale", "go", big, "game", "uid-1", 0).Error.Message);
            Assert.Equal(PlaifulErrorCode.NotConfigured, ThespisMessages.SendMessage("vale", "go", null, null, "uid-1", 0).Error.Code);
            Assert.Equal(PlaifulErrorCode.Unauthorized, ThespisMessages.SendMessage("vale", "go", null, "game", null, 0).Error.Code);
        }

        [Fact]
        public void A_guided_task_is_sent_with_its_covered_steps_and_a_judgment_adds_to_them()
        {
            var task = new ThespisTask
            {
                Id = "reseat-scrubber",
                Goal = "Get the CO2 scrubber running again",
                Steps = { new ThespisTaskStep("vent", "vent the chamber first"), new ThespisTaskStep("reseat", "pull the cell and seat it back") },
                Covered = { "vent" },
                DurationS = 15,
            };
            var json = task.ToJson();
            Assert.Equal("reseat-scrubber", (string)json["id"]);
            Assert.Equal(2, ((JArray)json["steps"]).Count);
            Assert.Equal(new[] { "vent" }, json["covered"].ToObject<string[]>());
            Assert.Equal(15.0, (double)json["durationS"]);
            Assert.False((bool)json["learned"]);
            var judgment = ThespisTaskJudgment.Read(JObject.Parse("{\"taskId\":\"reseat-scrubber\",\"covered\":[\"reseat\",\"vent\"],\"complete\":true,\"reason\":\"told her\"}"));
            Assert.True(task.MarkCovered(judgment));
            Assert.Equal(new[] { "vent", "reseat" }, task.Covered);
            Assert.False(task.MarkCovered(judgment));
            Assert.False(task.MarkCovered(ThespisTaskJudgment.Read(JObject.Parse("{\"taskId\":\"other\",\"covered\":[\"x\"]}"))));
            var tooMany = new ThespisTask { Id = "t", Steps = Enumerable.Range(0, 13).Select(i => new ThespisTaskStep("s" + i, null)).ToList() };
            Assert.NotNull(tooMany.Problem());
        }

        [Fact]
        public void A_complete_frame_reads_text_delta_mood_judgment_and_cost()
        {
            var frame = JObject.Parse(@"{
              ""type"": ""complete"", ""fullResponse"": ""Manageable. The wind's the problem."",
              ""delta"": { ""conditions"": { ""scrubber"": ""nominal"" }, ""telemetry"": { ""o2"": 55, ""bad"": ""x"" }, ""urgency"": ""stable"", ""status"": ""live"", ""alert"": ""Scrubber restored"" },
              ""thespisState"": { ""mood"": { ""valence"": 40, ""arousal"": 61, ""dominance"": 55 }, ""tension"": 72, ""cornered"": true, ""breakPoint"": 70, ""peak_tension"": 80,
                                  ""last"": { ""kind"": ""loader"", ""threat"": 30, ""tension_delta"": 12, ""reason"": ""bad news"", ""interpersonal"": ""hostile"", ""interpersonal_weight"": 100 } },
              ""taskJudgment"": { ""taskId"": ""reseat"", ""covered"": [""vent""], ""complete"": false },
              ""cost"": { ""estimatedUsd"": 0.0042, ""model"": ""us.anthropic.claude-sonnet-5-5"" } }");
            var reply = new ThespisReply("vale", "hard-landing", frame, "Manageable. The wind");
            Assert.Equal("Manageable. The wind's the problem.", reply.Text);
            Assert.Equal("Manageable. The wind", reply.StreamedText);
            Assert.Equal("nominal", reply.Delta.Conditions["scrubber"]);
            Assert.Equal(55, reply.Delta.Telemetry["o2"]);
            Assert.False(reply.Delta.Telemetry.ContainsKey("bad"));
            Assert.Equal("stable", reply.Delta.Urgency);
            Assert.Equal("Scrubber restored", reply.Delta.Alert);
            Assert.False(reply.Delta.IsEmpty);
            Assert.Equal(72, reply.State.Tension);
            Assert.True(reply.State.Cornered);
            Assert.Equal(61, reply.State.Mood.Arousal);
            Assert.Equal("loader", reply.State.Last.Kind);
            Assert.Equal("hostile", reply.State.Last.Interpersonal);
            Assert.Equal(new[] { "vent" }, reply.TaskJudgment.Covered);
            Assert.Equal(0.0042, reply.Cost.EstimatedUsd);
            Assert.False(reply.IsLocal);

            var bare = new ThespisReply("vale", null, JObject.Parse("{\"type\":\"complete\"}"), "streamed only");
            Assert.Equal("streamed only", bare.Text);
            Assert.True(bare.Delta.IsEmpty);
            Assert.Null(bare.State);
        }

        [Fact]
        public void Deltas_merge_and_older_frame_shapes_are_read()
        {
            var a = ThespisDelta.FromFrame(JObject.Parse("{\"worldVariablesToSet\":{\"gate\":\"open\"}}"));
            Assert.Equal("open", a.Conditions["gate"]);
            var b = ThespisDelta.FromFrame(JObject.Parse("{\"stateDelta\":{\"conditions\":{\"seal\":\"breach\"},\"urgency\":\"critical\"}}"));
            var m = a.Merge(b);
            Assert.Equal("open", m.Conditions["gate"]);
            Assert.Equal("breach", m.Conditions["seal"]);
            Assert.Equal("critical", m.Urgency);
            Assert.Null(ThespisDelta.FromFrame(JObject.Parse("{\"type\":\"complete\"}")));
        }

        [Fact]
        public void Reset_ids_are_deduplicated_and_checked()
        {
            Assert.Equal(new[] { "vale", "orin" }, ThespisMessages.ResetIds(new[] { "vale", "orin", "vale" }).Value);
            Assert.False(ThespisMessages.ResetIds(new string[0]).Ok);
            Assert.False(ThespisMessages.ResetIds(new[] { "not ok" }).Ok);
            Assert.False(ThespisMessages.ResetIds(Enumerable.Range(0, 51).Select(i => "p" + i)).Ok);
        }

        [Fact]
        public void A_local_result_carries_the_turn_and_the_line_or_a_failure_code()
        {
            var ok = ThespisMessages.LocalGenerateResult("t-1", LocalGenerateReply.Ok("Copy.", new[] { "Copy.", "Copy that, moving." }, 900, 120));
            Assert.Equal("localGenerateResult", (string)ok["action"]);
            Assert.Equal("t-1", (string)ok["turnId"]);
            Assert.Equal("Copy.", (string)ok["text"]);
            Assert.Equal(2, ((JArray)ok["candidates"]).Count);
            Assert.Equal(900, (long)ok["totalMs"]);
            Assert.Null(ok["failed"]);
            Assert.Equal("no_model", (string)ThespisMessages.LocalGenerateResult("t-1", LocalGenerateReply.Fail("no_model"))["failed"]);
            Assert.Equal("failed", (string)ThespisMessages.LocalGenerateResult("t-1", LocalGenerateReply.Fail("Bad Code!"))["failed"]);
            Assert.Equal("empty_reply", (string)ThespisMessages.LocalGenerateResult("t-1", LocalGenerateReply.Ok("  "))["failed"]);
        }
    }

    internal sealed class ChatRig
    {
        public ChatRig(Action<ThespisChatOptions> configure = null, Action<LiveSessionOptions> session = null)
        {
            Live = new LiveRig(configure: session);
            var options = new ThespisChatOptions { Delay = Live.Timer.Delay };
            configure?.Invoke(options);
            Chat = new ThespisChat(Live.Session, options);
        }

        public LiveRig Live { get; }

        public ThespisChat Chat { get; }

        public FakeTransport Socket => Live.Current;

        public List<JObject> Lines => Socket.Sent.Where(s => (string)s["action"] == "sendMessage").ToList();

        public void Frame(string json)
        {
            Socket.Receive(json);
        }

        public void Complete(string text = "Done.")
        {
            Socket.Receive(new JObject { ["type"] = "complete", ["fullResponse"] = text });
        }
    }

    public class ThespisChatTests
    {
        [Fact]
        public async Task A_reply_streams_in_and_completes_with_the_whole_text()
        {
            var rig = new ChatRig();
            await rig.Live.Connect();
            var turn = rig.Chat.Say("vale", "Status?", new ThespisSayOptions { SituationId = "hard-landing" });
            var pieces = new List<string>();
            var statuses = new List<string>();
            var deltas = new List<ThespisDelta>();
            var resets = 0;
            turn.Chunk += pieces.Add;
            turn.StatusChanged += s => statuses.Add(s.Status);
            turn.DeltaReceived += deltas.Add;
            turn.TextReset += () => resets++;

            var line = rig.Lines.Single();
            Assert.Equal("uid-1", (string)line["userId"]);
            Assert.Equal("game", (string)line["product"]);
            Assert.Equal("uid-1", (string)line["playerId"]);
            Assert.Equal(ThespisTurnState.Sent, turn.State);

            rig.Frame("{\"type\":\"status\",\"status\":\"thinking\",\"message\":\"Processing your request...\"}");
            rig.Frame("{\"type\":\"chunk\",\"text\":\"Wrong \"}");
            rig.Frame("{\"type\":\"stream_reset\"}");
            rig.Frame("{\"type\":\"chunk\",\"text\":\"Manageable. \"}");
            rig.Frame("{\"type\":\"chunk\",\"content\":\"The wind\"}");
            Assert.Equal(ThespisTurnState.Streaming, turn.State);
            Assert.Equal("Manageable. The wind", turn.Text);
            Assert.False(turn.IsDone);
            rig.Frame("{\"type\":\"complete\",\"fullResponse\":\"Manageable. The wind's the problem.\",\"delta\":{\"conditions\":{\"scrubber\":\"nominal\"}},\"thespisState\":{\"tension\":40}}");

            var reply = await turn;
            Assert.True(reply.Ok, reply.ToString());
            Assert.Equal("Manageable. The wind's the problem.", reply.Value.Text);
            Assert.Equal("nominal", reply.Value.Delta.Conditions["scrubber"]);
            Assert.Equal(40, reply.Value.State.Tension);
            Assert.Equal("vale", reply.Value.PersonaId);
            Assert.Equal("hard-landing", reply.Value.SituationId);
            Assert.Equal(new[] { "Wrong ", "Manageable. ", "The wind" }, pieces);
            Assert.Equal(new[] { "thinking" }, statuses);
            Assert.Equal(1, resets);
            Assert.Single(deltas);
            Assert.Equal(ThespisTurnState.Completed, turn.State);
            Assert.Null(rig.Chat.Current);
        }

        [Fact]
        public async Task Frames_tagged_with_another_lines_turn_id_are_ignored_and_complete_reports_the_contract()
        {
            var rig = new ChatRig();
            await rig.Live.Connect();
            var turn = rig.Chat.Say("vale", "Status?", new ThespisSayOptions { TurnId = "line-1" });
            Assert.Equal("line-1", turn.TurnId);
            Assert.Equal("line-1", (string)rig.Lines.Single()["turnId"]);
            rig.Frame("{\"type\":\"chunk\",\"text\":\"stale \",\"turnId\":\"line-0\",\"personaId\":\"orin\"}");
            rig.Frame("{\"type\":\"chunk\",\"text\":\"Fine.\",\"turnId\":\"line-1\",\"personaId\":\"vale\"}");
            rig.Frame("{\"type\":\"complete\",\"fullResponse\":\"stale\",\"turnId\":\"line-0\"}");
            Assert.False(turn.IsDone, "another line's complete isn't this one's");
            rig.Frame("{\"type\":\"complete\",\"fullResponse\":\"Fine.\",\"turnId\":\"line-1\",\"contract\":\"0.1\"}");
            var reply = await turn;
            Assert.True(reply.Ok, reply.ToString());
            Assert.Equal("Fine.", reply.Value.StreamedText);
            Assert.Equal(ContractVersion.Current, ContractVersion.Shared.Last?.Server);
        }

        [Fact]
        public async Task One_line_is_in_flight_at_a_time_and_the_next_goes_after_complete_or_error()
        {
            var rig = new ChatRig();
            await rig.Live.Connect();
            var first = rig.Chat.Say("vale", "One");
            var second = rig.Chat.Say("orin", "Two");
            Assert.Single(rig.Lines);
            Assert.Equal(1, rig.Chat.Queued);
            Assert.Equal(ThespisTurnState.Queued, second.State);
            rig.Frame("{\"type\":\"error\",\"error\":\"Context engine not found\"}");
            var r1 = await first;
            Assert.False(r1.Ok);
            Assert.Equal(PlaifulErrorCode.Server, r1.Error.Code);
            Assert.Equal(ThespisErrors.ServerError, r1.Error.ServerCode);
            Assert.Equal("Context engine not found", r1.Error.Message);
            Assert.Equal(2, rig.Lines.Count);
            Assert.Equal("orin", (string)rig.Lines[1]["personaId"]);
            rig.Frame("{\"type\":\"chunk\",\"text\":\"Two back\"}");
            rig.Complete("Two back.");
            Assert.Equal("Two back.", (await second).Value.Text);
            Assert.Equal("Two back", (await second).Value.StreamedText);
        }

        [Fact]
        public async Task A_line_waits_for_the_handshake_and_fails_when_the_socket_isnt_connected()
        {
            var rig = new ChatRig();
            var early = rig.Chat.Say("vale", "Hello?");
            Assert.True(early.IsDone);
            Assert.Equal(ThespisErrors.NotConnected, (await early).Error.ServerCode);
            Assert.Equal(PlaifulErrorCode.Network, (await early).Error.Code);

            var connect = rig.Live.Session.ConnectAsync();
            var waiting = rig.Chat.Say("vale", "Hello?");
            Assert.False(waiting.IsDone);
            Assert.Empty(rig.Lines);
            rig.Socket.Receive(LiveRig.AuthSuccess());
            await connect;
            Assert.Single(rig.Lines);
            rig.Complete();
            Assert.True((await waiting).Ok);
        }

        [Fact]
        public async Task A_queued_line_cancelled_is_never_sent_and_one_in_flight_drains_before_the_next()
        {
            var rig = new ChatRig();
            await rig.Live.Connect();
            var first = rig.Chat.Say("vale", "One");
            using (var cts = new CancellationTokenSource())
            {
                var second = rig.Chat.Say("vale", "Two", null, cts.Token);
                var third = rig.Chat.Say("vale", "Three");
                cts.Cancel();
                Assert.Equal(PlaifulErrorCode.Cancelled, (await second).Error.Code);
                Assert.Equal(ThespisTurnState.Cancelled, second.State);

                first.Cancel();
                Assert.Equal(PlaifulErrorCode.Cancelled, (await first).Error.Code);
                Assert.Single(rig.Lines); // the first line's reply may still come: the next waits for it
                rig.Frame("{\"type\":\"chunk\",\"text\":\"late\"}");
                Assert.Equal(string.Empty, first.Text);
                rig.Complete("late reply");
                Assert.Equal(2, rig.Lines.Count);
                Assert.Equal("Three", (string)rig.Lines[1]["message"]);
                rig.Complete("Three back.");
                Assert.Equal("Three back.", (await third).Value.Text);
            }
        }

        [Fact]
        public async Task A_reply_that_doesnt_come_times_out_and_the_next_line_goes_after_the_drain()
        {
            var rig = new ChatRig(o =>
            {
                o.TurnTimeout = TimeSpan.FromSeconds(90);
                o.DrainTimeout = TimeSpan.FromSeconds(30);
            });
            await rig.Live.Connect();
            var first = rig.Chat.Say("vale", "One");
            var second = rig.Chat.Say("vale", "Two");
            rig.Live.Timer.Advance(TimeSpan.FromSeconds(89));
            Assert.False(first.IsDone);
            rig.Live.Timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(PlaifulErrorCode.Timeout, (await first).Error.Code);
            Assert.Single(rig.Lines);
            rig.Live.Timer.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(2, rig.Lines.Count);
            rig.Complete();
            Assert.True((await second).Ok);
        }

        [Fact]
        public async Task Auth_required_waits_for_the_fresh_handshake_sends_once_more_and_keeps_the_socket()
        {
            var rig = new ChatRig();
            await rig.Live.Connect();
            var turn = rig.Chat.Say("vale", "Hello");
            rig.Frame("{\"type\":\"auth_error\",\"error\":\"auth_required\"}");
            Assert.Equal("authenticate", rig.Socket.Actions.Last());
            Assert.Equal("token-2", (string)rig.Socket.Sent.Last()["sessionToken"]);
            Assert.False(turn.IsDone);
            Assert.Single(rig.Lines);
            rig.Socket.Receive(LiveRig.AuthSuccess("conn-1"));
            Assert.Equal(2, rig.Lines.Count);
            rig.Complete("Verified now.");
            Assert.Equal("Verified now.", (await turn).Value.Text);

            // Refused again (no second refresh on this socket): the line fails, the socket stays for pushes.
            var again = rig.Chat.Say("vale", "Hello again");
            rig.Frame("{\"type\":\"auth_error\",\"error\":\"auth_required\"}");
            var r = await again;
            Assert.Equal(PlaifulErrorCode.Unauthorized, r.Error.Code);
            Assert.Equal("auth_required", r.Error.ServerCode);
            Assert.Contains("verified", r.Error.Message);
            Assert.Equal(LiveConnectionState.Connected, rig.Live.Session.State);
        }

        [Theory]
        [InlineData("engine_not_allowed", PlaifulErrorCode.Forbidden)]
        [InlineData("persona_override_not_allowed", PlaifulErrorCode.BadRequest)]
        [InlineData("situation_override_too_large", PlaifulErrorCode.BadRequest)]
        public async Task Other_chat_refusals_fail_the_line_only(string error, string code)
        {
            var rig = new ChatRig();
            await rig.Live.Connect();
            var turn = rig.Chat.Say("vale", "Hello");
            rig.Frame("{\"type\":\"auth_error\",\"error\":\"" + error + "\"}");
            var r = await turn;
            Assert.Equal(code, r.Error.Code);
            Assert.Equal(error, r.Error.ServerCode);
            Assert.Equal(LiveConnectionState.Connected, rig.Live.Session.State);
        }

        [Fact]
        public async Task A_drop_mid_reply_fails_that_line_and_the_next_goes_after_the_reconnect()
        {
            var rig = new ChatRig();
            await rig.Live.Connect();
            var first = rig.Chat.Say("vale", "One");
            var second = rig.Chat.Say("vale", "Two");
            rig.Frame("{\"type\":\"chunk\",\"text\":\"Hal\"}");
            rig.Socket.ServerClose("gone");
            var r = await first;
            Assert.Equal(PlaifulErrorCode.Network, r.Error.Code);
            Assert.Equal(ThespisErrors.Disconnected, r.Error.ServerCode);
            Assert.False(second.IsDone);
            rig.Live.Timer.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(2, rig.Live.Transports.Count);
            rig.Socket.Receive(LiveRig.AuthSuccess("conn-2"));
            Assert.Equal("Two", (string)rig.Lines.Single()["message"]);
            rig.Complete();
            Assert.True((await second).Ok);
        }

        [Fact]
        public async Task A_refused_or_closed_socket_fails_every_line()
        {
            var rig = new ChatRig();
            var connect = rig.Live.Session.ConnectAsync();
            var turn = rig.Chat.Say("vale", "Hello");
            rig.Socket.Receive("{\"type\":\"auth_failed\",\"error\":\"not_approved\"}");
            await connect;
            var r = await turn;
            Assert.Equal(PlaifulErrorCode.Forbidden, r.Error.Code);
            Assert.Equal("not_approved", r.Error.ServerCode);
            Assert.Equal("not_approved", (await rig.Chat.Say("vale", "Again?")).Error.ServerCode);

            var rig2 = new ChatRig();
            await rig2.Live.Connect();
            var t2 = rig2.Chat.Say("vale", "Hello");
            rig2.Live.Session.Disconnect();
            Assert.Equal(PlaifulErrorCode.Network, (await t2).Error.Code);
        }

        [Fact]
        public async Task The_games_line_cap_and_a_missing_socket_address_refuse_without_sending()
        {
            var rig = new ChatRig(o => o.MaxLinesPerSession = 1);
            await rig.Live.Connect();
            _ = rig.Chat.Say("vale", "One");
            var capped = await rig.Chat.Say("vale", "Two");
            Assert.Equal(PlaifulErrorCode.Throttled, capped.Error.Code);
            Assert.Equal(ThespisErrors.LineCap, capped.Error.ServerCode);
            rig.Chat.ResetLineCount();
            Assert.False(rig.Chat.Say("vale", "Three").IsDone);

            var none = new ThespisChat(new LiveSession(null, "game", () => new StaticTokenProvider("t", "u")));
            Assert.Equal(PlaifulErrorCode.NotConfigured, (await none.Say("vale", "Hi")).Error.Code);
            var invalid = await rig.Chat.Say("not ok", "Hi");
            Assert.Equal(ThespisErrors.InvalidRequest, invalid.Error.ServerCode);
        }

        [Fact]
        public async Task A_local_turn_runs_the_games_generator_and_sends_its_line_back()
        {
            LocalGenerateRequest seen = null;
            var rig = new ChatRig(o => o.LocalGenerator = (req, ct) =>
            {
                seen = req;
                req.Stream("Copy");
                return Task.FromResult(LocalGenerateReply.Ok("Copy that.", new[] { "Copy that.", "Copy." }, 800, 90));
            });
            await rig.Live.Connect();
            var turn = rig.Chat.Say("foreman", "Reseat the cell.", new ThespisSayOptions { LocalRelease = "foreman-turn-llamaserver-qwen3.5-4b" });
            var line = rig.Lines.Single();
            Assert.Equal("local", (string)line["generation"]);
            Assert.Equal("foreman-turn-llamaserver-qwen3.5-4b", (string)line["release"]);

            rig.Socket.Receive(new JObject
            {
                ["type"] = "localGenerate",
                ["turnId"] = "0b8f1f8e-1111-2222-3333-444455556666",
                ["release"] = "foreman-turn-llamaserver-qwen3.5-4b",
                ["request"] = new JObject { ["model"] = "foreman", ["stream"] = true, ["messages"] = new JArray(new JObject { ["role"] = "system", ["content"] = "You are..." }) },
                ["bestOf"] = new JObject { ["n"] = 4, ["prefer"] = "shortest" },
                ["kind"] = null,
                ["readings"] = new JArray(new JObject { ["value"] = "43%", ["status"] = "low" }),
            });
            Assert.Equal(4, seen.BestOf);
            Assert.Equal("shortest", (string)seen.Prefer);
            Assert.Equal("foreman", (string)seen.Request["model"]);
            Assert.Equal("43%", (string)seen.Readings[0]["value"]);
            Assert.Equal("Copy", turn.Text);
            var result = rig.Socket.Sent.Last();
            Assert.Equal("localGenerateResult", (string)result["action"]);
            Assert.Equal("0b8f1f8e-1111-2222-3333-444455556666", (string)result["turnId"]);
            Assert.Equal("Copy that.", (string)result["text"]);
            Assert.Equal(800, (long)result["totalMs"]);

            rig.Frame("{\"type\":\"complete\",\"fullResponse\":\"Copy that.\",\"local\":{\"turnId\":\"0b8f1f8e-1111-2222-3333-444455556666\",\"release\":\"foreman-turn-llamaserver-qwen3.5-4b\"},\"thespisState\":{\"tension\":20}}");
            var reply = await turn;
            Assert.True(reply.Value.IsLocal);
            Assert.Equal("foreman-turn-llamaserver-qwen3.5-4b", reply.Value.LocalRelease);
            Assert.Equal(20, reply.Value.State.Tension);
        }

        [Fact]
        public async Task A_local_turn_the_machine_cant_write_goes_again_for_the_server()
        {
            var rig = new ChatRig(o => o.LocalGenerator = (req, ct) => Task.FromResult(LocalGenerateReply.Fail("no_model")));
            await rig.Live.Connect();
            var turn = rig.Chat.Say("foreman", "Status?", new ThespisSayOptions { LocalRelease = "foreman-turn-llamaserver-qwen3.5-4b" });
            rig.Frame("{\"type\":\"localGenerate\",\"turnId\":\"t-1\",\"request\":{},\"bestOf\":{\"n\":1,\"prefer\":\"shortest\"}}");
            Assert.Equal("no_model", (string)rig.Socket.Sent.Last()["failed"]);
            rig.Frame("{\"type\":\"localDeclined\",\"turnId\":\"t-1\",\"reason\":\"no_model\"}");
            Assert.Equal(2, rig.Lines.Count);
            Assert.Null(rig.Lines[1]["generation"]);
            Assert.Null(rig.Lines[1]["release"]);
            rig.Complete("Server line.");
            var reply = await turn;
            Assert.Equal("Server line.", reply.Value.Text);
            Assert.False(reply.Value.IsLocal);

            var noFallback = new ChatRig(o =>
            {
                o.LocalGenerator = (req, ct) => Task.FromResult(LocalGenerateReply.Fail("too_slow"));
                o.LocalFallbackToServer = false;
            });
            await noFallback.Live.Connect();
            var t2 = noFallback.Chat.Say("foreman", "Status?", new ThespisSayOptions { LocalRelease = "foreman-turn-llamaserver-qwen3.5-4b" });
            noFallback.Frame("{\"type\":\"localGenerate\",\"turnId\":\"t-2\",\"request\":{}}");
            noFallback.Frame("{\"type\":\"localDeclined\",\"turnId\":\"t-2\",\"reason\":\"too_slow\"}");
            Assert.Equal(ThespisErrors.LocalDeclined, (await t2).Error.ServerCode);

            var none = new ChatRig();
            await none.Live.Connect();
            Assert.Equal(PlaifulErrorCode.NotConfigured, (await none.Chat.Say("foreman", "Hi", new ThespisSayOptions { LocalRelease = "foreman-turn-llamaserver-qwen3.5-4b" })).Error.Code);
        }

        [Fact]
        public async Task A_local_turn_given_up_drops_the_parked_turn_instead_of_storing_its_line()
        {
            var gate = new TaskCompletionSource<LocalGenerateReply>();
            CancellationToken seen = default;
            var rig = new ChatRig(o => o.LocalGenerator = (req, ct) =>
            {
                seen = ct;
                return gate.Task;
            });
            await rig.Live.Connect();
            var turn = rig.Chat.Say("foreman", "Status?", new ThespisSayOptions { LocalRelease = "foreman-turn-llamaserver-qwen3.5-4b" });
            var next = rig.Chat.Say("foreman", "Next");
            rig.Frame("{\"type\":\"localGenerate\",\"turnId\":\"t-9\",\"request\":{}}");
            turn.Cancel();
            Assert.True(seen.IsCancellationRequested);
            gate.SetResult(LocalGenerateReply.Ok("Too late."));
            var result = rig.Socket.Sent.Last();
            Assert.Equal("cancelled", (string)result["failed"]);
            Assert.Null(result["text"]);
            rig.Frame("{\"type\":\"localDeclined\",\"turnId\":\"t-9\",\"reason\":\"cancelled\"}");
            Assert.Equal("Next", (string)rig.Lines.Last()["message"]);
            rig.Complete();
            Assert.True((await next).Ok);
        }

        [Fact]
        public async Task Disposing_cancels_what_isnt_finished()
        {
            var rig = new ChatRig();
            await rig.Live.Connect();
            var turn = rig.Chat.Say("vale", "One");
            rig.Chat.Dispose();
            Assert.Equal(PlaifulErrorCode.Cancelled, (await turn).Error.Code);
            Assert.Throws<ObjectDisposedException>(() => rig.Chat.Say("vale", "Two"));
        }
    }

    public class ThespisRestClientTests
    {
        [Fact]
        public async Task Reset_posts_the_ids_with_the_players_token_and_reads_the_counts()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"type\":\"threads_reset\",\"personas\":2,\"deleted\":14}"));
            var client = new ThespisRestClient(FakeHttp.Client(http), "https://api.example.com/dev/");
            var r = await client.ResetMemoryAsync(new[] { "vale", "orin", "vale" });
            Assert.True(r.Ok, r.ToString());
            Assert.Equal(2, r.Value.Personas);
            Assert.Equal(14, r.Value.Deleted);
            var req = http.Requests.Single();
            Assert.Equal("POST", req.Method);
            Assert.Equal("https://api.example.com/dev/game/thespis/reset-threads", req.Url);
            Assert.Equal("Bearer tok", req.Headers["Authorization"]);
            Assert.Equal("{\"personaIds\":[\"vale\",\"orin\"]}", Encoding.UTF8.GetString(req.Body));
        }

        [Fact]
        public async Task Reset_errors_keep_the_servers_codes_and_a_bad_id_or_no_gateway_sends_nothing()
        {
            var http = new FakeHttp(FakeHttp.Json(404, "{\"error\":\"thespis_not_provisioned\"}"), FakeHttp.Json(503, "{\"error\":\"thespis_not_configured\"}"), FakeHttp.Json(503, "{\"error\":\"thespis_not_configured\"}"), FakeHttp.Json(503, "{\"error\":\"thespis_not_configured\"}"));
            var client = new ThespisRestClient(FakeHttp.Client(http), "https://api.example.com");
            var r = await client.ResetMemoryAsync(new[] { "vale" });
            Assert.Equal(PlaifulErrorCode.NotFound, r.Error.Code);
            Assert.Equal(ThespisErrors.NotProvisioned, r.Error.ServerCode);
            var r2 = await client.ResetMemoryAsync(new[] { "vale" });
            Assert.Equal(PlaifulErrorCode.Server, r2.Error.Code);
            Assert.Equal(ThespisErrors.NotConfigured, r2.Error.ServerCode);
            Assert.Equal(4, http.Requests.Count); // a reset is safe to repeat: 503 retried twice

            var none = new FakeHttp();
            Assert.Equal(PlaifulErrorCode.NotConfigured, (await new ThespisRestClient(FakeHttp.Client(none), null).ResetMemoryAsync(new[] { "vale" })).Error.Code);
            Assert.Equal(ThespisErrors.InvalidRequest, (await new ThespisRestClient(FakeHttp.Client(none), "https://x").ResetMemoryAsync(new[] { "bad id" })).Error.ServerCode);
            Assert.Empty(none.Requests);
        }
    }
}
