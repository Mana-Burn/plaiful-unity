using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.Activity</c>. Every one is optional.</summary>
    public sealed class ActivityClientOptions
    {
        /// <summary>Where kept reports live. Defaults to a file in <c>{persistentDataPath}/Plaiful/Activity</c>.</summary>
        public IActivityOutboxStore OutboxStore { get; set; }

        /// <summary>The most reports the outbox keeps; past it the oldest is dropped, with a warning. Default 1000.</summary>
        public int MaxOutboxItems { get; set; } = 1000;

        /// <summary>Send kept reports by themselves: after <see cref="FlushDelay"/>, on focus loss and regain, after sign-in, and after a failure's backoff. Default true.</summary>
        public bool AutoFlush { get; set; } = true;

        /// <summary>How long a report from <see cref="ActivityClient.Queue"/> waits for others to go with it. Default 5 s.</summary>
        public TimeSpan FlushDelay { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>Log a warning, once per type, for a type the game's activity map doesn't name. Defaults to on in development builds and the editor.</summary>
        public bool? WarnUnknownTypes { get; set; }
    }

    /// <summary>
    /// <c>Plaiful.Activity</c>: what the player did, for the Chronicle and OVID's archetype classifier, on the product's
    /// own gateway. Each report is a type (the game's own word; the game's activity declaration maps it to a category),
    /// optional details and the time it happened. Reports are kept on disk and sent in batches of up to 25: now with
    /// <see cref="ReportAsync"/>, or a few seconds later with <see cref="Queue"/>. Offline, or the server busy, they wait
    /// and go later (with backoff, on focus, after sign-in, or with the next report). A report that breaks the server's
    /// rules is refused before it's kept. Every call completes, and every event is raised, on the main thread; none
    /// throws for the network or the server.
    /// </summary>
    /// <example>
    /// <code>
    /// await Plaiful.Activity.ReportAsync("PUZZLE_SOLVED", new Dictionary&lt;string, object&gt; { ["puzzle_id"] = "p-12", ["seconds"] = 41 });
    /// Plaiful.Activity.Queue("ROOM_ENTERED");                        // fire and forget: goes with the next batch
    /// var recent = await Plaiful.Activity.RecentAsync(limit: 20);  // newest first
    /// </code>
    /// </example>
    public sealed class ActivityClient : IDisposable
    {
        private readonly ActivityClientOptions _options;
        private readonly Func<string> _uid;
        private readonly HashSet<string> _warned = new HashSet<string>(StringComparer.Ordinal);
        private readonly bool _warnUnknown;
        private CancellationTokenSource _timer;
        private bool _disposed;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="settings">The environment's settings (<c>apiBaseUrl</c>).</param>
        /// <param name="uid">The signed-in uid (the outbox keeps reports per player).</param>
        /// <param name="options">Optional settings.</param>
        public ActivityClient(ApiClient api, EnvironmentConfig settings, Func<string> uid, ActivityClientOptions options = null)
        {
            settings = settings ?? new EnvironmentConfig();
            _options = options ?? new ActivityClientOptions();
            _uid = uid ?? (() => null);
            _warnUnknown = _options.WarnUnknownTypes ?? (Debug.isDebugBuild || Application.isEditor);
            Rest = new ActivityRestClient(api, settings.apiBaseUrl);
            Outbox = new ActivityOutbox(Rest, _options.OutboxStore ?? new MemoryActivityOutboxStore(), _uid, new ActivityOutboxOptions
            {
                MaxItems = _options.MaxOutboxItems,
                Resume = async () => await MainThreadDispatcher.SwitchToMainThread(),
            });
            Outbox.Sent += (items, result) => WarnUnknown(result.UnknownTypes);
            Outbox.Dropped += (item, error) => Raise(QueuedReportDropped, item, error);
            Application.focusChanged += OnFocusChanged;
        }

        /// <summary>A kept report was dropped: the server refused it, or the outbox was full (<see cref="ActivityErrors.OutboxFull"/>).</summary>
        public event Action<ActivityOutboxItem, PlaifulError> QueuedReportDropped;

        /// <summary>The REST client underneath (its calls complete on whatever thread the network did).</summary>
        public ActivityRestClient Rest { get; }

        /// <summary>The kept reports.</summary>
        public ActivityOutbox Outbox { get; }

        /// <summary>
        /// Reports one activity and sends it now, with any kept before it. <paramref name="details"/>: a
        /// <c>Dictionary&lt;string, object&gt;</c> or a <c>JObject</c> (4 KiB, 8 levels at most). <paramref name="occurredAt"/>:
        /// when it happened (null: now). Fails only when the report is refused (<see cref="ActivityErrors.IsInvalid"/>,
        /// with <see cref="ActivityErrors.Problems"/>; nothing kept) or nobody is signed in; offline, the result is
        /// <c>Ok</c> with <see cref="ActivityReceipt.Queued"/> and the report goes later.
        /// </summary>
        public Task<PlaifulResult<ActivityReceipt>> ReportAsync(string type, object details = null, DateTimeOffset? occurredAt = null, CancellationToken cancellationToken = default)
        {
            return ReportManyAsync(new[] { new ActivityReport(type, details, occurredAt) }, cancellationToken);
        }

        /// <summary>
        /// Reports several activities and sends them now (25 a request). All or nothing: when any is refused, none is kept
        /// and <see cref="ActivityErrors.Problems"/> lists each by index.
        /// </summary>
        public async Task<PlaifulResult<ActivityReceipt>> ReportManyAsync(IEnumerable<ActivityReport> reports, CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            if (_disposed) return PlaifulResult<ActivityReceipt>.Failure(PlaifulError.NotConfigured("Plaiful.Activity was shut down."));
            var queued = Outbox.Queue(reports);
            if (!queued.Ok) return queued.AsFailure<ActivityReceipt>();
            var ids = queued.Value;
            if (Outbox.IsBackingOff)
            {
                FlushSoon();
                return PlaifulResult<ActivityReceipt>.Success(new ActivityReceipt(false, null, null, ids.Count, Outbox.LastError), 0);
            }

            var accepted = new Dictionary<string, ActivityAccepted>();
            var dropped = new Dictionary<string, PlaifulError>();
            PlaifulError stopped = null;
            for (var round = 0; round < 3; round++)
            {
                var f = await Outbox.FlushAsync(cancellationToken);
                await MainThreadDispatcher.SwitchToMainThread();
                foreach (var a in f.Accepted) accepted[a.Key] = a.Value;
                foreach (var d in f.DroppedItems) dropped[d.Key] = d.Value;
                stopped = f.StoppedBy;
                if (stopped != null || !ids.Any(Outbox.Contains)) break;
            }

            var mineDropped = ids.Where(dropped.ContainsKey).ToList();
            if (mineDropped.Count > 0) return PlaifulResult<ActivityReceipt>.Failure(dropped[mineDropped[0]]);
            var waiting = ids.Count(Outbox.Contains);
            if (waiting > 0) FlushSoon();
            var rows = ids.Where(accepted.ContainsKey).Select(id => accepted[id]).ToList();
            var unknown = rows.Where(r => r.IsUnknown && r.ActivityType != null).Select(r => r.ActivityType).Distinct().ToList();
            return PlaifulResult<ActivityReceipt>.Success(new ActivityReceipt(waiting == 0, rows, unknown, waiting, waiting > 0 ? stopped ?? Outbox.LastError : null), 0);
        }

        /// <summary>
        /// Keeps one activity on disk and sends it with the next batch (in <see cref="ActivityClientOptions.FlushDelay"/>):
        /// fire and forget. Returns the kept report's id, or why it was refused. Call it from the main thread.
        /// </summary>
        /// <exception cref="InvalidOperationException">Called off the main thread.</exception>
        public PlaifulResult<string> Queue(string type, object details = null, DateTimeOffset? occurredAt = null)
        {
            if (!MainThreadDispatcher.IsMainThread) throw new InvalidOperationException("Call Plaiful.Activity.Queue from the main thread (or await ReportAsync from anywhere).");
            var r = Outbox.Queue(new[] { new ActivityReport(type, details, occurredAt) });
            if (!r.Ok) return r.AsFailure<string>();
            FlushSoon();
            return PlaifulResult<string>.Success(r.Value[0], 0);
        }

        /// <summary>
        /// <c>GET /game/activity</c>: the player's rows, newest first, whoever wrote them (OVID's quest and encounter rows
        /// too). <paramref name="since"/>: only rows at or after it (poll with the newest <c>OccurredAt</c> you have);
        /// <paramref name="limit"/>: 1 to 100 (default 20).
        /// </summary>
        public async Task<PlaifulResult<ActivityPage>> RecentAsync(DateTimeOffset? since = null, int? limit = null, CancellationToken cancellationToken = default)
        {
            var r = await Rest.RecentAsync(since, limit, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>Sends the signed-in player's kept reports now, whatever the backoff says.</summary>
        public async Task<ActivityFlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Outbox.FlushAsync(cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>The signed-in player changed: send the new player's kept reports. <c>Plaiful</c> calls it.</summary>
        public void OnUserChanged(string uid)
        {
            if (!string.IsNullOrEmpty(uid)) FlushSoon(TimeSpan.Zero);
        }

        /// <summary>
        /// Sends kept reports in the background, when there are some for the signed-in player: after
        /// <paramref name="delay"/> (null: <see cref="ActivityClientOptions.FlushDelay"/>, or what's left of a failure's backoff).
        /// </summary>
        public void FlushSoon(TimeSpan? delay = null)
        {
            if (_disposed || !_options.AutoFlush) return;
            if (!MainThreadDispatcher.IsMainThread)
            {
                MainThreadDispatcher.Post(() => FlushSoon(delay));
                return;
            }

            var uid = _uid();
            if (string.IsNullOrEmpty(uid) || Outbox.CountFor(uid) == 0) return;
            var wait = delay ?? _options.FlushDelay;
            var backoff = TimeSpan.FromMilliseconds(Math.Max(0, Outbox.RetryAtMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            if (backoff > wait) wait = backoff;
            if (_timer != null)
            {
                if (delay == null) return; // one is already waiting
                _timer.Cancel();
            }

            _timer = new CancellationTokenSource();
            _ = Later(wait, _timer);
        }

        /// <summary>Stops the background sends and the focus hook. Kept reports stay on disk.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Application.focusChanged -= OnFocusChanged;
            _timer?.Cancel();
            _timer = null;
        }

        private async Task Later(TimeSpan wait, CancellationTokenSource timer)
        {
            try
            {
                await MainThreadDispatcher.Delay(wait, timer.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_timer == timer) _timer = null;
            if (_disposed) return;
            try
            {
                var r = await FlushAsync();
                // Try again after the backoff; signed out waits for the next sign-in.
                if (r.StoppedBy != null && r.StoppedBy.Code != PlaifulErrorCode.Unauthorized && r.StoppedBy.Code != PlaifulErrorCode.Cancelled) FlushSoon();
            }
            catch (Exception e)
            {
                PlaifulLog.Error("Activity outbox flush failed: " + e);
            }
        }

        private void OnFocusChanged(bool focused)
        {
            // Losing focus (paused): send what's kept now. Regaining it (often back online): try again.
            FlushSoon(focused ? TimeSpan.FromSeconds(1) : TimeSpan.Zero);
        }

        private void WarnUnknown(IReadOnlyList<string> types)
        {
            if (!_warnUnknown || types == null) return;
            foreach (var t in types)
            {
                if (!_warned.Add(t)) continue;
                PlaifulLog.Warning("Activity type " + t + " isn't in the game's activity map: it's stored as OTHER and the archetype classifier skips it. Add it to the activity part of the game's declaration if it should count.");
            }
        }

        private static void Raise<TA, TB>(Action<TA, TB> handler, TA a, TB b)
        {
            if (handler == null) return;
            foreach (Action<TA, TB> h in handler.GetInvocationList())
            {
                try
                {
                    h(a, b);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("An activity handler threw: " + e);
                }
            }
        }
    }
}
