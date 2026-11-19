using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.Live</c>. Every one is optional.</summary>
    public sealed class LiveClientOptions
    {
        /// <summary>Connect the socket as soon as <c>Plaiful.StartAsync</c> has a signed-in player. Default false: call <see cref="LiveClient.ConnectAsync"/>.</summary>
        public bool ConnectOnStart { get; set; }

        /// <summary>Send <c>ackPush</c> for every push before raising <see cref="LiveClient.EncounterPushed"/>. Default true.</summary>
        public bool AutoAck { get; set; } = true;

        /// <summary>How often to ping. Default 300 s.</summary>
        public TimeSpan PingInterval { get; set; } = TimeSpan.FromSeconds(300);

        /// <summary>How long to wait for a pong. Default 30 s.</summary>
        public TimeSpan PongTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>The reconnect schedule. Default 1 s doubling to 30 s.</summary>
        public ReconnectBackoff Backoff { get; set; }

        /// <summary>Makes the transport (tests). Defaults to the platform's: the browser's WebSocket in WebGL, <see cref="ClientWebSocketTransport"/> elsewhere.</summary>
        public Func<ILiveTransport> Transport { get; set; }

        /// <summary>Sent as <c>clientVersion</c>. Defaults to <c>Application.version</c>.</summary>
        public string ClientVersion { get; set; }
    }

    /// <summary>
    /// <c>Plaiful.Live</c>: the live socket (PRISM's WebSocket) for the signed-in player, one connection per session.
    /// It carries OVID's interstitial encounters (<see cref="EncounterPushed"/>) and, later, THESPIS chat. Every
    /// event is raised on the main thread; calls never throw for network, configuration or sign-in failures.
    /// </summary>
    /// <example>
    /// <code>
    /// Plaiful.Live.EncounterPushed += push => journal.Add(push.Encounter);   // already acknowledged
    /// await Plaiful.Live.ConnectAsync();
    /// Plaiful.Live.ReportState(GameStates.Traveling, activeQuestId);      // OVID checks for pushes on each report
    /// </code>
    /// </example>
    public sealed class LiveClient : IDisposable
    {
        private readonly LiveSessionOptions _options;
        private string _uid;
        private bool _disposed;

        /// <summary>Creates the client for one environment (not connected).</summary>
        /// <param name="settings">The environment's settings (<c>prismWsUrl</c>, <c>productId</c>).</param>
        /// <param name="tokens">The current token provider.</param>
        /// <param name="options">Optional settings.</param>
        public LiveClient(EnvironmentConfig settings, Func<ITokenProvider> tokens, LiveClientOptions options = null)
        {
            settings = settings ?? new EnvironmentConfig();
            options = options ?? new LiveClientOptions();
            Options = options;
            _options = new LiveSessionOptions
            {
                TransportFactory = options.Transport ?? LiveTransports.Default,
                Post = Post,
                Delay = MainThreadDispatcher.Delay,
                PingInterval = options.PingInterval,
                PongTimeout = options.PongTimeout,
                Backoff = options.Backoff ?? new ReconnectBackoff(),
                AutoAck = options.AutoAck,
                ClientVersion = options.ClientVersion ?? Application.version,
            };
            Session = new LiveSession(settings.prismWsUrl, settings.productId, tokens, _options);
            Session.StateChanged += s => StateChanged?.Invoke(s);
            Session.Connected += s => Connected?.Invoke(s);
            Session.Disconnected += r => Disconnected?.Invoke(r);
            Session.AuthFailed += f => AuthFailed?.Invoke(f);
            Session.EncounterPushed += p => EncounterPushed?.Invoke(p);
            Session.PushRejected += p => PushRejected?.Invoke(p);
            Session.Router.QuestUpdated += q => QuestUpdated?.Invoke(q);
            Session.Router.WorldEvent += w => WorldEvent?.Invoke(w);
            Session.Router.ArchetypeUpdated += a => ArchetypeUpdated?.Invoke(a);
            Session.Router.Error += e => Error?.Invoke(e);
            Session.Router.MessageReceived += m => MessageReceived?.Invoke(m);
            Application.focusChanged += OnFocusChanged;
        }

        /// <summary>The settings this client was made with.</summary>
        public LiveClientOptions Options { get; }

        /// <summary>The protocol underneath (state, last error, router).</summary>
        public LiveSession Session { get; }

        /// <summary>The connection state changed.</summary>
        public event Action<LiveConnectionState> StateChanged;

        /// <summary>The socket is connected and bound to the product and the player (also after each reconnect).</summary>
        public event Action<LiveAuthSuccess> Connected;

        /// <summary>The socket was lost or closed (with the reason).</summary>
        public event Action<string> Disconnected;

        /// <summary>
        /// The server refused the player: <c>not_approved</c> (show the access screen), <c>access_not_configured</c> (a
        /// setup error), or a token problem that a refresh didn't cure. Also a single refused message (<c>auth_error</c>).
        /// </summary>
        public event Action<LiveAuthFailure> AuthFailed;

        /// <summary>
        /// An interstitial encounter for the player (acknowledged already, unless <see cref="LiveClientOptions.AutoAck"/>
        /// is off). Add it to the journal, play its graph when it suits its phase, and close it with
        /// <c>Plaiful.Ovid.ResolveInterstitialAsync</c> (or <c>/v1/quest-resolution</c> on its <c>QuestId</c>).
        /// <see cref="NackPush"/> one you can't play.
        /// </summary>
        public event Action<EncounterPush> EncounterPushed;

        /// <summary>A push the SDK couldn't read (it answered <c>nackPush</c>).</summary>
        public event Action<PushRejection> PushRejected;

        /// <summary><c>quest_update</c> (reserved: not sent today; refresh from <c>/v1/narrative</c> instead).</summary>
        public event Action<QuestUpdate> QuestUpdated;

        /// <summary><c>world_event</c> (reserved: not sent today).</summary>
        public event Action<LiveWorldEvent> WorldEvent;

        /// <summary><c>archetype_update</c> (reserved: not sent today).</summary>
        public event Action<ArchetypeUpdate> ArchetypeUpdated;

        /// <summary>The server couldn't handle one message (<c>error</c>).</summary>
        public event Action<LiveServerError> Error;

        /// <summary>Every frame the server sends (chat frames included), before its own event.</summary>
        public event Action<LiveMessage> MessageReceived;

        /// <summary>Where the socket is.</summary>
        public LiveConnectionState State => Session.State;

        /// <summary>True when connected and authenticated.</summary>
        public bool IsConnected => Session.IsConnected;

        /// <summary>The server's id for this connection, or null.</summary>
        public string ConnectionId => Session.ConnectionId;

        /// <summary>The server's last refusal, or null.</summary>
        public LiveAuthFailure LastAuthFailure => Session.LastAuthFailure;

        /// <summary>The last connection error, or null.</summary>
        public PlaifulError LastError => Session.LastError;

        /// <summary>
        /// Connects and authenticates the signed-in player (on the main thread). See
        /// <see cref="LiveSession.ConnectAsync"/> for what each failure means. After a network failure the socket keeps
        /// reconnecting in the background; <see cref="Connected"/> says when it's in.
        /// </summary>
        public async Task<PlaifulResult<LiveAuthSuccess>> ConnectAsync()
        {
            await MainThreadDispatcher.SwitchToMainThread();
            if (_disposed) return PlaifulResult<LiveAuthSuccess>.Failure(PlaifulError.NotConfigured("Plaiful was shut down."));
            var r = await Session.ConnectAsync();
            await MainThreadDispatcher.SwitchToMainThread();
            if (r.Ok) _uid = Session.PlayerId;
            return r;
        }

        /// <summary>Closes the socket and stops reconnecting.</summary>
        public void Disconnect()
        {
            Run(() => Session.Disconnect());
        }

        /// <summary>
        /// Reports the game's state (<c>reportState</c>). Kept and re-sent after every reconnect; sent now when connected.
        /// OVID checks for interstitials on each report, and only when <c>ActiveQuests</c> is non-empty.
        /// </summary>
        /// <returns>True when it was sent now.</returns>
        public bool ReportState(GameStateReport report)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            return Run(() => Session.ReportState(report));
        }

        /// <summary>Reports <paramref name="state"/> (one of <see cref="GameStates"/>) with the player's active quests.</summary>
        public bool ReportState(string state, params string[] activeQuests)
        {
            return ReportState(new GameStateReport { State = state, ActiveQuests = new List<string>(activeQuests ?? Array.Empty<string>()) });
        }

        /// <summary>Re-sends the last state report, so the server checks for pushes again.</summary>
        public bool Resync()
        {
            return Run(() => Session.Resync());
        }

        /// <summary><c>ackPush</c> (only needed when <see cref="LiveClientOptions.AutoAck"/> is off).</summary>
        public bool AckPush(EncounterPush push)
        {
            return Run(() => Session.AckPush(push));
        }

        /// <summary>
        /// <c>nackPush</c>: the game can't play <paramref name="push"/>. It stays open until a quest-resolution closes it,
        /// so it comes again on the next connection.
        /// </summary>
        public bool NackPush(EncounterPush push, string reason)
        {
            return Run(() => Session.NackPush(push, reason));
        }

        /// <summary>Lets a later push of <paramref name="questId"/> be raised again this session.</summary>
        public void ForgetPush(string questId)
        {
            Run(() => Session.ForgetPush(questId));
        }

        /// <summary>Sends any frame (THESPIS chat, for example); <c>product</c> and <c>playerId</c> are added. False when not connected.</summary>
        public bool Send(JObject message)
        {
            return Run(() => Session.Send(message));
        }

        /// <summary>Pings now and reconnects if the socket doesn't answer (the SDK does this when the app regains focus).</summary>
        public void CheckAlive()
        {
            Run(() => Session.CheckAlive());
        }

        /// <summary>
        /// The signed-in player changed: reconnect as the new one, or disconnect on sign-out. <c>Plaiful</c> calls it
        /// from the sign-in's events.
        /// </summary>
        public void OnUserChanged(string uid)
        {
            Run(() =>
            {
                if (string.IsNullOrEmpty(uid))
                {
                    if (Session.State != LiveConnectionState.Disconnected) Session.Disconnect();
                }
                else if (_uid != null && uid != _uid)
                {
                    _uid = uid;
                    Session.Reconnect();
                }
            });
        }

        /// <summary>Closes the socket for good.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Application.focusChanged -= OnFocusChanged;
            Run(() => Session.Dispose());
        }

        private void OnFocusChanged(bool focused)
        {
            // A socket can die silently while the app is in the background: check it as soon as the app is back.
            if (focused && !_disposed) CheckAlive();
        }

        private static void Post(Action action)
        {
            if (MainThreadDispatcher.IsMainThread) action();
            else MainThreadDispatcher.Post(action);
        }

        private static bool Run(Func<bool> action)
        {
            if (MainThreadDispatcher.IsMainThread) return action();
            MainThreadDispatcher.Post(() => action());
            return true;
        }

        private static void Run(Action action)
        {
            if (MainThreadDispatcher.IsMainThread) action();
            else MainThreadDispatcher.Post(action);
        }
    }

    /// <summary>The platform's live socket transport.</summary>
    public static class LiveTransports
    {
        /// <summary>The browser's WebSocket (through <c>PlaifulWebSocket.jslib</c>) in a WebGL player; <see cref="ClientWebSocketTransport"/> elsewhere.</summary>
        public static ILiveTransport Default()
        {
            if (WebGLWebSocketTransport.IsSupported) return new WebGLWebSocketTransport();
            return new ClientWebSocketTransport();
        }
    }
}
