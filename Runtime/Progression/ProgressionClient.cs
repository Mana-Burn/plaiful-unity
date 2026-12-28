using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.Progression</c>. Every one is optional.</summary>
    public sealed class ProgressionClientOptions
    {
        /// <summary>Where kept commits live. Defaults to a file in <c>{persistentDataPath}/Plaiful/Progression</c>.</summary>
        public IKeptJsonStore OutboxStore { get; set; }

        /// <summary>The most commits the outbox keeps. Default 500.</summary>
        public int MaxOutboxItems { get; set; } = 500;

        /// <summary>Send kept commits by themselves: after <see cref="FlushDelay"/>, after sign-in, on focus, and after a failure's backoff. Default true.</summary>
        public bool AutoFlush { get; set; } = true;

        /// <summary>How long a commit from <see cref="ProgressionClient.QueueCommit(IEnumerable{ProgressionEvent})"/> waits before it's sent. Default 1 s.</summary>
        public TimeSpan FlushDelay { get; set; } = TimeSpan.FromSeconds(1);
    }

    /// <summary>
    /// <c>Plaiful.Progression</c>: the player's tracks (level, and any the game declares: a craft, each rune), XP and
    /// levels on the server's curve, and commits of play that pay once per claim. <see cref="LoadAsync"/> reads every
    /// track and curve; <see cref="Track(string)"/> and <see cref="Curve"/> read them on the device (the bundle carries
    /// them too); <see cref="CommitAsync"/> sends events now and <see cref="QueueCommit(IEnumerable{ProgressionEvent})"/>
    /// keeps them on the device until they can go (claims make a late send safe). <see cref="LeveledUp"/> says when a
    /// track's level goes up, from any answer. Every call completes, and every event is raised, on the main thread.
    /// </summary>
    /// <example>
    /// <code>
    /// Plaiful.Progression.LeveledUp += up => ShowLevelUp(up.TrackId, up.To);
    /// var r = await Plaiful.Progression.CommitAsync(new[] { new ProgressionEvent("quest", new Dictionary&lt;string, object&gt; { ["quest_id"] = questId }) });
    /// Plaiful.Progression.QueueCommit(new ProgressionEvent("combat", new Dictionary&lt;string, object&gt; { ["serve_id"] = serveId, ["won"] = true }));
    /// var player = Plaiful.Progression.Track("player");                 // Xp, Level, NextLevelXp, Points
    /// </code>
    /// </example>
    public sealed class ProgressionClient : IDisposable
    {
        private readonly ProgressionClientOptions _options;
        private readonly Func<string> _uid;
        private readonly PlayerStateStore _store;
        private CancellationTokenSource _timer;
        private bool _disposed;

        /// <summary>Creates the client.</summary>
        /// <param name="store">The player's state (its progression, routes and clock).</param>
        /// <param name="uid">The signed-in uid (commits are kept per player).</param>
        /// <param name="options">Optional settings.</param>
        public ProgressionClient(PlayerStateStore store, Func<string> uid, ProgressionClientOptions options = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _options = options ?? new ProgressionClientOptions();
            _uid = uid ?? (() => null);
            Outbox = new ProgressionOutbox(store, _options.OutboxStore ?? new MemoryKeptJsonStore(), _uid, new ProgressionOutboxOptions { MaxItems = _options.MaxOutboxItems });
            Runner = new ProgressionRunner(store, Outbox, _uid);
            store.Progression.LeveledUp += up => Main(() => Raise(LeveledUp, up));
            store.Progression.Changed += snapshot => Main(() => Raise(Changed, snapshot));
            Outbox.Committed += (item, result) => Raise(QueuedCommitSent, item, result);
            Outbox.Dropped += (item, error) => Raise(QueuedCommitDropped, item, error);
            Application.focusChanged += OnFocusChanged;
        }

        /// <summary>A track went up a level (from a commit, an action, an attempt or a read).</summary>
        public event Action<ProgressionLevelUp> LeveledUp;

        /// <summary>Tracks or curves changed.</summary>
        public event Action<ProgressionSnapshot> Changed;

        /// <summary>A kept commit was taken by the server (its result applied), whether sent now or later.</summary>
        public event Action<ProgressionOutboxItem, ProgressionCommitResult> QueuedCommitSent;

        /// <summary>The server refused a kept commit for good; it's removed.</summary>
        public event Action<ProgressionOutboxItem, PlaifulError> QueuedCommitDropped;

        /// <summary>The runner underneath.</summary>
        public ProgressionRunner Runner { get; }

        /// <summary>The kept commits.</summary>
        public ProgressionOutbox Outbox { get; }

        /// <summary>The progression on the device.</summary>
        public ProgressionStore Store => _store.Progression;

        /// <summary>Every track, by id.</summary>
        public IReadOnlyDictionary<string, ProgressionTrack> Tracks => _store.Progression.Tracks;

        /// <summary>A track (<c>player</c>), or null.</summary>
        public ProgressionTrack Track(string id)
        {
            return _store.Progression.Track(id);
        }

        /// <summary>A per-key track (<c>rune</c>, <c>fire</c>), or null.</summary>
        public ProgressionTrack Track(string id, string key)
        {
            return _store.Progression.Track(id, key);
        }

        /// <summary>A track's curve (for display: XP per level, the cap), or null.</summary>
        public ProgressionCurve Curve(string id)
        {
            return _store.Progression.Curve(id);
        }

        /// <summary><c>GET /game/progression</c>: every track and curve; the device's copy (with its error) when the server can't be reached.</summary>
        public async Task<PlaifulResult<ProgressionSnapshot>> LoadAsync(CancellationToken cancellationToken = default)
        {
            var r = await Runner.LoadAsync(cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>
        /// <c>POST /game/progression/commit</c> now. Each event is applied or refused on its own. With no answer the
        /// result is <c>Ok</c> and <see cref="ProgressionCommitResult.Queued"/>: it's sent later, with the same request id.
        /// </summary>
        public async Task<PlaifulResult<ProgressionCommitResult>> CommitAsync(IEnumerable<ProgressionEvent> events, CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Runner.CommitAsync(events, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            if (r.Ok && r.Value.Queued) FlushSoon(null);
            return r;
        }

        /// <summary>Keeps a commit on the device and sends it shortly (fire and forget). Returns its request id. Call it from the main thread.</summary>
        /// <exception cref="InvalidOperationException">Called off the main thread.</exception>
        public PlaifulResult<string> QueueCommit(IEnumerable<ProgressionEvent> events)
        {
            if (!MainThreadDispatcher.IsMainThread) throw new InvalidOperationException("Call Plaiful.Progression.QueueCommit from the main thread (or await CommitAsync from anywhere).");
            var r = Runner.QueueCommit(events);
            if (r.Ok) FlushSoon(null);
            return r;
        }

        /// <summary>Keeps a commit on the device and sends it shortly. Call it from the main thread.</summary>
        public PlaifulResult<string> QueueCommit(params ProgressionEvent[] events)
        {
            return QueueCommit((IEnumerable<ProgressionEvent>)events);
        }

        /// <summary>Sends the signed-in player's kept commits now.</summary>
        public async Task<ProgressionFlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Outbox.FlushAsync(cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>The signed-in player changed: send the new player's kept commits. <c>Plaiful</c> calls it.</summary>
        public void OnUserChanged(string uid)
        {
            if (!string.IsNullOrEmpty(uid)) FlushSoon(TimeSpan.Zero);
        }

        /// <summary>Sends kept commits in the background after <paramref name="delay"/> (null: <see cref="ProgressionClientOptions.FlushDelay"/>, or what's left of a failure's backoff).</summary>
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
            var backoff = TimeSpan.FromMilliseconds(Math.Max(0, Outbox.RetryAtMs - _store.Clock.LocalNow.ToUnixTimeMilliseconds()));
            if (backoff > wait) wait = backoff;
            if (_timer != null)
            {
                if (delay == null) return; // one is already waiting
                _timer.Cancel();
            }

            _timer = new CancellationTokenSource();
            _ = Later(wait, _timer);
        }

        /// <summary>Stops the background sends and the focus hook. Kept commits stay on disk.</summary>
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
                if (r.StoppedBy != null && r.StoppedBy.Code != PlaifulErrorCode.Unauthorized && r.StoppedBy.Code != PlaifulErrorCode.Cancelled) FlushSoon();
            }
            catch (Exception e)
            {
                PlaifulLog.Error("Progression outbox flush failed: " + e);
            }
        }

        private void OnFocusChanged(bool focused)
        {
            FlushSoon(focused ? TimeSpan.FromSeconds(1) : TimeSpan.Zero);
        }

        private static void Main(Action action)
        {
            if (MainThreadDispatcher.IsMainThread) action();
            else MainThreadDispatcher.Post(action);
        }

        private static void Raise<T>(Action<T> handler, T arg)
        {
            if (handler == null) return;
            foreach (Action<T> h in handler.GetInvocationList())
            {
                try
                {
                    h(arg);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("A progression handler threw: " + e);
                }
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
                    PlaifulLog.Error("A progression handler threw: " + e);
                }
            }
        }
    }
}
