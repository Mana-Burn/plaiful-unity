using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.Attempts</c>. Every one is optional.</summary>
    public sealed class AttemptsClientOptions
    {
        /// <summary>Where kept finishes live. Defaults to a file in <c>{persistentDataPath}/Plaiful/Attempts</c>.</summary>
        public IKeptJsonStore OutboxStore { get; set; }

        /// <summary>The most finishes the outbox keeps. Default 200.</summary>
        public int MaxOutboxItems { get; set; } = 200;

        /// <summary>Send kept finishes by themselves: when due, after sign-in, on focus, and after a failure's backoff. Default true.</summary>
        public bool AutoFlush { get; set; } = true;

        /// <summary>Added to an attempt's finish time so a finish sent then isn't early. Default 100 ms.</summary>
        public TimeSpan FinishMargin { get; set; } = TimeSpan.FromMilliseconds(100);
    }

    /// <summary>
    /// <c>Plaiful.Attempts</c>: rewards from play on the device (harvesting a node, picking a lock, opening a chest), the
    /// server's way. <see cref="StartAsync"/> before the minigame: the server checks the target and the player, rolls the
    /// reward and keeps it, and answers an <see cref="Attempt"/> with its finish time on the device's clock.
    /// <see cref="FinishWhenAllowedAsync"/> (or <see cref="FinishAsync"/>) with won or lost: the server pays only what it
    /// rolled, once, and the result is applied to <c>Plaiful.PlayerState</c> and <c>Plaiful.Wallet</c>. A finish is kept on
    /// the device until the server takes it, across restarts. Every call completes, and every event is raised, on the
    /// main thread.
    /// </summary>
    /// <example>
    /// <code>
    /// var a = await Plaiful.Attempts.StartAsync("harvest", node.Id);
    /// if (!a.Ok) { if (PlayerStateErrors.IsOnCooldown(a.Error)) ShowCooldown(PlayerStateErrors.CooldownUntil(a.Error)); return; }
    /// var won = await PlayMinigame(a.Value);                               // at least a.Value.MinDuration
    /// var paid = await Plaiful.Attempts.FinishWhenAllowedAsync(a.Value, won);
    /// if (paid.Ok &amp;&amp; !paid.Value.Queued) ShowLoot(paid.Value.Rewards);
    /// </code>
    /// </example>
    public sealed class AttemptsClient : IDisposable
    {
        private readonly AttemptsClientOptions _options;
        private readonly Func<string> _uid;
        private readonly PlayerStateStore _store;
        private CancellationTokenSource _timer;
        private long _timerDue;
        private bool _disposed;

        /// <summary>Creates the client.</summary>
        /// <param name="store">The player's state the results are applied to.</param>
        /// <param name="uid">The signed-in uid (finishes are kept per player).</param>
        /// <param name="options">Optional settings.</param>
        public AttemptsClient(PlayerStateStore store, Func<string> uid, AttemptsClientOptions options = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _options = options ?? new AttemptsClientOptions();
            _uid = uid ?? (() => null);
            Outbox = new AttemptOutbox(store, _options.OutboxStore ?? new MemoryKeptJsonStore(), _uid, new AttemptOutboxOptions { MaxItems = _options.MaxOutboxItems });
            Runner = new AttemptRunner(store, Outbox, _uid, new AttemptRunnerOptions { FinishMargin = _options.FinishMargin, Delay = MainThreadDispatcher.Delay });
            Outbox.Finished += (item, result) => Raise(QueuedFinishSent, item, result);
            Outbox.Dropped += (item, error) => Raise(QueuedFinishDropped, item, error);
            Application.focusChanged += OnFocusChanged;
        }

        /// <summary>A kept finish was taken by the server (its result applied), whether sent now or later.</summary>
        public event Action<AttemptOutboxItem, AttemptResult> QueuedFinishSent;

        /// <summary>The server refused a kept finish for good (expired, unknown); it's removed.</summary>
        public event Action<AttemptOutboxItem, PlaifulError> QueuedFinishDropped;

        /// <summary>The runner underneath.</summary>
        public AttemptRunner Runner { get; }

        /// <summary>The kept finishes.</summary>
        public AttemptOutbox Outbox { get; }

        /// <summary>
        /// <c>POST /game/attempts/start</c>: an attempt at <paramref name="targetId"/> (an id in the game's world data). A
        /// target with an open attempt answers it again, with the same roll. Refusals: <c>on_cooldown</c>,
        /// <c>requirements_not_met</c>, <c>unknown_target</c>, <c>backstop_reached</c>. Needs the server.
        /// </summary>
        public async Task<PlaifulResult<Attempt>> StartAsync(string kind, string targetId, CancellationToken cancellationToken = default)
        {
            var r = await Runner.StartAsync(kind, targetId, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>
        /// <c>POST /game/attempts/finish</c>, won or lost. A win before <see cref="Attempt.FinishAfter"/> fails with
        /// <c>too_fast</c> and nothing is sent. With no answer the result is <c>Ok</c> and <see cref="AttemptResult.Queued"/>:
        /// it's sent later (<see cref="QueuedFinishSent"/>).
        /// </summary>
        public async Task<PlaifulResult<AttemptResult>> FinishAsync(Attempt attempt, bool success, CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Runner.FinishAsync(attempt, success, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            if (r.Ok && r.Value.Queued) FlushSoon();
            return r;
        }

        /// <summary>
        /// Keeps the finish on the device now, waits until <see cref="Attempt.FinishAfter"/> (on the main thread's timer),
        /// then sends it. Cancelling while it waits drops the kept finish.
        /// </summary>
        public async Task<PlaifulResult<AttemptResult>> FinishWhenAllowedAsync(Attempt attempt, bool success, CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Runner.FinishWhenAllowedAsync(attempt, success, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            if (r.Ok && r.Value.Queued) FlushSoon();
            return r;
        }

        /// <summary>Sends the signed-in player's due finishes now.</summary>
        public async Task<AttemptFlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Outbox.FlushAsync(cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>The signed-in player changed: send the new player's kept finishes. <c>Plaiful</c> calls it.</summary>
        public void OnUserChanged(string uid)
        {
            if (!string.IsNullOrEmpty(uid)) FlushSoon();
        }

        /// <summary>Sends kept finishes in the background when the next one is due.</summary>
        public void FlushSoon()
        {
            if (_disposed || !_options.AutoFlush) return;
            if (!MainThreadDispatcher.IsMainThread)
            {
                MainThreadDispatcher.Post(FlushSoon);
                return;
            }

            var uid = _uid();
            if (string.IsNullOrEmpty(uid) || Outbox.CountFor(uid) == 0) return;
            var due = Outbox.NextDueMs(uid);
            if (!due.HasValue) return;
            if (_timer != null && _timerDue <= due.Value) return; // one is already waiting, as soon or sooner
            _timer?.Cancel();
            _timer = new CancellationTokenSource();
            _timerDue = due.Value;
            var wait = TimeSpan.FromMilliseconds(Math.Max(0, due.Value - _store.Clock.LocalNow.ToUnixTimeMilliseconds()));
            _ = Later(wait, _timer);
        }

        /// <summary>Stops the background sends and the focus hook. Kept finishes stay on disk.</summary>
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
                if (r.StoppedBy == null || (r.StoppedBy.Code != PlaifulErrorCode.Unauthorized && r.StoppedBy.Code != PlaifulErrorCode.Cancelled)) FlushSoon();
            }
            catch (Exception e)
            {
                PlaifulLog.Error("Attempt outbox flush failed: " + e);
            }
        }

        private void OnFocusChanged(bool focused)
        {
            if (focused) FlushSoon();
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
                    PlaifulLog.Error("An attempts handler threw: " + e);
                }
            }
        }
    }
}
