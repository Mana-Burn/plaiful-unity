using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Where the live socket is.</summary>
    public enum LiveConnectionState
    {
        /// <summary>Not connected, and not trying.</summary>
        Disconnected,

        /// <summary>Opening the socket.</summary>
        Connecting,

        /// <summary>Open; the handshake (<c>authenticate</c>) is waiting for its answer.</summary>
        Authenticating,

        /// <summary>Open and bound to the product and the player (<c>auth_success</c>).</summary>
        Connected,

        /// <summary>Lost; waiting to reconnect (with backoff).</summary>
        Reconnecting,

        /// <summary>The server refused the player (<c>auth_failed</c>); the SDK doesn't retry. See <see cref="LiveSession.LastAuthFailure"/>.</summary>
        Refused,
    }

    /// <summary>Settings for a <see cref="LiveSession"/>.</summary>
    public sealed class LiveSessionOptions
    {
        /// <summary>Makes a new transport for each connection. Defaults to <see cref="ClientWebSocketTransport"/>.</summary>
        public Func<ILiveTransport> TransportFactory { get; set; }

        /// <summary>
        /// Runs session work on the session's one thread (the Unity layer posts to the main thread). Transport events and
        /// awaited calls are moved there. Defaults to running inline.
        /// </summary>
        public Action<Action> Post { get; set; }

        /// <summary>Waits (heartbeat, reconnect backoff). Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }

        /// <summary>Jitter for the backoff, a number in [0, 1). Defaults to a random number.</summary>
        public Func<double> Jitter { get; set; }

        /// <summary>How often to <c>ping</c> while connected. Default 300 s (the gateway drops a socket idle for 10 minutes).</summary>
        public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(300);

        /// <summary>How long to wait for a <c>pong</c> before treating the socket as lost. Default 30 s.</summary>
        public TimeSpan PongTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>How long the handshake may wait for <c>auth_success</c> or <c>auth_failed</c>. Default 20 s.</summary>
        public TimeSpan AuthTimeout { get; set; } = TimeSpan.FromSeconds(20);

        /// <summary>The reconnect schedule. Default 1 s doubling to 30 s.</summary>
        public ReconnectBackoff Backoff { get; set; } = new ReconnectBackoff();

        /// <summary>Reconnect after the socket is lost. Default true.</summary>
        public bool Reconnect { get; set; } = true;

        /// <summary>
        /// Send <c>ackPush</c> for every readable push before raising <see cref="LiveSession.EncounterPushed"/> (the
        /// contract: acknowledge first). Default true. A game that turns it off acks with <see cref="LiveSession.AckPush(EncounterPush)"/>.
        /// </summary>
        public bool AutoAck { get; set; } = true;

        /// <summary>The game's version, sent as <c>clientVersion</c>, or null.</summary>
        public string ClientVersion { get; set; }
    }

    /// <summary>
    /// The live socket's protocol, independent of the engine: one connection per session to
    /// <c>{prismWsUrl}?playerId={uid}&amp;clientType=game</c>; <c>authenticate</c> with the product, the uid and a
    /// real Firebase ID token; one token refresh on <c>invalid_token</c> / <c>auth_token_required</c>; a stop on
    /// <c>not_approved</c> and <c>access_not_configured</c>; <c>ping</c> every 300 s; reconnect with backoff (1 s up
    /// to 30 s), then authenticate again and re-send the last <c>reportState</c>; <c>ackPush</c> before a push is
    /// handled and <c>nackPush</c> for one the SDK can't read. Lifted from Mana Burn's <c>PrismClient</c>, which sent
    /// the email and a stale token and ignored <c>auth_failed</c>.
    /// </summary>
    /// <remarks>Not thread-safe: use it from one thread (the Unity layer uses the main thread).</remarks>
    public sealed class LiveSession : IDisposable
    {
        private readonly Func<ITokenProvider> _tokens;
        private readonly LiveSessionOptions _options;
        private readonly Action<Action> _post;
        private readonly Random _random = new Random();
        private readonly HashSet<string> _delivered = new HashSet<string>(StringComparer.Ordinal);
        private ILiveTransport _transport;
        private CancellationTokenSource _connection;
        private TaskCompletionSource<PlaifulResult<LiveAuthSuccess>> _pending;
        private GameStateReport _lastReport;
        private int _epoch;
        private int _pingEpoch = -1;
        private bool _wanted;
        private bool _refreshed;
        private bool _awaitingPong;
        private bool _disposed;

        /// <summary>Creates a session (not connected).</summary>
        /// <param name="prismWsUrl">The environment's live socket address (<c>prismWsUrl</c>).</param>
        /// <param name="product">The product id from the config: sent on <c>authenticate</c> and every message.</param>
        /// <param name="tokens">The current token provider (the SDK's sign-in or the game's own).</param>
        /// <param name="options">Timing, transport and threading.</param>
        public LiveSession(string prismWsUrl, string product, Func<ITokenProvider> tokens, LiveSessionOptions options = null)
        {
            Url = ConfigValues.CleanUrl(prismWsUrl);
            Product = ConfigValues.Clean(product);
            _tokens = tokens ?? (() => null);
            _options = options ?? new LiveSessionOptions();
            _post = _options.Post ?? (a => a());
            Router = new LiveMessageRouter();
            Router.AuthSucceeded += OnAuthSucceeded;
            Router.AuthFailed += OnAuthFailed;
            Router.Pong += () => _awaitingPong = false;
            Router.EncounterPushed += OnEncounterPushed;
            Router.PushRejected += OnPushRejected;
        }

        /// <summary>The state changed (on the session's thread).</summary>
        public event Action<LiveConnectionState> StateChanged;

        /// <summary>The handshake succeeded (the first time and after every reconnect).</summary>
        public event Action<LiveAuthSuccess> Connected;

        /// <summary>The socket closed or was lost (with the reason). Reconnecting follows unless the session was stopped or refused.</summary>
        public event Action<string> Disconnected;

        /// <summary>The server refused the handshake (after the one token refresh), or refused one later message (<c>auth_error</c>).</summary>
        public event Action<LiveAuthFailure> AuthFailed;

        /// <summary>A new interstitial encounter (already acknowledged when <see cref="LiveSessionOptions.AutoAck"/> is on).</summary>
        public event Action<EncounterPush> EncounterPushed;

        /// <summary>A push the SDK couldn't read; it was answered with <c>nackPush</c>.</summary>
        public event Action<PushRejection> PushRejected;

        /// <summary>The router: every frame's own event (quest, world and archetype updates, errors, chat frames).</summary>
        public LiveMessageRouter Router { get; }

        /// <summary>The live socket address, or null when the environment has none.</summary>
        public string Url { get; }

        /// <summary>The product the socket is bound to.</summary>
        public string Product { get; }

        /// <summary>Where the socket is.</summary>
        public LiveConnectionState State { get; private set; } = LiveConnectionState.Disconnected;

        /// <summary>True when connected and authenticated.</summary>
        public bool IsConnected => State == LiveConnectionState.Connected;

        /// <summary>The uid the socket was opened for (the token provider's at connect time), or null.</summary>
        public string PlayerId { get; private set; }

        /// <summary>The server's id for the current connection, or null.</summary>
        public string ConnectionId { get; private set; }

        /// <summary>The server's last refusal, or null.</summary>
        public LiveAuthFailure LastAuthFailure { get; private set; }

        /// <summary>The last connection error (network, timeout, refusal), or null.</summary>
        public PlaifulError LastError { get; private set; }

        /// <summary>
        /// True while the session is sending a refreshed token on the same socket after a token problem (until the next
        /// <c>auth_success</c> or refusal). THESPIS waits for it before sending a refused line again.
        /// </summary>
        public bool IsReauthenticating { get; private set; }

        /// <summary>The last state report (re-sent after every reconnect), or null.</summary>
        public GameStateReport LastReport => _lastReport?.Clone();

        /// <summary>
        /// Connects and authenticates. Completes with <c>auth_success</c>; or fails with <c>not_configured</c> (no
        /// socket address, product or signed-in player), <c>forbidden</c> / <c>unauthorized</c> (the server refused the
        /// player: see <see cref="LastAuthFailure"/>), or <c>network</c> / <c>timeout</c> for the first attempt (the
        /// session keeps reconnecting in the background; <see cref="Connected"/> says when it's in).
        /// </summary>
        public Task<PlaifulResult<LiveAuthSuccess>> ConnectAsync()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LiveSession));
            if (State == LiveConnectionState.Connected) return Task.FromResult(PlaifulResult<LiveAuthSuccess>.Success(new LiveAuthSuccess(new JObject { ["type"] = LiveMessageTypes.AuthSuccess, ["connectionId"] = ConnectionId }), 0));
            if (_pending != null) return _pending.Task;
            if (Url == null) return Fail(PlaifulError.NotConfigured("No prismWsUrl for this environment: the live socket isn't deployed there, or the config needs writing (Window > Plaiful)."));
            if (Product == null) return Fail(PlaifulError.NotConfigured("No productId in the config: the live socket binds to the product."));
            if (_tokens() == null) return Fail(PlaifulError.NotConfigured("No token provider is set: sign a player in before connecting the live socket."));
            _wanted = true;
            _options.Backoff.Reset();
            _pending = new TaskCompletionSource<PlaifulResult<LiveAuthSuccess>>();
            var task = _pending.Task;
            if (State == LiveConnectionState.Reconnecting || State == LiveConnectionState.Connecting || State == LiveConnectionState.Authenticating) return task;
            _ = OpenAsync();
            return task;
        }

        /// <summary>Closes the socket and stops reconnecting. <see cref="ConnectAsync"/> may be called again.</summary>
        public void Disconnect()
        {
            _wanted = false;
            _epoch++;
            var was = State;
            DropTransport();
            Complete(PlaifulResult<LiveAuthSuccess>.Failure(PlaifulError.Cancelled()));
            SetState(LiveConnectionState.Disconnected);
            if (was == LiveConnectionState.Connected) Raise(Disconnected, "disconnected by the game");
        }

        /// <summary>
        /// Drops the connection and connects again now (with a fresh token and the provider's current uid): use it when
        /// the player changes. Does nothing unless the session is meant to be connected.
        /// </summary>
        public void Reconnect()
        {
            if (!_wanted || _disposed) return;
            _epoch++;
            DropTransport();
            _options.Backoff.Reset();
            _ = OpenAsync();
        }

        /// <summary>Sends a frame when connected (<c>product</c> and <c>playerId</c> are added when absent). False when not sent.</summary>
        public bool Send(JObject message)
        {
            if (message == null) throw new ArgumentNullException(nameof(message));
            if (State != LiveConnectionState.Connected) return false;
            if (message["product"] == null) message["product"] = Product;
            if (message["playerId"] == null) message["playerId"] = PlayerId;
            return SendRaw(message);
        }

        /// <summary>
        /// Reports the game's state (<c>reportState</c>): kept, and sent now when connected, and re-sent after every
        /// reconnect. OVID checks for interstitial pushes on each report, only when <c>activeQuests</c> is non-empty.
        /// </summary>
        /// <returns>True when it was sent now.</returns>
        public bool ReportState(GameStateReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            _lastReport = report.Clone();
            return State == LiveConnectionState.Connected && SendRaw(LiveMessages.ReportState(_lastReport, PlayerId, Product));
        }

        /// <summary>Re-sends the last state report, so the server checks for pushes again. False when there's none or not connected.</summary>
        public bool Resync()
        {
            return _lastReport != null && State == LiveConnectionState.Connected && SendRaw(LiveMessages.ReportState(_lastReport, PlayerId, Product));
        }

        /// <summary><c>ackPush</c> for <paramref name="push"/> (its <c>questId</c> included).</summary>
        public bool AckPush(EncounterPush push)
        {
            if (push == null) throw new ArgumentNullException(nameof(push));
            return AckPush(push.PushId, push.QuestId);
        }

        /// <summary><c>ackPush</c> by ids.</summary>
        public bool AckPush(string pushId, string questId)
        {
            if (string.IsNullOrEmpty(pushId)) return false;
            return SendIfOpen(LiveMessages.AckPush(pushId, PlayerId, questId, Product));
        }

        /// <summary>
        /// <c>nackPush</c>: the game can't apply <paramref name="push"/>. The encounter stays open until a
        /// <c>/v1/quest-resolution</c> closes it, so it's sent again on the next connection.
        /// </summary>
        public bool NackPush(EncounterPush push, string reason)
        {
            if (push == null) throw new ArgumentNullException(nameof(push));
            _delivered.Remove(push.QuestId ?? string.Empty);
            return NackPush(push.PushId, push.QuestId, reason);
        }

        /// <summary><c>nackPush</c> by ids.</summary>
        public bool NackPush(string pushId, string questId, string reason)
        {
            if (string.IsNullOrEmpty(pushId)) return false;
            return SendIfOpen(LiveMessages.NackPush(pushId, PlayerId, questId, reason, Product));
        }

        /// <summary>
        /// Forgets that <paramref name="questId"/> was delivered, so a later push of it is raised again (the SDK raises
        /// each encounter once per session until it's resolved or nacked).
        /// </summary>
        public void ForgetPush(string questId)
        {
            if (!string.IsNullOrEmpty(questId)) _delivered.Remove(questId);
        }

        /// <summary>Sends a <c>ping</c> now and reconnects if no <c>pong</c> comes within the timeout (after the app resumes, for example).</summary>
        public void CheckAlive()
        {
            if (State != LiveConnectionState.Connected) return;
            _ = PingOnce(_epoch, _connection?.Token ?? CancellationToken.None);
        }

        /// <summary>Feeds one frame as if the socket received it (tests, tools).</summary>
        public LiveMessage Receive(string frame)
        {
            return Router.Route(frame);
        }

        /// <summary>Disconnects for good.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            Disconnect();
            _disposed = true;
        }

        // ---- Connection --------------------------------------------------------------------------------------

        private async Task OpenAsync()
        {
            var epoch = ++_epoch;
            SetState(LiveConnectionState.Connecting);
            var provider = _tokens();
            string token = null;
            string failure = null;
            if (provider == null)
            {
                failure = "No token provider is set: sign a player in before connecting the live socket.";
            }
            else
            {
                try
                {
                    token = await provider.GetTokenAsync(false);
                }
                catch (Exception e)
                {
                    failure = "Couldn't get the player's token: " + (e is PlaifulTokenException pte ? pte.Error.Message : e.Message);
                }

                await Hop();
            }

            if (epoch != _epoch) return;
            var uid = provider?.Uid;
            if (failure == null && (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(uid))) failure = "Nobody is signed in: the live socket is the signed-in player's.";
            if (failure != null)
            {
                // A sign-in problem doesn't pass on its own: stop, and say why.
                _wanted = false;
                LastError = new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", failure);
                SetState(LiveConnectionState.Disconnected);
                PlaifulLog.Warning("The live socket didn't connect: " + failure);
                Complete(PlaifulResult<LiveAuthSuccess>.Failure(LastError));
                return;
            }

            PlayerId = uid;
            _connection = new CancellationTokenSource();
            var transport = (_options.TransportFactory ?? (() => new ClientWebSocketTransport()))();
            _transport = transport;
            transport.MessageReceived += frame => _post(() => OnFrame(epoch, frame));
            transport.Closed += reason => _post(() => Lost(epoch, reason));
            string error;
            try
            {
                error = await transport.ConnectAsync(LiveMessages.ConnectUrl(Url, uid), _connection.Token);
            }
            catch (Exception e)
            {
                error = e.Message;
            }

            await Hop();
            if (epoch != _epoch)
            {
                if (ReferenceEquals(_transport, transport)) DropTransport();
                else Dispose(transport);
                return;
            }

            if (error != null)
            {
                Lost(epoch, "couldn't connect: " + error);
                return;
            }

            SetState(LiveConnectionState.Authenticating);
            _refreshed = false;
            SendRaw(LiveMessages.Authenticate(uid, Product, token, _options.ClientVersion));
            _ = AuthTimeout(epoch, _connection.Token);
        }

        private async Task AuthTimeout(int epoch, CancellationToken token)
        {
            if (!await Wait(_options.AuthTimeout, token) || epoch != _epoch) return;
            if (State == LiveConnectionState.Authenticating) Lost(epoch, "the handshake got no answer within " + _options.AuthTimeout.TotalSeconds + " s");
        }

        private void OnFrame(int epoch, string frame)
        {
            if (epoch != _epoch) return;
            Router.Route(frame);
        }

        private void Lost(int epoch, string reason)
        {
            if (epoch != _epoch || _disposed) return;
            var wasConnected = State == LiveConnectionState.Connected;
            DropTransport();
            LastError = PlaifulError.Network("The live socket was lost: " + reason + ".");
            PlaifulLog.Info("Live socket: " + reason + ".");
            if (wasConnected) Raise(Disconnected, reason);
            Complete(PlaifulResult<LiveAuthSuccess>.Failure(reason.IndexOf("timed out", StringComparison.Ordinal) >= 0 || reason.IndexOf("no answer", StringComparison.Ordinal) >= 0
                ? PlaifulError.Timeout("The live socket " + reason + ".")
                : PlaifulError.Network("The live socket " + reason + ".")));
            if (_wanted && _options.Reconnect) _ = ReconnectLater();
            else SetState(LiveConnectionState.Disconnected);
        }

        private async Task ReconnectLater()
        {
            var epoch = ++_epoch;
            SetState(LiveConnectionState.Reconnecting);
            var delay = _options.Backoff.Next(NextJitter());
            PlaifulLog.Info("Live socket: reconnecting in " + delay.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s (attempt " + _options.Backoff.Attempt + ").");
            if (!await Wait(delay, CancellationToken.None) || epoch != _epoch || !_wanted || _disposed) return;
            await OpenAsync();
        }

        // ---- Handshake --------------------------------------------------------------------------------------

        private void OnAuthSucceeded(LiveAuthSuccess success)
        {
            if (State != LiveConnectionState.Authenticating && State != LiveConnectionState.Connected) return;
            IsReauthenticating = false;
            ConnectionId = success.ConnectionId;
            LastAuthFailure = null;
            LastError = null;
            _options.Backoff.Reset();
            var first = State != LiveConnectionState.Connected;
            SetState(LiveConnectionState.Connected);
            if (!first) return; // a repeated handshake (after a refreshed token): already running
            PlaifulLog.Info("Live socket connected for " + Product + " (connection " + ConnectionId + ").");
            if (_pingEpoch != _epoch)
            {
                _pingEpoch = _epoch;
                _ = PingLoop(_epoch, _connection?.Token ?? CancellationToken.None);
            }

            if (_lastReport != null) SendRaw(LiveMessages.ReportState(_lastReport, PlayerId, Product));
            Raise(Connected, success);
            Complete(PlaifulResult<LiveAuthSuccess>.Success(success, 0));
        }

        private async void OnAuthFailed(LiveAuthFailure failure)
        {
            try
            {
                await HandleAuthFailed(failure);
            }
            catch (Exception e)
            {
                PlaifulLog.Error("Live socket: handling " + failure.Type + " failed: " + e);
            }
        }

        private async Task HandleAuthFailed(LiveAuthFailure failure)
        {
            var epoch = _epoch;
            var handshake = failure.Type == LiveMessageTypes.AuthFailed;
            LastAuthFailure = failure;
            IsReauthenticating = false;

            // A token problem: refresh the token once and authenticate again on the same socket.
            if (LiveAuthErrors.IsTokenProblem(failure.Error) && !_refreshed && _transport != null)
            {
                _refreshed = true;
                IsReauthenticating = true;
                PlaifulLog.Info("Live socket: " + failure.Error + "; refreshing the token and authenticating again.");
                string fresh = null;
                try
                {
                    var provider = _tokens();
                    if (provider != null) fresh = await provider.GetTokenAsync(true);
                }
                catch (Exception e)
                {
                    PlaifulLog.Warning("Live socket: the token refresh failed: " + e.Message);
                }

                await Hop();
                if (epoch != _epoch) return;
                if (!string.IsNullOrEmpty(fresh))
                {
                    SendRaw(LiveMessages.Authenticate(PlayerId, Product, fresh, _options.ClientVersion));
                    return;
                }

                IsReauthenticating = false;
            }

            Raise(AuthFailed, failure);

            // One message refused (auth_error): the socket stays and keeps carrying pushes. A chat line still refused after
            // the token refresh is that line's failure, not the connection's.
            if (!handshake) return;

            // Refused: don't reconnect into the same answer.
            LastError = failure.ToError();
            PlaifulLog.Warning("The live socket refused the player: " + LastError.Message);
            _wanted = false;
            _epoch++;
            DropTransport();
            SetState(LiveConnectionState.Refused);
            Complete(PlaifulResult<LiveAuthSuccess>.Failure(LastError));
        }

        // ---- Heartbeat ---------------------------------------------------------------------------------------

        private async Task PingLoop(int epoch, CancellationToken token)
        {
            while (epoch == _epoch)
            {
                if (!await Wait(_options.PingInterval, token) || epoch != _epoch) return;
                _ = PingOnce(epoch, token); // the pong deadline runs beside the next interval
            }
        }

        private async Task PingOnce(int epoch, CancellationToken token)
        {
            if (State != LiveConnectionState.Connected) return;
            _awaitingPong = true;
            SendRaw(LiveMessages.Ping());
            if (!await Wait(_options.PongTimeout, token) || epoch != _epoch) return;
            if (_awaitingPong) Lost(epoch, "no pong within " + _options.PongTimeout.TotalSeconds + " s");
        }

        // ---- Pushes ------------------------------------------------------------------------------------------

        private void OnEncounterPushed(EncounterPush push)
        {
            // Acknowledge on receipt, before anything else (the encounter stays open until quest-resolution).
            if (_options.AutoAck) AckPush(push);
            if (!_delivered.Add(push.QuestId))
            {
                PlaifulLog.Info("Live socket: " + push.QuestId + " was pushed again; already delivered this session.");
                return;
            }

            Raise(EncounterPushed, push);
        }

        private void OnPushRejected(PushRejection rejection)
        {
            PlaifulLog.Warning("Live socket: a push couldn't be read (" + rejection.Reason + "); answering nackPush.");
            if (!string.IsNullOrEmpty(rejection.PushId)) NackPush(rejection.PushId, rejection.QuestId, rejection.Reason);
            Raise(PushRejected, rejection);
        }

        // ---- Plumbing ----------------------------------------------------------------------------------------

        private bool SendIfOpen(JObject message)
        {
            return (State == LiveConnectionState.Connected || State == LiveConnectionState.Authenticating) && SendRaw(message);
        }

        private bool SendRaw(JObject message)
        {
            var t = _transport;
            if (t == null) return false;
            var text = message.ToString(Formatting.None);
            _ = t.SendAsync(text);
            return true;
        }

        private void DropTransport()
        {
            _awaitingPong = false;
            IsReauthenticating = false;
            ConnectionId = null;
            var c = _connection;
            _connection = null;
            try
            {
                c?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            var t = _transport;
            _transport = null;
            Dispose(t);
        }

        private static void Dispose(ILiveTransport t)
        {
            if (t == null) return;
            try
            {
                t.Close();
                t.Dispose();
            }
            catch (Exception e)
            {
                PlaifulLog.Warning("Live socket: closing failed: " + e.Message);
            }
        }

        private void SetState(LiveConnectionState state)
        {
            if (State == state) return;
            State = state;
            Raise(StateChanged, state);
        }

        private void Complete(PlaifulResult<LiveAuthSuccess> result)
        {
            var p = _pending;
            if (p == null) return;
            _pending = null;
            p.TrySetResult(result);
        }

        private Task<PlaifulResult<LiveAuthSuccess>> Fail(PlaifulError error)
        {
            LastError = error;
            return Task.FromResult(PlaifulResult<LiveAuthSuccess>.Failure(error));
        }

        private async Task<bool> Wait(TimeSpan delay, CancellationToken token)
        {
            try
            {
                await (_options.Delay != null ? _options.Delay(delay, token) : Task.Delay(delay, token));
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            await Hop();
            return !token.IsCancellationRequested;
        }

        private Task Hop()
        {
            // Continue on the session's thread. The continuation runs inside the posted action (no
            // RunContinuationsAsynchronously), so it can't slip back onto a pool thread.
            if (_options.Post == null) return Task.CompletedTask;
            var tcs = new TaskCompletionSource<bool>();
            _post(() => tcs.TrySetResult(true));
            return tcs.Task;
        }

        private double NextJitter()
        {
            if (_options.Jitter != null) return _options.Jitter();
            lock (_random) return _random.NextDouble();
        }

        private static void Raise<T>(Action<T> handler, T arg)
        {
            LiveMessageRouter.Raise(handler, arg);
        }
    }
}
