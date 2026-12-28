using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.Session</c>. Every one is optional.</summary>
    public sealed class SessionClientOptions
    {
        /// <summary>
        /// Claim the lease (no takeover) at <c>Plaiful.StartAsync</c> when a player is signed in, and after each sign-in.
        /// Default false: call <see cref="SessionClient.ClaimAsync"/> after sign-in, before entering the game. Either way,
        /// <see cref="SessionClient.OnClaimed"/> and <see cref="SessionClient.LastClaim"/> carry the result.
        /// </summary>
        public bool AutoClaim { get; set; }

        /// <summary>Give the lease back when the app quits and when <c>Plaiful.Shutdown</c> runs. Default true.</summary>
        public bool ReleaseOnQuit { get; set; } = true;

        /// <summary>Sent with each claim. Defaults to <c>Application.version</c>.</summary>
        public string ClientVersion { get; set; }

        /// <summary>
        /// This install's id (tests, or a game that keeps its own). Defaults to a random id made once and kept in
        /// <c>PlayerPrefs</c> (the device's own storage, never a synced save; never the hardware id).
        /// </summary>
        public Func<string> DeviceId { get; set; }
    }

    /// <summary>
    /// <c>Plaiful.Session</c>: one device at a time. Claim the player's session lease after sign-in, before entering
    /// the game; the SDK heartbeats it at the server's interval (following changes) and tells you when it's gone:
    /// <see cref="OnSuperseded"/> (another device took over: stop writing, save what's local, show a message and leave
    /// the game) or <see cref="OnLost"/> (it couldn't be claimed back). A claim refused with
    /// <see cref="SessionErrors.IsAlreadyActive"/> means the player is on another device
    /// (<see cref="SessionErrors.LastSeenSeconds"/>): offer "Play here", which claims with takeover;
    /// <see cref="SessionErrors.IsTakeoverRateLimited"/> says when to try again (<see cref="SessionErrors.RetryAfterSeconds"/>).
    /// The lease is given back on quit, on <c>Plaiful.Shutdown</c> and before <c>Plaiful.Auth.SignOutAsync</c>. A
    /// heartbeat with no answer never ends the game. Every call completes, and every event is raised, on the main thread.
    /// </summary>
    /// <example>
    /// <code>
    /// var claim = await Plaiful.Session.ClaimAsync();
    /// if (!claim.Ok &amp;&amp; SessionErrors.IsAlreadyActive(claim.Error))
    ///     ShowPlayingElsewhere(SessionErrors.LastSeenSeconds(claim.Error), playHere: () => Plaiful.Session.ClaimAsync(takeover: true));
    /// Plaiful.Session.OnSuperseded += error => LeaveGame("You're playing on another device.");
    /// </code>
    /// </example>
    public sealed class SessionClient : IDisposable
    {
        private readonly SessionClientOptions _options;
        private bool _disposed;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="settings">The environment's settings (<c>apiBaseUrl</c>, <c>productId</c>).</param>
        /// <param name="uid">The signed-in uid.</param>
        /// <param name="options">Optional settings.</param>
        public SessionClient(ApiClient api, EnvironmentConfig settings, Func<string> uid, SessionClientOptions options = null)
        {
            settings = settings ?? new EnvironmentConfig();
            _options = options ?? new SessionClientOptions();
            var product = string.IsNullOrEmpty(settings.productId) ? "default" : settings.productId;
            Keeper = new SessionKeeper(new SessionRestClient(api, settings.apiBaseUrl), _options.DeviceId ?? (() => KeptDeviceId(product)), uid, new SessionKeeperOptions
            {
                ClientVersion = _options.ClientVersion ?? Application.version,
                Delay = MainThreadDispatcher.Delay,
                Resume = async () => await MainThreadDispatcher.SwitchToMainThread(),
            });
            Keeper.Claimed += r => OnClaimed?.Invoke(r);
            Keeper.Superseded += e => OnSuperseded?.Invoke(e);
            Keeper.Lost += e => OnLost?.Invoke(e);
        }

        /// <summary>A claim finished (yours, the automatic one, or a claim-back after the server lost the lease), with its result.</summary>
        public event Action<PlaifulResult<SessionLease>> OnClaimed;

        /// <summary>Another device took over this player (<c>session_superseded</c>). Stop writing, save what's local, show a message and leave the game.</summary>
        public event Action<PlaifulError> OnSuperseded;

        /// <summary>The lease was gone and couldn't be claimed back (the error says why: another device holds it, rate limited, not provisioned).</summary>
        public event Action<PlaifulError> OnLost;

        /// <summary>The lease and heartbeat underneath.</summary>
        public SessionKeeper Keeper { get; }

        /// <summary>The settings this client was made with.</summary>
        public SessionClientOptions Options => _options;

        /// <summary>Where the lease is.</summary>
        public SessionState State => Keeper.State;

        /// <summary>True while this device holds the lease.</summary>
        public bool IsActive => Keeper.IsActive;

        /// <summary>The lease held, or null.</summary>
        public SessionLease Lease => Keeper.Lease;

        /// <summary>The interval the heartbeat follows now.</summary>
        public TimeSpan HeartbeatInterval => Keeper.HeartbeatInterval;

        /// <summary>The last claim's result, or null before one.</summary>
        public PlaifulResult<SessionLease> LastClaim => Keeper.LastClaim;

        /// <summary>
        /// <c>POST /game/session/claim</c> for the signed-in player, then the heartbeat. <paramref name="takeover"/>: only
        /// after the player chose "Play here". Failures: <see cref="SessionErrors.IsAlreadyActive"/>,
        /// <see cref="SessionErrors.IsTakeoverRateLimited"/>, <see cref="SessionErrors.IsNotProvisioned"/>, or the network.
        /// </summary>
        public async Task<PlaifulResult<SessionLease>> ClaimAsync(bool takeover = false, CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            if (_disposed) return PlaifulResult<SessionLease>.Failure(PlaifulError.NotConfigured("Plaiful.Session was shut down."));
            var r = await Keeper.ClaimAsync(takeover, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary><c>POST /game/session/release</c>: gives the lease back and stops the heartbeat (on quit and sign-out; the SDK does both).</summary>
        public async Task<PlaifulResult<bool>> ReleaseAsync(CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Keeper.ReleaseAsync(cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary><c>GET /game/session</c>: the player's lease as the server has it (active, how long ago the holder was seen, whether it's this install).</summary>
        public async Task<PlaifulResult<SessionStatus>> StatusAsync(CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Keeper.StatusAsync(cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>The signed-in player changed: a lease held for another player is dropped on this device. <c>Plaiful</c> calls it.</summary>
        public void OnUserChanged(string uid)
        {
            Keeper.OnUserChanged(uid);
        }

        /// <summary>A player signed in: claims the lease when <see cref="SessionClientOptions.AutoClaim"/> is on. <c>Plaiful</c> calls it.</summary>
        public void OnSignedIn(string uid)
        {
            if (_disposed || !_options.AutoClaim || string.IsNullOrEmpty(uid) || (Keeper.IsActive && Keeper.LeaseUid == uid)) return;
            _ = ClaimAsync();
        }

        /// <summary>Gives the lease back without waiting (quit, shutdown), when <see cref="SessionClientOptions.ReleaseOnQuit"/> is on.</summary>
        public void ReleaseInBackground()
        {
            if (!_options.ReleaseOnQuit || Keeper.Lease == null) return;
            _ = Keeper.ReleaseAsync();
        }

        /// <summary>Gives the lease back (in the background, when <see cref="SessionClientOptions.ReleaseOnQuit"/> is on) and stops the heartbeat.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseInBackground();
            Keeper.Dispose();
        }

        private static string KeptDeviceId(string product)
        {
            var key = "PlaifulSdk.SessionDeviceId." + product;
            return SessionDeviceIds.GetOrCreate(() => PlayerPrefs.GetString(key, null), id =>
            {
                PlayerPrefs.SetString(key, id);
                PlayerPrefs.Save();
            });
        }
    }
}
