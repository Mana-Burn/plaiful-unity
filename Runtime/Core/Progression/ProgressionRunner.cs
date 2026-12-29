using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// One thing the player did that progression pays for: an event type the game declares (<c>combat</c>,
    /// <c>quest</c>, <c>dungeon</c>) and its inputs (the serve id, the quest id…). The server works out the claim,
    /// checks the evidence and prices the reward from MIDAS; the client never sends an amount.
    /// </summary>
    public sealed class ProgressionEvent
    {
        /// <summary>Creates one. <paramref name="fields"/>: a <c>Dictionary&lt;string, object&gt;</c>, a <c>JObject</c> or a class (null for none).</summary>
        public ProgressionEvent(string type, object fields = null)
        {
            Type = type;
            Fields = fields == null ? new JObject() : PlayerStateJson.FromObject(fields) as JObject ?? new JObject();
        }

        /// <summary>The event type.</summary>
        public string Type { get; }

        /// <summary>Its inputs.</summary>
        public JObject Fields { get; }

        internal JObject ToJson()
        {
            var o = (JObject)Fields.DeepClone();
            o.Remove("type");
            var json = new JObject { ["type"] = Type };
            foreach (var p in o.Properties()) json[p.Name] = p.Value;
            return json;
        }
    }

    /// <summary>What the server did with one event of a commit.</summary>
    public sealed class ProgressionEventResult
    {
        internal ProgressionEventResult(JObject o)
        {
            Index = JsonRead.Int(o, "index", -1);
            Type = JsonRead.Str(o, "type");
            Result = JsonRead.Str(o, "result");
            Reason = JsonRead.Str(o, "reason");
            ClaimId = JsonRead.Str(o, "claim_id");
            Rewards = RewardSummary.ReadOrNull(o["rewards"]) ?? new RewardSummary(new JObject());
            Raw = (JObject)o.DeepClone();
        }

        /// <summary>The event's place in the commit.</summary>
        public int Index { get; }

        /// <summary>The event type.</summary>
        public string Type { get; }

        /// <summary>The server's word (<c>paid</c>, <c>already_claimed</c>, <c>refused</c>…).</summary>
        public string Result { get; }

        /// <summary>Why it was refused, or null.</summary>
        public string Reason { get; }

        /// <summary>The claim it was paid (or already paid) under, or null.</summary>
        public string ClaimId { get; }

        /// <summary>True for <c>already_claimed</c>: paid before, so done; nothing paid now.</summary>
        public bool AlreadyClaimed => Result == PlayerStateErrors.AlreadyClaimed;

        /// <summary>What it paid.</summary>
        public RewardSummary Rewards { get; }

        /// <summary>The server's JSON.</summary>
        public JObject Raw { get; }
    }

    /// <summary>What a commit did (<c>POST /game/progression/commit</c>), already applied to the player's progression and wallet.</summary>
    public sealed class ProgressionCommitResult
    {
        internal ProgressionCommitResult(string requestId, JObject o, bool queued)
        {
            RequestId = requestId;
            Queued = queued;
            Raw = o ?? new JObject();
            Results = (Raw["results"] as JArray)?.OfType<JObject>().Select(x => new ProgressionEventResult(x)).ToList() ?? new List<ProgressionEventResult>();
            Balances = JsonRead.LongMap(Raw["balances"]);
        }

        /// <summary>The commit's request id (kept across retries, so it's applied once).</summary>
        public string RequestId { get; }

        /// <summary>True when the commit couldn't reach the server now: it's kept on the device and sent later; nothing else is set yet.</summary>
        public bool Queued { get; }

        /// <summary>Each event's result, in order.</summary>
        public IReadOnlyList<ProgressionEventResult> Results { get; }

        /// <summary>The player's balances after it (empty when nothing was granted in a currency).</summary>
        public IReadOnlyDictionary<string, long> Balances { get; }

        /// <summary>The server's answer.</summary>
        public JObject Raw { get; }
    }

    /// <summary>A commit kept on the device until the server takes it.</summary>
    public sealed class ProgressionOutboxItem
    {
        /// <summary>The commit's request id (sent with every try).</summary>
        public string RequestId { get; set; }

        /// <summary>The player it's for: it's only ever sent for that player.</summary>
        public string Uid { get; set; }

        /// <summary>The events as they will be sent.</summary>
        public JArray Events { get; set; }

        /// <summary>When it was queued (Unix milliseconds).</summary>
        public long CreatedMs { get; set; }

        /// <summary>How many times it was tried.</summary>
        public int Attempts { get; set; }

        /// <summary>The last failure, or null.</summary>
        public string LastError { get; set; }

        internal JObject ToJson()
        {
            return new JObject { ["request_id"] = RequestId, ["uid"] = Uid, ["events"] = Events, ["createdMs"] = CreatedMs, ["attempts"] = Attempts, ["lastError"] = LastError };
        }

        internal static ProgressionOutboxItem FromJson(JObject o)
        {
            var id = JsonRead.Str(o, "request_id");
            var uid = JsonRead.Str(o, "uid");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(uid) || !(o["events"] is JArray events) || events.Count == 0) return null;
            return new ProgressionOutboxItem
            {
                RequestId = id, Uid = uid, Events = events, CreatedMs = JsonRead.Long(o, "createdMs") ?? 0, Attempts = JsonRead.Int(o, "attempts"), LastError = JsonRead.Str(o, "lastError"),
            };
        }
    }

    /// <summary>Settings for a <see cref="ProgressionOutbox"/>.</summary>
    public sealed class ProgressionOutboxOptions
    {
        /// <summary>The most commits kept (for every player); queueing past it is refused. Default 500.</summary>
        public int MaxItems { get; set; } = 500;

        /// <summary>The wait after the first send that may pass; doubled after each. Default 5 s.</summary>
        public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>The longest wait between tries. Default 5 minutes.</summary>
        public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>The clock (Unix milliseconds). Defaults to the player state's clock.</summary>
        public Func<long> NowMs { get; set; }
    }

    /// <summary>What one <see cref="ProgressionOutbox.FlushAsync"/> did.</summary>
    public sealed class ProgressionFlushResult
    {
        internal ProgressionFlushResult(int sent, int dropped, int remaining, PlaifulError stoppedBy, IReadOnlyDictionary<string, ProgressionCommitResult> results)
        {
            Sent = sent;
            Dropped = dropped;
            Remaining = remaining;
            StoppedBy = stoppedBy;
            Results = results;
        }

        /// <summary>Commits the server took.</summary>
        public int Sent { get; }

        /// <summary>Commits the server refused for good.</summary>
        public int Dropped { get; }

        /// <summary>Commits still kept (for this player or another).</summary>
        public int Remaining { get; }

        /// <summary>Why the flush stopped early, or null.</summary>
        public PlaifulError StoppedBy { get; }

        /// <summary>Each commit taken, by request id.</summary>
        public IReadOnlyDictionary<string, ProgressionCommitResult> Results { get; }
    }

    /// <summary>
    /// Progression commits kept on the device until the server takes them, so play offline is paid later. Each keeps its
    /// request id, and each event names its claim, so a late or repeated send pays once. Sent oldest first, one request
    /// each. A failure that may pass keeps everything and backs off; a refusal of the commit itself (<c>400</c>,
    /// <c>409 request_reused</c>) drops it. Kept per player and only sent for that player.
    /// </summary>
    /// <remarks>Not thread-safe: use it from one thread (the Unity layer uses the main thread).</remarks>
    public sealed class ProgressionOutbox
    {
        /// <summary>The most events in one commit.</summary>
        public const int MaxEvents = 100;

        private readonly PlayerStateStore _store;
        private readonly IKeptJsonStore _keep;
        private readonly Func<string> _uid;
        private readonly ProgressionOutboxOptions _options;
        private readonly List<ProgressionOutboxItem> _items;
        private readonly HashSet<string> _inFlight = new HashSet<string>(StringComparer.Ordinal);
        private Task<ProgressionFlushResult> _flushing;
        private int _failures;

        /// <summary>Creates the outbox and loads what was kept.</summary>
        public ProgressionOutbox(PlayerStateStore store, IKeptJsonStore keep, Func<string> uid, ProgressionOutboxOptions options = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _keep = keep ?? new MemoryKeptJsonStore();
            _uid = uid ?? (() => null);
            _options = options ?? new ProgressionOutboxOptions();
            _items = _keep.Load().Select(ProgressionOutboxItem.FromJson).Where(i => i != null).ToList();
        }

        /// <summary>A kept commit was taken; its result was applied.</summary>
        public event Action<ProgressionOutboxItem, ProgressionCommitResult> Committed;

        /// <summary>The server refused a kept commit for good; it's removed.</summary>
        public event Action<ProgressionOutboxItem, PlaifulError> Dropped;

        /// <summary>Every commit kept, oldest first.</summary>
        public IReadOnlyList<ProgressionOutboxItem> Items => _items.ToList();

        /// <summary>How many commits are kept (for every player).</summary>
        public int Count => _items.Count;

        /// <summary>The last failure that kept everything, or null after a send went through.</summary>
        public PlaifulError LastError { get; private set; }

        /// <summary>When the outbox should try again after <see cref="LastError"/> (Unix milliseconds); 0 when it may send now.</summary>
        public long RetryAtMs { get; private set; }

        /// <summary>True while the outbox is waiting out a failure.</summary>
        public bool IsBackingOff => RetryAtMs > Now();

        /// <summary>How many commits are kept for <paramref name="uid"/>.</summary>
        public int CountFor(string uid)
        {
            return _items.Count(i => i.Uid == uid);
        }

        /// <summary>True when the commit is still kept.</summary>
        public bool Contains(string requestId)
        {
            return _items.Any(i => i.RequestId == requestId);
        }

        /// <summary>The events as a commit body's <c>events</c>, or why they can't be sent.</summary>
        public static PlaifulResult<JArray> Build(IEnumerable<ProgressionEvent> events)
        {
            var list = (events ?? Enumerable.Empty<ProgressionEvent>()).ToList();
            if (list.Count == 0 || list.Count > MaxEvents) return PlaifulResult<JArray>.Failure(PlayerStateErrors.InvalidRequestError("A commit has 1 to " + MaxEvents + " events."));
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] == null || !PlayerStateRestClient.IsActionId(list[i].Type))
                {
                    return PlaifulResult<JArray>.Failure(PlayerStateErrors.InvalidRequestError("events[" + i + "]: type is one of the game's event types (lower case letters, digits and _ . -)."));
                }
            }

            return PlaifulResult<JArray>.Success(new JArray(list.Select(e => (object)e.ToJson()).ToArray()), 0);
        }

        /// <summary>Keeps a commit for the signed-in player with a new request id; <see cref="FlushAsync"/> sends it.</summary>
        public PlaifulResult<ProgressionOutboxItem> Queue(IEnumerable<ProgressionEvent> events)
        {
            var built = Build(events);
            if (!built.Ok) return built.AsFailure<ProgressionOutboxItem>();
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<ProgressionOutboxItem>.Failure(PlayerStateErrors.NotSignedIn("a progression commit"));
            if (_items.Count >= _options.MaxItems)
            {
                return PlaifulResult<ProgressionOutboxItem>.Failure(new PlaifulError(PlaifulErrorCode.Throttled, 0, PlayerStateErrors.OutboxFull, "The progression outbox holds " + _options.MaxItems + " commits: flush it before queueing more."));
            }

            var item = new ProgressionOutboxItem { RequestId = PlayerStateRestClient.NewRequestId("pc_"), Uid = uid, Events = built.Value, CreatedMs = Now() };
            _items.Add(item);
            Save();
            return PlaifulResult<ProgressionOutboxItem>.Success(item, 0);
        }

        /// <summary>Removes every commit (for every player).</summary>
        public void Clear()
        {
            _items.Clear();
            Save();
        }

        /// <summary>
        /// Sends the signed-in player's kept commits now, oldest first, whatever <see cref="RetryAtMs"/> says. One flush
        /// at a time: a call while one runs returns that one.
        /// </summary>
        public Task<ProgressionFlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (_flushing != null && !_flushing.IsCompleted) return _flushing;
            _flushing = Flush(cancellationToken);
            return _flushing;
        }

        /// <summary>Sends one kept commit now. Kept: true when it stays kept (no answer).</summary>
        internal async Task<(ProgressionCommitResult Result, PlaifulError Error, bool Kept)> SendAsync(string requestId, CancellationToken cancellationToken)
        {
            var item = _items.FirstOrDefault(i => i.RequestId == requestId);
            if (item == null) return (null, new PlaifulError(PlaifulErrorCode.NotFound, 0, null, "No commit " + requestId + " is kept."), false);
            if (!_inFlight.Add(requestId)) return (null, null, true);
            try
            {
                var r = await _store.Rest.CommitProgressionAsync(item.RequestId, item.Events, cancellationToken);
                await _store.Resume();
                if (r.Ok)
                {
                    _items.Remove(item);
                    Save();
                    _failures = 0;
                    LastError = null;
                    RetryAtMs = 0;
                    _store.Apply(r.Value, PlayerStateChangeReason.Progression);
                    var result = new ProgressionCommitResult(item.RequestId, r.Value as JObject, false);
                    Raise(Committed, item, result);
                    return (result, null, false);
                }

                var error = r.Error;
                item.Attempts++;
                item.LastError = error.ToString();
                if (KeepsEverything(error))
                {
                    LastError = error;
                    if (error.Code != PlaifulErrorCode.Cancelled)
                    {
                        _failures++;
                        var ms = _options.RetryDelay.TotalMilliseconds * Math.Pow(2, Math.Min(_failures - 1, 16));
                        RetryAtMs = Now() + (long)Math.Min(ms, _options.MaxRetryDelay.TotalMilliseconds);
                    }

                    Save();
                    return (null, error, true);
                }

                _items.Remove(item);
                Save();
                if (PlayerStateErrors.IsAlreadyClaimed(error)) PlaifulLog.Info("A kept progression commit was already paid (" + error + "); it's done.");
                else PlaifulLog.Warning("The server refused a kept progression commit (" + error + "); it's dropped.");
                Raise(Dropped, item, error);
                return (null, error, false);
            }
            finally
            {
                _inFlight.Remove(requestId);
            }
        }

        private async Task<ProgressionFlushResult> Flush(CancellationToken cancellationToken)
        {
            var results = new Dictionary<string, ProgressionCommitResult>();
            var dropped = 0;
            PlaifulError stopped = null;
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return new ProgressionFlushResult(0, 0, _items.Count, PlayerStateErrors.NotSignedIn("a progression commit"), results);
            var tried = new HashSet<string>(StringComparer.Ordinal);
            while (stopped == null)
            {
                var next = _items.FirstOrDefault(i => i.Uid == uid && !tried.Contains(i.RequestId) && !_inFlight.Contains(i.RequestId));
                if (next == null) break;
                tried.Add(next.RequestId);
                var (result, error, kept) = await SendAsync(next.RequestId, cancellationToken);
                if (result != null) results[next.RequestId] = result;
                else if (kept && error != null) stopped = error;
                else if (!kept) dropped++;
            }

            return new ProgressionFlushResult(results.Count, dropped, _items.Count, stopped, results);
        }

        private static bool KeepsEverything(PlaifulError e)
        {
            if (PlayerStateErrors.MayPass(e) || e.Code == PlaifulErrorCode.Unauthorized || e.Code == PlaifulErrorCode.Forbidden ||
                e.Code == PlaifulErrorCode.NotConfigured || e.Code == PlaifulErrorCode.InvalidResponse)
            {
                return true;
            }

            var kind = PlayerStateErrors.KindOf(e);
            return kind == PlayerStateErrorKind.NotProvisioned || kind == PlayerStateErrorKind.NotDeclared;
        }

        private void Save()
        {
            _keep.Save(_items.Select(i => i.ToJson()).ToList());
        }

        private long Now()
        {
            return _options.NowMs != null ? _options.NowMs() : _store.Clock.LocalNow.ToUnixTimeMilliseconds();
        }

        private static void Raise<TA, TB>(Action<TA, TB> handler, TA a, TB b)
        {
            if (handler == null) return;
            foreach (Action<TA, TB> one in handler.GetInvocationList())
            {
                try
                {
                    one(a, b);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("A progression outbox handler threw: " + e);
                }
            }
        }
    }

    /// <summary>
    /// The player's progression (PLAI-486): tracks with XP and levels on the server's curve (MIDAS's
    /// <c>progression-curves</c>, tunable without a build), and commits of play that pay XP, currencies and items once
    /// per claim. <see cref="CommitAsync"/> sends now; <see cref="QueueCommit"/> keeps it on the device and sends it
    /// when it can. Results are applied to <see cref="ProgressionStore"/> (raising <see cref="ProgressionStore.LeveledUp"/>)
    /// and the wallet.
    /// </summary>
    public sealed class ProgressionRunner
    {
        private readonly PlayerStateStore _store;
        private readonly Func<string> _uid;

        /// <summary>Creates the runner.</summary>
        public ProgressionRunner(PlayerStateStore store, ProgressionOutbox outbox, Func<string> uid)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            Outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
            _uid = uid ?? (() => null);
        }

        /// <summary>The kept commits.</summary>
        public ProgressionOutbox Outbox { get; }

        /// <summary>The player's progression on the device.</summary>
        public ProgressionStore Store => _store.Progression;

        /// <summary>
        /// <c>GET /game/progression</c>: every track and its curve. When the server can't be reached it answers the
        /// device's copy (from the player state's bundle) with <see cref="ProgressionSnapshot.Error"/>; it fails only
        /// when there's none.
        /// </summary>
        public async Task<PlaifulResult<ProgressionSnapshot>> LoadAsync(CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(_uid())) return PlaifulResult<ProgressionSnapshot>.Failure(PlayerStateErrors.NotSignedIn("progression"));
            var r = await _store.Rest.GetProgressionAsync(cancellationToken);
            await _store.Resume();
            if (r.Ok)
            {
                _store.Clock.Observe(PlayerStateJson.Time((r.Value as JObject)?["server_time"]));
                _store.Progression.Apply(r.Value);
                return PlaifulResult<ProgressionSnapshot>.Success(_store.Progression.Snapshot(PlayerStateSource.Network), r.Status);
            }

            if (r.Error.Code != PlaifulErrorCode.Cancelled && _store.Progression.IsLoaded)
            {
                return PlaifulResult<ProgressionSnapshot>.Success(_store.Progression.Snapshot(PlayerStateSource.Cache, r.Error), r.Status);
            }

            return r.AsFailure<ProgressionSnapshot>();
        }

        /// <summary>
        /// <c>POST /game/progression/commit</c> now: the events are kept on the device first (with a request id kept
        /// across retries), then sent. With no answer the result is <c>Ok</c> with <see cref="ProgressionCommitResult.Queued"/>
        /// and the commit goes later. Each event is applied or refused on its own (<see cref="ProgressionCommitResult.Results"/>).
        /// </summary>
        public async Task<PlaifulResult<ProgressionCommitResult>> CommitAsync(IEnumerable<ProgressionEvent> events, CancellationToken cancellationToken = default)
        {
            if (!_store.Rest.IsConfigured) return PlaifulResult<ProgressionCommitResult>.Failure(PlayerStateErrors.Missing());
            var queued = Outbox.Queue(events);
            if (!queued.Ok) return queued.AsFailure<ProgressionCommitResult>();
            var id = queued.Value.RequestId;
            var (result, error, kept) = await Outbox.SendAsync(id, cancellationToken);
            if (result != null) return PlaifulResult<ProgressionCommitResult>.Success(result, 200);
            if (kept) return PlaifulResult<ProgressionCommitResult>.Success(new ProgressionCommitResult(id, null, true), error?.Status ?? 0);
            return PlaifulResult<ProgressionCommitResult>.Failure(error);
        }

        /// <summary>Keeps a commit on the device and returns its request id; the outbox sends it when it can.</summary>
        public PlaifulResult<string> QueueCommit(IEnumerable<ProgressionEvent> events)
        {
            var r = Outbox.Queue(events);
            return r.Ok ? PlaifulResult<string>.Success(r.Value.RequestId, 0) : r.AsFailure<string>();
        }
    }
}
