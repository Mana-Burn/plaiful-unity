using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk.Tests.Conformance
{
    /// <summary>
    /// The Unity SDK's side of the conformance suite: each <c>drive</c> runs a fixture's <c>steps</c> through
    /// Plaiful.Core and reports what the client saw as JSON (an "observation"), which the fixture's <c>expect</c> must
    /// match. Another SDK runs the same fixtures with its own drivers, reporting the same observation shape.
    /// </summary>
    internal sealed class Rig
    {
        public Rig(Fixture fixture)
        {
            Fixture = fixture;
            Server = new MockServer(fixture);
            Config = fixture.Config;
            var v = fixture.Vars;
            Tokens = new StaticTokenProvider(Get(v, "idToken"), Get(v, "uid"), () => Get(v, "refreshedToken"));
            Contract = new ContractWatch(ContractWarnings.Add);
            Api = new ApiClient(Server, Tokens, new ApiClientOptions
            {
                Contract = Contract,
                Jitter = () => 0,
                Clock = () => Now,
                Delay = (d, ct) => Task.CompletedTask,
            });
        }

        public Fixture Fixture { get; }

        public MockServer Server { get; }

        public EnvironmentConfig Config { get; }

        public StaticTokenProvider Tokens { get; }

        public ApiClient Api { get; }

        /// <summary>This fixture's contract watch (not the shared one), and what it warned.</summary>
        public ContractWatch Contract { get; }

        public List<string> ContractWarnings { get; } = new List<string>();

        public ManualTimer Timer { get; } = new ManualTimer();

        public DateTimeOffset Now { get; set; } = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

        public string Uid => Get(Fixture.Vars, "uid");

        public LiveSession NewLive()
        {
            return new LiveSession(Config.prismWsUrl, Config.productId, () => Tokens, new LiveSessionOptions
            {
                TransportFactory = Server.NewSocket,
                Delay = Timer.Delay,
                Jitter = () => 0,
                ClientVersion = Get(Fixture.Vars, "clientVersion"),
            });
        }

        private static string Get(Dictionary<string, string> vars, string key)
        {
            return vars.TryGetValue(key, out var v) ? v : null;
        }
    }

    internal static class Drivers
    {
        public static async Task<JObject> RunAsync(Rig rig)
        {
            var args = rig.Fixture.Args;
            var steps = (JArray)args["steps"] ?? new JArray();
            var observed = new JArray();
            var state = new Dictionary<string, object>();
            foreach (JObject step in steps)
            {
                var op = (string)step["op"];
                observed.Add(await StepAsync(rig, op, step, state) ?? new JObject());
            }

            var o = new JObject { ["steps"] = observed };
            if (state.TryGetValue("live", out var live)) o["live"] = LiveSummary((LiveSession)live, state);
            return o;
        }

        private static async Task<JToken> StepAsync(Rig rig, string op, JObject s, Dictionary<string, object> state)
        {
            var c = rig.Config;
            switch (op)
            {
                // ── Config and assets (no server) ───────────────────────────────────────────────────────────────────
                case "config.manifest":
                {
                    var parsed = ClientConfigParser.ParseMarkdown(Fixture.ReadFile((string)s["file"]));
                    var env = PlaifulEnvironments.Parse((string)s["environment"]) ?? PlaifulEnvironment.Dev;
                    return new JObject { ["productId"] = parsed.ProductId, ["environment"] = JObject.FromObject(parsed.Resolve(env)) };
                }

                case "assets.candidates":
                    return new JObject
                    {
                        ["hasFile"] = AssetUrls.HasFile((JObject)s["record"], (string)s["variant"]),
                        ["urls"] = new JArray(AssetUrls.Candidates(c.assetCdnUrl, (JObject)s["record"], (string)s["variant"])),
                    };

                // ── Records ─────────────────────────────────────────────────────────────────────────────────────────
                case "records.list":
                {
                    var reader = new ContentReader(rig.Api, c.apiBaseUrl, new ContentReaderOptions { PageSize = (int?)s["pageSize"] ?? 500 });
                    var r = await reader.ListAsync((string)s["agent"]);
                    return Res(r, v => new JObject { ["uuids"] = new JArray(v.Select(x => (string)x["uuid"])), ["imgUrls"] = new JArray(v.Where(x => x["img_url"] != null).Select(x => x["img_url"])) });
                }

                case "records.get":
                {
                    var r = await new ContentReader(rig.Api, c.apiBaseUrl).GetAsync((string)s["agent"], (string)s["uuid"]);
                    return Res(r, v => new JObject { ["record"] = v });
                }

                // ── Player profile ──────────────────────────────────────────────────────────────────────────────────
                case "profile.loadOrCreate":
                {
                    var r = await Profile(rig).LoadOrCreateAsync();
                    return Res(r, Profile);
                }

                case "profile.save":
                {
                    var r = await Profile(rig).SaveAsync((long)s["expectedVersion"], new ProfileFields { ClientState = (JObject)s["clientState"] });
                    return Res(r, Profile);
                }

                // ── OVID ────────────────────────────────────────────────────────────────────────────────────────────
                case "ovid.narrative":
                {
                    var t = (JObject)s["temporal"];
                    var request = new NarrativeRequest
                    {
                        RequestType = (string)s["requestType"] ?? NarrativeRequestTypes.Quest,
                        TemporalContext = new TemporalContext((int)t["macro"], (int)t["meso"], (int)t["week"]),
                        Settlement = (string)s["settlement"],
                    };
                    foreach (var q in (JArray)s["active"] ?? new JArray()) request.PlayerContext.QuestLog.Active.Add((string)q);
                    foreach (var q in (JArray)s["completed"] ?? new JArray()) request.PlayerContext.QuestLog.Completed.Add((string)q);
                    var r = await Ovid(rig).GetNarrativeAsync(request);
                    return Res(r, v => new JObject
                    {
                        ["quests"] = new JArray(v.Quests.Select(q => new JObject
                        {
                            ["questId"] = q.QuestId,
                            ["entry"] = q.EntryNode?.Type,
                            ["atoms"] = new JArray(q.AtomTypes().OrderBy(x => x, StringComparer.Ordinal)),
                        })),
                        ["rejected"] = v.Rejected.Count,
                        ["encounters"] = v.Encounters.Count,
                    });
                }

                case "ovid.start":
                    return Res(await Ovid(rig).StartQuestAsync((string)s["quest"]), v => new JObject { ["questId"] = v.QuestId });

                case "ovid.stage":
                    return Res(await Ovid(rig).ReportStageAsync(new StageReport((string)s["quest"], (string)s["stage"], (int?)s["index"] ?? 0, (bool?)s["satisfied"] ?? false)), v => v);

                case "ovid.resolve":
                    return Res(await Ovid(rig).ResolveQuestAsync((string)s["quest"], (string)s["result"]), v => v);

                // ── The live socket ─────────────────────────────────────────────────────────────────────────────────
                case "live.connect":
                {
                    var live = rig.NewLive();
                    state["live"] = live;
                    var pushes = new JArray();
                    var rejected = new JArray();
                    state["pushes"] = pushes;
                    state["rejected"] = rejected;
                    live.EncounterPushed += p => pushes.Add(new JObject { ["pushId"] = p.PushId, ["questId"] = p.Encounter?.QuestId, ["entry"] = p.Encounter?.Entry });
                    live.PushRejected += p => rejected.Add(new JObject { ["pushId"] = p.PushId, ["reason"] = p.Reason });
                    var task = live.ConnectAsync();
                    rig.Server.Flush();
                    var r = await task;
                    return Res(r, v => new JObject { ["connectionId"] = v.ConnectionId });
                }

                case "live.report":
                {
                    var live = (LiveSession)state["live"];
                    var report = new GameStateReport { State = (string)s["state"] };
                    foreach (var q in (JArray)s["active"] ?? new JArray()) report.ActiveQuests.Add((string)q);
                    var sent = live.ReportState(report);
                    rig.Server.Flush();
                    return new JObject { ["sent"] = sent };
                }

                case "thespis.say":
                {
                    var live = (LiveSession)state["live"];
                    var chat = new ThespisChat(live, new ThespisChatOptions { Delay = rig.Timer.Delay });
                    var turn = chat.Say((string)s["persona"], (string)s["text"], new ThespisSayOptions { SituationId = (string)s["situation"] });
                    var chunks = new JArray();
                    var statuses = new JArray();
                    turn.Chunk += x => chunks.Add(x);
                    turn.StatusChanged += x => statuses.Add(x.Status);
                    rig.Server.Flush();
                    var r = await turn;
                    return Res(r, v => new JObject
                    {
                        ["text"] = v.Text,
                        ["chunks"] = chunks,
                        ["statuses"] = statuses,
                        ["urgency"] = v.Delta?.Urgency,
                        ["tension"] = v.State?.Tension,
                        ["taskComplete"] = v.TaskJudgment?.Complete,
                    });
                }

                case "thespis.reset":
                {
                    var r = await new ThespisRestClient(rig.Api, c.apiBaseUrl).ResetMemoryAsync(((JArray)s["personas"]).Select(x => (string)x).ToArray());
                    return Res(r, v => new JObject { ["deleted"] = v.Deleted, ["personas"] = v.Personas });
                }

                // ── Analytics ───────────────────────────────────────────────────────────────────────────────────────
                case "analytics.send":
                {
                    var n = 0;
                    var q = new AnalyticsQueue(new AnalyticsSettings
                    {
                        Url = c.analyticsIngestUrl, Key = c.analyticsIngestKey, Product = c.productId, Environment = (string)s["environment"],
                        DeviceId = (string)s["deviceId"], SessionId = (string)s["sessionId"], Platform = (string)s["platform"], AppVersion = (string)s["appVersion"],
                    }, rig.Server, new MemoryEventStore(), new AnalyticsRuntime
                    {
                        Clock = () => rig.Now,
                        Random = () => 0.5,
                        NewId = () => "e" + Interlocked.Increment(ref n),
                    });
                    var statuses = new JArray();
                    q.StatusChanged += x => statuses.Add(x.Kind.ToString());
                    q.SetUser(rig.Uid);
                    foreach (JObject e in (JArray)s["events"]) q.Track((string)e["type"], e["properties"]);
                    q.RequestFlush();
                    await q.PumpAsync();
                    return new JObject { ["statuses"] = statuses };
                }

                // ── The contract version ────────────────────────────────────────────────────────────────────────────
                case "contract":
                {
                    var last = rig.Contract.Last;
                    return new JObject
                    {
                        ["client"] = ContractVersion.Current,
                        ["server"] = last?.Server,
                        ["status"] = Snake(last?.Status ?? ContractStatus.Unknown),
                        ["deprecated"] = new JArray((last?.DeprecatedVersions ?? new List<string>()).Cast<object>().ToArray()),
                        ["warnings"] = rig.ContractWarnings.Count,
                    };
                }

                // ── Wallet ──────────────────────────────────────────────────────────────────────────────────────────
                case "wallet.get":
                    return Res(await Wallet(rig).GetAsync(), Balances);

                case "wallet.claim":
                    return Res(await Wallet(rig).ClaimAsync((string)s["quest"], (string)s["instance"]), v => new JObject
                    {
                        ["granted"] = JObject.FromObject(v.Granted),
                        ["alreadyClaimed"] = v.AlreadyClaimed,
                        ["balances"] = Balances(v.Balances),
                    });

                case "wallet.spend":
                    return Res(await Wallet(rig).SpendAsync(new WalletSpendRequest((string)s["kind"], (long)s["amount"], (string)s["reason"], (string)s["key"])), v => new JObject
                    {
                        ["spent"] = JObject.FromObject(v.Spent),
                        ["alreadyRecorded"] = v.AlreadyRecorded,
                    });

                // ── The platform's Apple and Play Games sign-in (PLAI-246) ─────────────────────────────────────────────
                case "auth.apple":
                case "auth.playGames":
                {
                    // signedOut: a first sign-in, with nobody signed in (no token goes along).
                    var api = s["signedOut"] != null && (bool)s["signedOut"]
                        ? new ApiClient(rig.Server, null, new ApiClientOptions { Contract = rig.Contract, Jitter = () => 0, Clock = () => rig.Now, Delay = (d, ct) => Task.CompletedTask })
                        : rig.Api;
                    var client = new PlatformSignInClient(api, c.apiBaseUrl);
                    var r = op == "auth.apple"
                        ? await client.ExchangeAppleAsync((string)s["identityToken"], (string)s["nonce"])
                        : await client.ExchangePlayGamesAsync((string)s["serverAuthCode"]);
                    return Res(r, v =>
                    {
                        var o = new JObject { ["uid"] = v.Uid, ["provider"] = v.Provider, ["newUser"] = v.NewUser, ["linked"] = v.Linked, ["hasCustomToken"] = v.CustomToken != null };
                        if (v.PreviousUid != null) o["previousUid"] = v.PreviousUid;
                        return o;
                    });
                }

                default:
                    throw new InvalidOperationException("The Unity SDK has no driver for the step '" + op + "'.");
            }
        }

        private static JObject LiveSummary(LiveSession live, Dictionary<string, object> state)
        {
            return new JObject
            {
                ["state"] = live.State.ToString(),
                ["authFailure"] = live.LastAuthFailure?.Error,
                ["pushes"] = (JArray)state["pushes"],
                ["rejected"] = (JArray)state["rejected"],
            };
        }

        /// <summary>A status as the fixtures write it: <c>MajorAhead</c> is <c>major_ahead</c>.</summary>
        private static string Snake(ContractStatus s)
        {
            var name = s.ToString();
            var b = new System.Text.StringBuilder();
            for (var i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i])) b.Append('_');
                b.Append(char.ToLowerInvariant(name[i]));
            }

            return b.ToString();
        }

        private static JObject Res<T>(PlaifulResult<T> r, Func<T, JToken> map)
        {
            if (!r.Ok)
            {
                return new JObject
                {
                    ["ok"] = false,
                    ["code"] = r.Error.Code,
                    ["serverCode"] = r.Error.ServerCode,
                    ["status"] = r.Error.Status,
                    ["notApproved"] = r.Error.IsNotApproved,
                };
            }

            var o = new JObject { ["ok"] = true, ["status"] = r.Status };
            if (map(r.Value) is JObject v)
            {
                foreach (var p in v.Properties()) o[p.Name] = p.Value;
            }

            return o;
        }

        private static ProfileClient Profile(Rig rig)
        {
            return new ProfileClient(rig.Api, rig.Config.apiBaseUrl, () => rig.Uid, rig.Config.productId, rig.Config.firebase?.projectId);
        }

        private static JObject Profile(PlayerProfile p)
        {
            return new JObject { ["version"] = p.ProfileVersion, ["playerId"] = p.PlayerId, ["clientState"] = p.ClientState };
        }

        private static OvidRestClient Ovid(Rig rig)
        {
            return new OvidRestClient(rig.Api, rig.Config.ovidApiUrl, rig.Config.productId, () => rig.Uid);
        }

        private static WalletRestClient Wallet(Rig rig)
        {
            return new WalletRestClient(rig.Api, rig.Config.apiBaseUrl);
        }

        private static JObject Balances(WalletBalances b)
        {
            return new JObject { ["kinds"] = new JArray(b.Kinds.Select(k => k.Id)), ["balances"] = JObject.FromObject(b.Balances) };
        }
    }
}
