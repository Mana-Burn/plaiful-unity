using System;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>Settings for a <see cref="SessionKeeper"/>.</summary>
    public sealed class SessionKeeperOptions
    {
        /// <summary>The game's version, sent with each claim, or null.</summary>
        public string ClientVersion { get; set; }

        /// <summary>On <c>404 session_not_found</c> (the lease was released or cleared), claim it back without a takeover. Default true.</summary>
        public bool ReclaimWhenNotFound { get; set; } = true;

        /// <summary>Waits between heartbeats. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>; the Unity layer uses the main thread's.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }

        /// <summary>Awaited after each request, to continue on the keeper's thread (the Unity layer: the main thread). Null: none.</summary>
        public Func<Task> Resume { get; set; }

        /// <summary>The clock (<see cref="SessionKeeper.LastHeartbeatAt"/>). Defaults to <see cref="DateTimeOffset.UtcNow"/>.</summary>
        public Func<DateTimeOffset> Clock { get; set; }
    }

    /// <summary>
    /// One device at a time: claims the player's session lease, heartbeats it at the server's interval (following each
    /// heartbeat's new interval), and says when it's gone. <c>409 session_superseded</c> raises <see cref="Superseded"/>
    /// (another device took over: stop writing, leave the game). <c>404 session_not_found</c> claims it back (no
    /// takeover); when that's refused, <see cref="Lost"/>. A heartbeat that gets no answer, or any other failure, keeps
    /// the lease and tries again at the next interval: a tunnel never ends a game. Each loop belongs to the lease that
    /// started it, so a refusal naming a replaced lease is ignored. Lifted from Mana Burn's <c>SessionLeaseService</c>.
    /// </summary>
    /// <remarks>Not thread-safe: use it from one thread (the Unity layer uses the main thread).</remarks>
    public sealed class SessionKeeper : IDisposable
    {
        private readonly Func<string> _deviceIdSource;
        private readonly Func<string> _uid;
        private readonly SessionKeeperOptions _options;
        private string _deviceId;
        private CancellationTokenSource _loop;
        private Task<PlaifulResult<SessionLease>> _claiming;
        private bool _claimingTakeover;
        private int _epoch;

        /// <summary>Creates the keeper (no lease yet).</summary>
        /// <param name="rest">The session routes.</param>
        /// <param name="deviceId">This install's id, read at the first claim (<see cref="SessionDeviceIds.GetOrCreate"/>).</param>
        /// <param name="uid">The signed-in uid (a lease is the player's: it's dropped when the player changes).</param>
        /// <param name="options">Optional settings.</param>
        public SessionKeeper(SessionRestClient rest, Func<string> deviceId, Func<string> uid, SessionKeeperOptions options = null)
        {
            Rest = rest ?? throw new ArgumentNullException(nameof(rest));
            _deviceIdSource = deviceId ?? throw new ArgumentNullException(nameof(deviceId));
            _uid = uid ?? (() => null);
            _options = options ?? new SessionKeeperOptions();
        }

        /// <summary>A claim finished (yours, or the keeper's own after <c>session_not_found</c>), with its result.</summary>
        public event Action<PlaifulResult<SessionLease>> Claimed;

        /// <summary>Another device took the lease (<c>409 session_superseded</c>). Stop writing, save what's local, and leave the game.</summary>
        public event Action<PlaifulError> Superseded;

        /// <summary>The lease was gone and the keeper couldn't claim it back (the reason: another device, rate limited, not provisioned...).</summary>
        public event Action<PlaifulError> Lost;

        /// <summary>The REST client underneath.</summary>
        public SessionRestClient Rest { get; }

        /// <summary>Where the lease is.</summary>
        public SessionState State { get; private set; } = SessionState.None;

        /// <summary>True while this device holds the lease.</summary>
        public bool IsActive => State == SessionState.Active;

        /// <summary>The lease held, or null.</summary>
        public SessionLease Lease { get; private set; }

        /// <summary>The lease's id, or null.</summary>
        public string SessionId => Lease?.SessionId;

        /// <summary>The player the lease is for, or null.</summary>
        public string LeaseUid { get; private set; }

        /// <summary>The interval the heartbeat follows now (the claim's, then each heartbeat's).</summary>
        public TimeSpan HeartbeatInterval { get; private set; } = SessionLease.DefaultHeartbeatInterval;

        /// <summary>When the last heartbeat went through, or null.</summary>
        public DateTimeOffset? LastHeartbeatAt { get; private set; }

        /// <summary>The last heartbeat's failure (kept through: offline, <c>5xx</c>...), or null after one went through.</summary>
        public PlaifulError LastHeartbeatError { get; private set; }

        /// <summary>The last claim's result, or null before one.</summary>
        public PlaifulResult<SessionLease> LastClaim { get; private set; }

        /// <summary>
        /// Claims the lease for the signed-in player and starts the heartbeat. Call it after sign-in, before entering the
        /// game; claim with <paramref name="takeover"/> only after the player chose to play here. A claim while one runs
        /// with the same <paramref name="takeover"/> returns that one.
        /// </summary>
        public Task<PlaifulResult<SessionLease>> ClaimAsync(bool takeover = false, CancellationToken cancellationToken = default)
        {
            if (_claiming != null && !_claiming.IsCompleted && _claimingTakeover == takeover) return _claiming;
            _claimingTakeover = takeover;
            _claiming = Claim(takeover, cancellationToken);
            return _claiming;
        }

        /// <summary>Sends one heartbeat now (the loop sends them by itself) and handles its answer as the loop would.</summary>
        public async Task<PlaifulResult<SessionHeartbeat>> HeartbeatAsync(CancellationToken cancellationToken = default)
        {
            if (Lease == null) return PlaifulResult<SessionHeartbeat>.Failure(new PlaifulError(PlaifulErrorCode.NotFound, 0, SessionErrors.NotFound, "No lease on this device: claim first."));
            return await Beat(_epoch, cancellationToken);
        }

        /// <summary>
        /// Gives the lease back (on quit and sign-out) so the next device doesn't wait out the stale window, and stops the
        /// heartbeat. The lease is dropped on this device first, whatever the server answers (a failed release ages out).
        /// </summary>
        public async Task<PlaifulResult<bool>> ReleaseAsync(CancellationToken cancellationToken = default)
        {
            var id = SessionId;
            ClearLocal();
            if (string.IsNullOrEmpty(id)) return PlaifulResult<bool>.Success(true, 0);
            var r = await Rest.ReleaseAsync(id, cancellationToken);
            if (_options.Resume != null) await _options.Resume();
            if (!r.Ok) PlaifulLog.Info("The session lease wasn't released (" + r.Error + "); it ages out on the server.");
            return r;
        }

        /// <summary>The player's lease as the server has it (whether this install holds it, how long ago the holder was seen).</summary>
        public async Task<PlaifulResult<SessionStatus>> StatusAsync(CancellationToken cancellationToken = default)
        {
            var r = await Rest.StatusAsync(DeviceId(), cancellationToken);
            if (_options.Resume != null) await _options.Resume();
            return r;
        }

        /// <summary>Drops the lease on this device without telling the server (it ages out), and stops the heartbeat.</summary>
        public void ClearLocal()
        {
            Retire();
            Lease = null;
            LeaseUid = null;
            LastHeartbeatError = null;
            State = SessionState.None;
        }

        /// <summary>The signed-in player changed: a lease held for another player is dropped on this device (its token is gone; it ages out).</summary>
        public void OnUserChanged(string uid)
        {
            if (Lease == null || uid == LeaseUid) return;
            PlaifulLog.Info("The player changed: the session lease is dropped on this device.");
            ClearLocal();
        }

        /// <summary>Stops the heartbeat and drops the lease on this device (call <see cref="ReleaseAsync"/> first to give it back).</summary>
        public void Dispose()
        {
            ClearLocal();
        }

        private string DeviceId()
        {
            return _deviceId ?? (_deviceId = _deviceIdSource());
        }

        private async Task<PlaifulResult<SessionLease>> Claim(bool takeover, CancellationToken cancellationToken)
        {
            var uid = _uid();
            PlaifulResult<SessionLease> r;
            if (string.IsNullOrEmpty(uid))
            {
                r = PlaifulResult<SessionLease>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in: claim the session after sign-in."));
            }
            else
            {
                r = await Rest.ClaimAsync(DeviceId(), _options.ClientVersion, takeover, cancellationToken);
                if (_options.Resume != null) await _options.Resume();
            }

            if (r.Ok)
            {
                Retire();
                Lease = r.Value;
                LeaseUid = uid;
                HeartbeatInterval = r.Value.HeartbeatInterval;
                LastHeartbeatError = null;
                LastHeartbeatAt = Now();
                State = SessionState.Active;
                PlaifulLog.Info(takeover ? "Session lease taken over from the other device." : "Session lease claimed.");
                _loop = new CancellationTokenSource();
                _ = Loop(_epoch, _loop.Token);
            }
            else if (SessionErrors.IsAlreadyActive(r.Error))
            {
                PlaifulLog.Info("The session is active on another device (seen " + SessionErrors.LastSeenSeconds(r.Error) + " s ago).");
            }
            else if (SessionErrors.IsTakeoverRateLimited(r.Error))
            {
                PlaifulLog.Info("Session takeovers are rate limited (again in " + SessionErrors.RetryAfterSeconds(r.Error) + " s).");
            }

            LastClaim = r;
            Raise(Claimed, r);
            return r;
        }

        private async Task Loop(int epoch, CancellationToken token)
        {
            while (epoch == _epoch)
            {
                try
                {
                    await (_options.Delay != null ? _options.Delay(HeartbeatInterval, token) : Task.Delay(HeartbeatInterval, token));
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (_options.Resume != null) await _options.Resume();
                if (epoch != _epoch || token.IsCancellationRequested) return;
                try
                {
                    await Beat(epoch, token);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("The session heartbeat failed: " + e);
                }
            }
        }

        private async Task<PlaifulResult<SessionHeartbeat>> Beat(int epoch, CancellationToken token)
        {
            var id = SessionId;
            var r = await Rest.HeartbeatAsync(id, token);
            if (_options.Resume != null) await _options.Resume();

            // A claim or a release replaced the lease while the heartbeat was out: its answer is about a lease this device no longer holds.
            if (epoch != _epoch || id != SessionId) return r;
            if (r.Ok)
            {
                LastHeartbeatAt = Now();
                LastHeartbeatError = null;
                var next = r.Value.HeartbeatInterval;
                if (next.HasValue && next.Value != HeartbeatInterval)
                {
                    PlaifulLog.Info("Session heartbeat: every " + next.Value.TotalSeconds + " s from now on (was " + HeartbeatInterval.TotalSeconds + " s).");
                    HeartbeatInterval = next.Value;
                }

                return r;
            }

            LastHeartbeatError = r.Error;
            if (SessionErrors.IsSuperseded(r.Error))
            {
                PlaifulLog.Warning("Session lease superseded: another device took over this player.");
                End(SessionState.Superseded);
                Raise(Superseded, r.Error);
                return r;
            }

            if (SessionErrors.IsNotFound(r.Error))
            {
                if (!_options.ReclaimWhenNotFound)
                {
                    End(SessionState.Lost);
                    Raise(Lost, r.Error);
                    return r;
                }

                PlaifulLog.Info("Session lease not found on the server: claiming it back.");
                var again = await ClaimAsync(false, token);
                if (again.Ok || epoch != _epoch) return r;
                if (!StaysThrough(again.Error))
                {
                    End(SessionState.Lost);
                    Raise(Lost, again.Error);
                }

                return r;
            }

            if (r.Error.Code != PlaifulErrorCode.Cancelled) PlaifulLog.Info("Session heartbeat failed; keeping the lease (" + r.Error + ").");
            return r;
        }

        /// <summary>True for a failed claim-back that may pass (offline, busy, the token): keep trying at the next interval.</summary>
        private static bool StaysThrough(PlaifulError e)
        {
            return e.IsTransient || e.Code == PlaifulErrorCode.Cancelled || e.Code == PlaifulErrorCode.Unauthorized || e.Code == PlaifulErrorCode.NotConfigured || e.Code == PlaifulErrorCode.InvalidResponse;
        }

        private void End(SessionState state)
        {
            Retire();
            Lease = null;
            LeaseUid = null;
            State = state;
        }

        private void Retire()
        {
            _epoch++;
            var loop = _loop;
            _loop = null;
            if (loop == null) return;
            try
            {
                loop.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            loop.Dispose();
        }

        private DateTimeOffset Now()
        {
            return _options.Clock != null ? _options.Clock() : DateTimeOffset.UtcNow;
        }

        private static void Raise<T>(Action<T> handler, T arg)
        {
            if (handler == null) return;
            foreach (Action<T> one in handler.GetInvocationList())
            {
                try
                {
                    one(arg);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("A session handler threw: " + e);
                }
            }
        }
    }
}
