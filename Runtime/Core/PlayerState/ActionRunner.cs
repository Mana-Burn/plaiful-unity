using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>An offer an action issued (a roll the server froze, names to choose from), redeemed later by another action.</summary>
    public sealed class ActionOffer
    {
        internal ActionOffer(JObject o)
        {
            Id = JsonRead.Str(o, "id") ?? JsonRead.Str(o, "offer_id");
            Action = JsonRead.Str(o, "action");
            Payload = (o["payload"] ?? o).DeepClone();
            ExpiresAt = PlayerStateJson.Time(o["expires_at"]);
        }

        /// <summary>The offer's id (pass it as the redeeming action's <c>offer</c> input).</summary>
        public string Id { get; }

        /// <summary>The action that issued it, or null.</summary>
        public string Action { get; }

        /// <summary>What it offers (<c>{names: [...]}</c>…).</summary>
        public JToken Payload { get; }

        /// <summary>When it expires (the server's clock), or null.</summary>
        public DateTimeOffset? ExpiresAt { get; }
    }

    /// <summary>What an action did (<c>POST /game/actions/{action_id}</c>), already applied to the player's state and wallet.</summary>
    public sealed class ActionResult
    {
        internal ActionResult(string actionId, string requestId, JObject o)
        {
            ActionId = actionId;
            Raw = o ?? new JObject();
            RequestId = JsonRead.Str(Raw, "request_id") ?? requestId;
            Replayed = JsonRead.Bool(Raw, "replayed");
            var price = Raw["price"];
            var map = new Dictionary<string, long>(StringComparer.Ordinal);
            if (price is JObject po)
            {
                var kind = JsonRead.Str(po, "kind");
                var amount = JsonRead.Long(po, "amount");
                if (kind != null && amount.HasValue) map[kind] = amount.Value;
                else foreach (var kv in JsonRead.LongMap(po)) map[kv.Key] = kv.Value;
            }
            else if (price is JArray pa)
            {
                foreach (var t in pa)
                {
                    var kind = JsonRead.Str(t, "kind");
                    var amount = JsonRead.Long(t, "amount");
                    if (kind != null && amount.HasValue) map[kind] = (map.TryGetValue(kind, out var had) ? had : 0) + amount.Value;
                }
            }

            Price = map;
            var changed = new Dictionary<string, long>(StringComparer.Ordinal);
            if (Raw["changed"] is JObject c)
            {
                foreach (var p in c.Properties())
                {
                    var v = JsonRead.Long(p.Value) ?? JsonRead.Long(p.Value, "version");
                    if (v.HasValue) changed[p.Name] = v.Value;
                }
            }

            Changed = changed;
            Balances = JsonRead.LongMap(Raw["balances"]);
            Offers = (Raw["offers"] as JArray)?.OfType<JObject>().Select(x => new ActionOffer(x)).ToList() ?? (Raw["offer"] is JObject one ? new List<ActionOffer> { new ActionOffer(one) } : new List<ActionOffer>());
            var minted = new List<string>();
            var m = Raw["minted"];
            if (m is JArray ma)
            {
                foreach (var t in ma) minted.Add(t.Type == JTokenType.String ? (string)t : JsonRead.Str(t, "id"));
            }
            else if (m is JObject mo)
            {
                foreach (var p in mo.Properties()) minted.Add(p.Value.Type == JTokenType.String ? (string)p.Value : JsonRead.Str(p.Value, "id") ?? p.Name);
            }
            else if (m != null && m.Type == JTokenType.String)
            {
                minted.Add((string)m);
            }

            Minted = minted.Where(x => !string.IsNullOrEmpty(x)).ToList();
            var rewards = Raw["rewards"];
            Rewards = rewards is JArray ra
                ? ra.OfType<JObject>().Select(x => new RewardSummary(x)).ToList()
                : rewards is JObject ro ? new List<RewardSummary> { new RewardSummary(ro) } : new List<RewardSummary>();
        }

        /// <summary>The action.</summary>
        public string ActionId { get; }

        /// <summary>The request id it ran under.</summary>
        public string RequestId { get; }

        /// <summary>True when the server had run it before (a retry): the stored result, nothing changed now.</summary>
        public bool Replayed { get; }

        /// <summary>What it cost, per kind (empty when free). Set by the server from MIDAS; the client never sends a price.</summary>
        public IReadOnlyDictionary<string, long> Price { get; }

        /// <summary>The new version of each section it changed.</summary>
        public IReadOnlyDictionary<string, long> Changed { get; }

        /// <summary>The player's balances after it (empty when it neither charged nor granted).</summary>
        public IReadOnlyDictionary<string, long> Balances { get; }

        /// <summary>Offers it issued.</summary>
        public IReadOnlyList<ActionOffer> Offers { get; }

        /// <summary>The ids of records it minted.</summary>
        public IReadOnlyList<string> Minted { get; }

        /// <summary>
        /// What the server picked and paid (<c>rewards: [{xp, currencies, items}]</c>: a dungeon pickup's roll, an
        /// onboarding reward…), to show the player; empty when it picked nothing. Already in <see cref="Balances"/>,
        /// the sections and progression.
        /// </summary>
        public IReadOnlyList<RewardSummary> Rewards { get; }

        /// <summary>The server's answer.</summary>
        public JObject Raw { get; }
    }

    /// <summary>An action whose answer hasn't come yet: its request id is kept and reused, so running it again can't run it twice.</summary>
    public sealed class PendingAction
    {
        internal PendingAction(JObject o)
        {
            RequestId = JsonRead.Str(o, "request_id");
            ActionId = JsonRead.Str(o, "action");
            InputsHash = JsonRead.Str(o, "inputs_hash");
            Inputs = (JsonRead.Obj(o, "inputs") ?? new JObject()).DeepClone() as JObject;
            Uid = JsonRead.Str(o, "uid");
            CreatedMs = JsonRead.Long(o, "createdMs") ?? 0;
            Attempts = JsonRead.Int(o, "attempts");
            LastError = JsonRead.Str(o, "lastError");
        }

        /// <summary>The request id.</summary>
        public string RequestId { get; }

        /// <summary>The action.</summary>
        public string ActionId { get; }

        /// <summary>A hash of the inputs (to know a retry from a new intent).</summary>
        public string InputsHash { get; }

        /// <summary>The inputs.</summary>
        public JObject Inputs { get; }

        /// <summary>The player it ran for.</summary>
        public string Uid { get; }

        /// <summary>When it was first sent (Unix milliseconds).</summary>
        public long CreatedMs { get; }

        /// <summary>How many times it was sent.</summary>
        public int Attempts { get; }

        /// <summary>The last failure, or null.</summary>
        public string LastError { get; }
    }

    /// <summary>Settings for an <see cref="ActionRunner"/>.</summary>
    public sealed class ActionRunnerOptions
    {
        /// <summary>
        /// How long an unanswered request's id is reused by a run of the same action with the same inputs (a retry).
        /// Default 24 hours. Older entries are forgotten after 7 days.
        /// </summary>
        public TimeSpan ReuseFor { get; set; } = TimeSpan.FromHours(24);

        /// <summary>The most unanswered requests kept (oldest dropped first). Default 200.</summary>
        public int MaxPending { get; set; } = 200;

        /// <summary>The clock (Unix milliseconds). Defaults to the system clock.</summary>
        public Func<long> NowMs { get; set; }
    }

    /// <summary>
    /// Runs the game's declared actions (<c>POST /game/actions/{action_id}</c>): the server checks the player can, sets
    /// the price from MIDAS and applies every change at once, exactly once. Each run carries a request id, kept on the
    /// device until the server answers: a run that gets no answer (offline, a timeout, <c>5xx</c>, <c>busy</c>) keeps it,
    /// and running the same action with the same inputs again reuses it, so the server replays its stored result instead
    /// of charging twice. An action never runs offline and nothing is applied before the server answers; the answer's
    /// sections, records, progression and balances are applied to the <see cref="PlayerStateStore"/> (and the wallet,
    /// through <see cref="PlayerStateStore.BalancesReceived"/>).
    /// </summary>
    public sealed class ActionRunner
    {
        private const long ForgetAfterMs = 7L * 24 * 3600 * 1000;
        private readonly PlayerStateStore _store;
        private readonly IKeptJsonStore _keep;
        private readonly Func<string> _uid;
        private readonly ActionRunnerOptions _options;
        private readonly object _gate = new object();
        private readonly List<JObject> _pending;

        /// <summary>Creates the runner and loads the unanswered requests kept.</summary>
        /// <param name="store">The player's state (and its routes).</param>
        /// <param name="requests">Where unanswered request ids are kept between runs; null keeps them in memory.</param>
        /// <param name="uid">The signed-in uid.</param>
        /// <param name="options">Optional settings.</param>
        public ActionRunner(PlayerStateStore store, IKeptJsonStore requests, Func<string> uid, ActionRunnerOptions options = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _keep = requests ?? new MemoryKeptJsonStore();
            _uid = uid ?? (() => null);
            _options = options ?? new ActionRunnerOptions();
            var now = Now();
            _pending = _keep.Load().Where(p => !string.IsNullOrEmpty(JsonRead.Str(p, "request_id")) && now - (JsonRead.Long(p, "createdMs") ?? 0) < ForgetAfterMs).ToList();
        }

        /// <summary>The unanswered requests kept (for every player), oldest first.</summary>
        public IReadOnlyList<PendingAction> Pending
        {
            get
            {
                lock (_gate) return _pending.Select(p => new PendingAction(p)).ToList();
            }
        }

        /// <summary>
        /// Runs <paramref name="actionId"/> with <paramref name="inputs"/> (a <c>Dictionary&lt;string, object&gt;</c>, a
        /// <c>JObject</c> or a class; null for none). <paramref name="requestId"/>: one per intent (1 to 64 letters, digits
        /// and <c>_ . : -</c>); null reuses the kept id of an unanswered run of the same action and inputs, else makes a
        /// new one. Fails with the server's refusal (<see cref="PlayerStateErrors.KindOf"/>: <c>insufficient</c>,
        /// <c>precondition_failed</c>, <c>rate_limited</c>…) or, with no answer, <see cref="PlayerStateErrorKind.Unavailable"/>
        /// (run it again later: the kept id makes that safe). <see cref="PlayerStateErrorKind.AlreadyClaimed"/>
        /// (<see cref="PlayerStateErrors.IsAlreadyClaimed"/>) means another request was paid for this claim before: treat
        /// it as done.
        /// </summary>
        public async Task<PlaifulResult<ActionResult>> RunAsync(string actionId, object inputs = null, string requestId = null, CancellationToken cancellationToken = default)
        {
            if (!PlayerStateRestClient.IsActionId(actionId)) return Fail("action_id is lower case letters, digits and _ . - (skill.fuse).");
            if (requestId != null && !PlayerStateRestClient.IsRequestId(requestId)) return Fail("request_id: 1 to 64 letters, digits and _ . : -.");
            var body = PlayerStateJson.ToObjectInput(inputs, _store.JsonSettings, out var problem);
            if (body == null) return Fail(problem);
            if (!_store.Rest.IsConfigured) return PlaifulResult<ActionResult>.Failure(PlayerStateErrors.Missing());
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<ActionResult>.Failure(PlayerStateErrors.NotSignedIn("an action"));

            var hash = PlayerStateJson.Hash(body);
            var id = requestId ?? Reusable(uid, actionId, hash) ?? PlayerStateRestClient.NewRequestId("rq_");
            Keep(id, uid, actionId, hash, body);

            var r = await _store.Rest.PostActionAsync(actionId, body, id, cancellationToken);
            await _store.Resume();
            if (r.Ok)
            {
                Forget(id);
                _store.Apply(r.Value, PlayerStateChangeReason.Action);
                return PlaifulResult<ActionResult>.Success(new ActionResult(actionId, id, r.Value as JObject), r.Status);
            }

            if (PlayerStateErrors.MayPass(r.Error)) Failed(id, r.Error);
            else Forget(id);
            return r.AsFailure<ActionResult>();
        }

        /// <summary>Forgets an unanswered request (the next run of that action and inputs gets a new id). True when it was kept.</summary>
        public bool Forget(string requestId)
        {
            lock (_gate)
            {
                if (_pending.RemoveAll(p => JsonRead.Str(p, "request_id") == requestId) == 0) return false;
                _keep.Save(_pending);
                return true;
            }
        }

        private string Reusable(string uid, string actionId, string hash)
        {
            var now = Now();
            lock (_gate)
            {
                var p = _pending.LastOrDefault(x => JsonRead.Str(x, "uid") == uid && JsonRead.Str(x, "action") == actionId && JsonRead.Str(x, "inputs_hash") == hash &&
                                                     now - (JsonRead.Long(x, "createdMs") ?? 0) <= _options.ReuseFor.TotalMilliseconds);
                return p == null ? null : JsonRead.Str(p, "request_id");
            }
        }

        private void Keep(string id, string uid, string actionId, string hash, JObject inputs)
        {
            lock (_gate)
            {
                var had = _pending.FirstOrDefault(p => JsonRead.Str(p, "request_id") == id);
                if (had != null)
                {
                    had["attempts"] = JsonRead.Int(had, "attempts") + 1;
                }
                else
                {
                    _pending.Add(new JObject
                    {
                        ["request_id"] = id, ["action"] = actionId, ["inputs_hash"] = hash, ["inputs"] = inputs.DeepClone(), ["uid"] = uid,
                        ["createdMs"] = Now(), ["attempts"] = 1,
                    });
                    while (_pending.Count > Math.Max(1, _options.MaxPending)) _pending.RemoveAt(0);
                }

                _keep.Save(_pending);
            }
        }

        private void Failed(string id, PlaifulError error)
        {
            lock (_gate)
            {
                var had = _pending.FirstOrDefault(p => JsonRead.Str(p, "request_id") == id);
                if (had == null) return;
                had["lastError"] = error.ToString();
                _keep.Save(_pending);
            }
        }

        private long Now()
        {
            return _options.NowMs != null ? _options.NowMs() : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        private static PlaifulResult<ActionResult> Fail(string message)
        {
            return PlaifulResult<ActionResult>.Failure(PlayerStateErrors.InvalidRequestError(message));
        }
    }
}
