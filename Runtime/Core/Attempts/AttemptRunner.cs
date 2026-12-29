using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Settings for an <see cref="AttemptOutbox"/>.</summary>
    public sealed class AttemptOutboxOptions
    {
        /// <summary>The most finishes kept (for every player); queueing past it is refused. Default 200.</summary>
        public int MaxItems { get; set; } = 200;

        /// <summary>The wait after the first send that may pass (offline, a timeout, <c>429</c>, <c>5xx</c>); doubled after each. Default 5 s.</summary>
        public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>The longest wait between tries. Default 5 minutes.</summary>
        public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

        /// <summary>How long a finish the server called too fast waits before it's sent again (at least until the attempt's <c>FinishAfter</c>). Default 2 s.</summary>
        public TimeSpan TooFastDelay { get; set; } = TimeSpan.FromSeconds(2);

        /// <summary>The clock (Unix milliseconds). Defaults to the player state's clock.</summary>
        public Func<long> NowMs { get; set; }
    }

    /// <summary>What one <see cref="AttemptOutbox.FlushAsync"/> did.</summary>
    public sealed class AttemptFlushResult
    {
        internal AttemptFlushResult(int sent, int dropped, int remaining, PlaifulError stoppedBy, IReadOnlyDictionary<string, AttemptResult> results, IReadOnlyDictionary<string, PlaifulError> droppedItems)
        {
            Sent = sent;
            Dropped = dropped;
            Remaining = remaining;
            StoppedBy = stoppedBy;
            Results = results;
            DroppedItems = droppedItems;
        }

        /// <summary>Finishes the server took.</summary>
        public int Sent { get; }

        /// <summary>Finishes the server refused for good (expired, unknown).</summary>
        public int Dropped { get; }

        /// <summary>Finishes still kept (for this player or another; some may not be due yet).</summary>
        public int Remaining { get; }

        /// <summary>Why the flush stopped early (offline, signed out, not provisioned), or null.</summary>
        public PlaifulError StoppedBy { get; }

        /// <summary>Each finish taken, by attempt id.</summary>
        public IReadOnlyDictionary<string, AttemptResult> Results { get; }

        /// <summary>Why each dropped finish was refused, by attempt id.</summary>
        public IReadOnlyDictionary<string, PlaifulError> DroppedItems { get; }
    }

    /// <summary>
    /// Attempt finishes kept on the device until the server takes them, across restarts: a minigame won offline, or a
    /// finish whose answer was lost, is paid later. Safe to send again: the server pays an attempt once and replays
    /// its result. A finish isn't sent before its attempt's <see cref="Attempt.FinishAfter"/>. A failure that may pass
    /// keeps everything and backs off; a refusal of the finish itself (<c>410 attempt_expired</c>,
    /// <c>404 unknown_attempt</c>…) drops it. Kept per player and only sent for that player.
    /// </summary>
    /// <remarks>Not thread-safe: use it from one thread (the Unity layer uses the main thread).</remarks>
    public sealed class AttemptOutbox
    {
        private readonly PlayerStateStore _store;
        private readonly IKeptJsonStore _keep;
        private readonly Func<string> _uid;
        private readonly AttemptOutboxOptions _options;
        private readonly List<AttemptOutboxItem> _items;
        private readonly HashSet<string> _inFlight = new HashSet<string>(StringComparer.Ordinal);
        private Task<AttemptFlushResult> _flushing;
        private int _failures;

        /// <summary>Creates the outbox and loads what was kept.</summary>
        public AttemptOutbox(PlayerStateStore store, IKeptJsonStore keep, Func<string> uid, AttemptOutboxOptions options = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _keep = keep ?? new MemoryKeptJsonStore();
            _uid = uid ?? (() => null);
            _options = options ?? new AttemptOutboxOptions();
            _items = _keep.Load().Select(AttemptOutboxItem.FromJson).Where(i => i != null).ToList();
        }

        /// <summary>A kept finish was taken (paid or failed); its result was applied.</summary>
        public event Action<AttemptOutboxItem, AttemptResult> Finished;

        /// <summary>The server refused a kept finish for good; it's removed.</summary>
        public event Action<AttemptOutboxItem, PlaifulError> Dropped;

        /// <summary>Every finish kept, oldest first.</summary>
        public IReadOnlyList<AttemptOutboxItem> Items => _items.ToList();

        /// <summary>How many finishes are kept (for every player).</summary>
        public int Count => _items.Count;

        /// <summary>The last failure that kept everything, or null after a send went through.</summary>
        public PlaifulError LastError { get; private set; }

        /// <summary>When the outbox should try again after <see cref="LastError"/> (Unix milliseconds); 0 when it may send now.</summary>
        public long RetryAtMs { get; private set; }

        /// <summary>True while the outbox is waiting out a failure.</summary>
        public bool IsBackingOff => RetryAtMs > Now();

        /// <summary>How many finishes are kept for <paramref name="uid"/>.</summary>
        public int CountFor(string uid)
        {
            return _items.Count(i => i.Uid == uid);
        }

        /// <summary>True when a finish of <paramref name="attemptId"/> is kept.</summary>
        public bool Contains(string attemptId)
        {
            return _items.Any(i => i.AttemptId == attemptId);
        }

        /// <summary>When the next kept finish of <paramref name="uid"/> becomes due (Unix milliseconds), or null when none waits; at or before now when one is due.</summary>
        public long? NextDueMs(string uid)
        {
            var mine = _items.Where(i => i.Uid == uid && !_inFlight.Contains(i.AttemptId)).ToList();
            if (mine.Count == 0) return null;
            return Math.Max(mine.Min(i => i.NotBeforeMs), RetryAtMs);
        }

        /// <summary>Keeps a finish of <paramref name="attempt"/> for the signed-in player (replacing one kept for it); <see cref="FlushAsync"/> sends it once it's due.</summary>
        public PlaifulResult<AttemptOutboxItem> Queue(Attempt attempt, bool success)
        {
            if (attempt == null) throw new ArgumentNullException(nameof(attempt));
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<AttemptOutboxItem>.Failure(PlayerStateErrors.NotSignedIn("an attempt"));
            var had = _items.FirstOrDefault(i => i.AttemptId == attempt.Id);
            if (had == null && _items.Count >= _options.MaxItems)
            {
                return PlaifulResult<AttemptOutboxItem>.Failure(new PlaifulError(PlaifulErrorCode.Throttled, 0, PlayerStateErrors.OutboxFull, "The attempt outbox holds " + _options.MaxItems + " finishes: flush it before queueing more."));
            }

            var item = had ?? new AttemptOutboxItem { AttemptId = attempt.Id, CreatedMs = Now() };
            item.Uid = uid;
            item.Kind = attempt.Kind;
            item.TargetId = attempt.TargetId;
            item.Success = success;
            item.NotBeforeMs = success ? attempt.FinishAfter.ToUnixTimeMilliseconds() : 0;
            item.ExpiresMs = attempt.ExpiresAt?.ToUnixTimeMilliseconds() ?? 0;
            if (had == null) _items.Add(item);
            Save();
            return PlaifulResult<AttemptOutboxItem>.Success(item, 0);
        }

        /// <summary>Removes the kept finish of <paramref name="attemptId"/>. True when there was one.</summary>
        public bool Remove(string attemptId)
        {
            var removed = _items.RemoveAll(i => i.AttemptId == attemptId) > 0;
            if (removed) Save();
            return removed;
        }

        /// <summary>Removes every finish (for every player).</summary>
        public void Clear()
        {
            _items.Clear();
            Save();
        }

        /// <summary>
        /// Sends the signed-in player's due finishes now, oldest first, whatever <see cref="RetryAtMs"/> says. One flush
        /// at a time: a call while one runs returns that one.
        /// </summary>
        public Task<AttemptFlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (_flushing != null && !_flushing.IsCompleted) return _flushing;
            _flushing = Flush(cancellationToken);
            return _flushing;
        }

        internal enum Outcome
        {
            Sent,
            Kept,
            Later,
            Dropped,
        }

        /// <summary>Sends one kept finish now.</summary>
        internal async Task<(Outcome Outcome, AttemptResult Result, PlaifulError Error)> SendAsync(string attemptId, CancellationToken cancellationToken)
        {
            var item = _items.FirstOrDefault(i => i.AttemptId == attemptId);
            if (item == null) return (Outcome.Dropped, null, new PlaifulError(PlaifulErrorCode.NotFound, 0, PlayerStateErrors.UnknownAttempt, "No finish of " + attemptId + " is kept."));
            if (!_inFlight.Add(attemptId)) return (Outcome.Kept, null, null);
            try
            {
                var r = await _store.Rest.FinishAttemptAsync(item.AttemptId, item.Success, cancellationToken);
                var local = DateTimeOffset.FromUnixTimeMilliseconds(Now());
                await _store.Resume();
                if (r.Ok)
                {
                    _items.Remove(item);
                    Save();
                    _failures = 0;
                    LastError = null;
                    RetryAtMs = 0;
                    _store.Apply(r.Value, PlayerStateChangeReason.Attempt);
                    var result = new AttemptResult(item.AttemptId, r.Value as JObject, local, false);
                    Raise(Finished, item, result);
                    return (Outcome.Sent, result, null);
                }

                var error = r.Error;
                item.Attempts++;
                item.LastError = error.ToString();
                if (PlayerStateErrors.IsTooFast(error))
                {
                    item.NotBeforeMs = Math.Max(Now() + (long)_options.TooFastDelay.TotalMilliseconds, item.NotBeforeMs);
                    Save();
                    return (Outcome.Later, null, error);
                }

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
                    return (Outcome.Kept, null, error);
                }

                _items.Remove(item);
                Save();
                if (PlayerStateErrors.IsAlreadyClaimed(error)) PlaifulLog.Info("A kept attempt finish was already paid (" + item.Kind + " " + item.TargetId + ": " + error + "); it's done.");
                else PlaifulLog.Warning("The server refused a kept attempt finish (" + item.Kind + " " + item.TargetId + ": " + error + "); it's dropped.");
                Raise(Dropped, item, error);
                return (Outcome.Dropped, null, error);
            }
            finally
            {
                _inFlight.Remove(attemptId);
            }
        }

        private async Task<AttemptFlushResult> Flush(CancellationToken cancellationToken)
        {
            var results = new Dictionary<string, AttemptResult>();
            var dropped = new Dictionary<string, PlaifulError>();
            PlaifulError stopped = null;
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return new AttemptFlushResult(0, 0, _items.Count, PlayerStateErrors.NotSignedIn("an attempt"), results, dropped);
            var tried = new HashSet<string>(StringComparer.Ordinal);
            while (stopped == null)
            {
                var now = Now();
                var next = _items.FirstOrDefault(i => i.Uid == uid && i.NotBeforeMs <= now && !tried.Contains(i.AttemptId) && !_inFlight.Contains(i.AttemptId));
                if (next == null) break;
                tried.Add(next.AttemptId);
                var (outcome, result, error) = await SendAsync(next.AttemptId, cancellationToken);
                if (outcome == Outcome.Sent) results[next.AttemptId] = result;
                else if (outcome == Outcome.Dropped) dropped[next.AttemptId] = error;
                else if (outcome == Outcome.Kept && error != null) stopped = error;
            }

            return new AttemptFlushResult(results.Count, dropped.Count, _items.Count, stopped, results, dropped);
        }

        /// <summary>True for a failure that isn't about the finish: keep everything and stop.</summary>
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
                    PlaifulLog.Error("An attempt outbox handler threw: " + e);
                }
            }
        }
    }

    /// <summary>Settings for an <see cref="AttemptRunner"/>.</summary>
    public sealed class AttemptRunnerOptions
    {
        /// <summary>Added to an attempt's <see cref="Attempt.FinishAfter"/>, so a finish sent at that moment isn't early. Default 100 ms.</summary>
        public TimeSpan FinishMargin { get; set; } = TimeSpan.FromMilliseconds(100);

        /// <summary>The timer for <see cref="AttemptRunner.FinishWhenAllowedAsync"/>. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>; the Unity layer uses its dispatcher.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }
    }

    /// <summary>
    /// Rewards from play on the device, the server's way (decision 4): <see cref="StartAsync"/> before the minigame (the
    /// server checks the target exists, isn't on cooldown and the player meets its requirements, rolls the reward and
    /// keeps it), then <see cref="FinishAsync"/> or <see cref="FinishWhenAllowedAsync"/> with won or lost (the server
    /// pays only what it rolled, once, and refuses a finish faster than the minigame's minimum time). Finishes are kept
    /// on the device (<see cref="AttemptOutbox"/>) until the server takes them.
    /// </summary>
    public sealed class AttemptRunner
    {
        private readonly PlayerStateStore _store;
        private readonly Func<string> _uid;
        private readonly AttemptRunnerOptions _options;

        /// <summary>Creates the runner.</summary>
        public AttemptRunner(PlayerStateStore store, AttemptOutbox outbox, Func<string> uid, AttemptRunnerOptions options = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            Outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
            _uid = uid ?? (() => null);
            _options = options ?? new AttemptRunnerOptions();
        }

        /// <summary>The kept finishes.</summary>
        public AttemptOutbox Outbox { get; }

        /// <summary>
        /// <c>POST /game/attempts/start</c>: an attempt at <paramref name="targetId"/>, with its finish time and expiry on
        /// the device's clock. A target with an open attempt answers that one (<see cref="Attempt.Reused"/>), with the same
        /// roll. Refusals: <c>on_cooldown</c> (<see cref="PlayerStateErrors.CooldownUntil"/>), <c>requirements_not_met</c>,
        /// <c>unknown_target</c>, <c>backstop_reached</c>. Starting needs the server: it never starts offline.
        /// </summary>
        public async Task<PlaifulResult<Attempt>> StartAsync(string kind, string targetId, CancellationToken cancellationToken = default)
        {
            if (!PlayerStateRestClient.IsActionId(kind)) return PlaifulResult<Attempt>.Failure(PlayerStateErrors.InvalidRequestError("kind is one of the game's attempt kinds (lower case letters, digits and _ . -)."));
            if (!_store.Rest.IsConfigured) return PlaifulResult<Attempt>.Failure(PlayerStateErrors.Missing());
            if (string.IsNullOrEmpty(_uid())) return PlaifulResult<Attempt>.Failure(PlayerStateErrors.NotSignedIn("an attempt"));
            var r = await _store.Rest.StartAttemptAsync(kind, targetId, PlayerStateRestClient.NewRequestId("at_"), cancellationToken);
            var local = _store.Clock.LocalNow;
            await _store.Resume();
            if (!r.Ok) return r.AsFailure<Attempt>();
            var o = r.Value as JObject;
            var attempt = o == null ? null : Attempt.Read(kind, targetId, o, local, _options.FinishMargin);
            if (attempt == null) return PlaifulResult<Attempt>.Failure(PlaifulError.InvalidResponse(r.Status, "The attempt reply has no attempt_id."));
            _store.Clock.Observe(PlayerStateJson.Time(o["server_time"]));
            return PlaifulResult<Attempt>.Success(attempt, r.Status);
        }

        /// <summary>
        /// <c>POST /game/attempts/finish</c>: won (<paramref name="success"/>) or lost. A win before
        /// <see cref="Attempt.FinishAfter"/> fails here with <c>too_fast</c>, nothing sent (use
        /// <see cref="FinishWhenAllowedAsync"/>). The finish is kept on the device first: with no answer the result is
        /// <c>Ok</c> with <see cref="AttemptResult.Queued"/> and it's sent later. A refusal of the finish itself
        /// (<c>attempt_expired</c>, <c>unknown_attempt</c>) fails.
        /// </summary>
        public async Task<PlaifulResult<AttemptResult>> FinishAsync(Attempt attempt, bool success, CancellationToken cancellationToken = default)
        {
            if (attempt == null) throw new ArgumentNullException(nameof(attempt));
            var now = _store.Clock.LocalNow;
            if (success && !attempt.CanFinish(now))
            {
                var details = new JObject { ["error"] = PlayerStateErrors.TooFast, ["finish_after"] = attempt.FinishAfter.ToString("o") };
                return PlaifulResult<AttemptResult>.Failure(new PlaifulError(PlaifulErrorCode.Conflict, 0, PlayerStateErrors.TooFast,
                    "The attempt can be finished in " + Math.Ceiling(attempt.Remaining(now).TotalSeconds) + " s: use FinishWhenAllowedAsync to wait.", details));
            }

            var queued = Outbox.Queue(attempt, success);
            if (!queued.Ok) return queued.AsFailure<AttemptResult>();
            return await Send(attempt.Id, cancellationToken);
        }

        /// <summary>
        /// Keeps the finish on the device now (so it's sent even if the game closes), waits until
        /// <see cref="Attempt.FinishAfter"/>, then sends it as <see cref="FinishAsync"/> does. Cancelling while it waits
        /// drops the kept finish.
        /// </summary>
        public async Task<PlaifulResult<AttemptResult>> FinishWhenAllowedAsync(Attempt attempt, bool success, CancellationToken cancellationToken = default)
        {
            if (attempt == null) throw new ArgumentNullException(nameof(attempt));
            var queued = Outbox.Queue(attempt, success);
            if (!queued.Ok) return queued.AsFailure<AttemptResult>();
            var wait = success ? attempt.Remaining(_store.Clock.LocalNow) : TimeSpan.Zero;
            if (wait > TimeSpan.Zero)
            {
                try
                {
                    if (_options.Delay != null) await _options.Delay(wait, cancellationToken);
                    else await Task.Delay(wait, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    Outbox.Remove(attempt.Id);
                    return PlaifulResult<AttemptResult>.Failure(PlaifulError.Cancelled());
                }

                await _store.Resume();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                Outbox.Remove(attempt.Id);
                return PlaifulResult<AttemptResult>.Failure(PlaifulError.Cancelled());
            }

            if (!Outbox.Contains(attempt.Id)) return PlaifulResult<AttemptResult>.Failure(new PlaifulError(PlaifulErrorCode.Cancelled, 0, null, "The kept finish was removed while it waited."));
            return await Send(attempt.Id, cancellationToken);
        }

        private async Task<PlaifulResult<AttemptResult>> Send(string attemptId, CancellationToken cancellationToken)
        {
            var (outcome, result, error) = await Outbox.SendAsync(attemptId, cancellationToken);
            switch (outcome)
            {
                case AttemptOutbox.Outcome.Sent:
                    return PlaifulResult<AttemptResult>.Success(result, 200);
                case AttemptOutbox.Outcome.Dropped:
                    return PlaifulResult<AttemptResult>.Failure(error);
                default:
                    return PlaifulResult<AttemptResult>.Success(AttemptResult.QueuedFor(attemptId), error?.Status ?? 0);
            }
        }
    }
}
