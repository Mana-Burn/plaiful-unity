using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Settings for a <see cref="ThespisChat"/>. Every one is optional.</summary>
    public sealed class ThespisChatOptions
    {
        /// <summary>How long a line may wait for its reply, from when it's sent. Default 90 s.</summary>
        public TimeSpan TurnTimeout { get; set; } = TimeSpan.FromSeconds(90);

        /// <summary>
        /// After a line is given up (cancelled or timed out), how long its late reply is waited for before the next line
        /// goes (replies aren't tagged with their line, so two can't overlap). Default 30 s.
        /// </summary>
        public TimeSpan DrainTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>How long a line refused with <c>auth_required</c> waits for the socket's fresh handshake. Default 20 s.</summary>
        public TimeSpan ReauthTimeout { get; set; } = TimeSpan.FromSeconds(20);

        /// <summary>The longest line the game sends, in characters (each line costs model time). Default 2000; 0 for no cap.</summary>
        public int MaxMessageChars { get; set; } = 2000;

        /// <summary>The most lines per session (the server has no cap per game or player yet). Default 0: no cap.</summary>
        public int MaxLinesPerSession { get; set; }

        /// <summary>Writes replies on the player's machine for lines with <see cref="ThespisSayOptions.LocalRelease"/>.</summary>
        public LocalGenerator LocalGenerator { get; set; }

        /// <summary>When the server drops a local turn (<c>localDeclined</c>), send the line again for the server to write. Default true.</summary>
        public bool LocalFallbackToServer { get; set; } = true;

        /// <summary>Runs work on the live session's thread (the Unity layer posts to the main thread). Defaults to inline.</summary>
        public Action<Action> Post { get; set; }

        /// <summary>Waits (timeouts). Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }
    }

    /// <summary>
    /// THESPIS chat over the live socket, independent of the engine: one line in flight per connection (each waits for
    /// the last one's <c>complete</c> or <c>error</c>; a frame tagged with another line's <c>turnId</c> is ignored), the
    /// reply word by word unless <see cref="ThespisSayOptions.Stream"/> is off, a line held
    /// while the socket reconnects, the streamed <c>status</c> / <c>chunk</c> / <c>complete</c> frames assembled into a
    /// <see cref="ThespisTurn"/>, <c>auth_error</c> mapped to the turn (a line refused with <c>auth_required</c> waits
    /// for the socket's fresh handshake and goes once more), and local generation (<c>localGenerate</c> answered with
    /// <c>localGenerateResult</c>; <c>localDeclined</c> sends the line again for the server to write). Ported from
    /// <c>@plaiful/client</c>'s <c>PrismSocket.sendMessage</c>.
    /// </summary>
    /// <remarks>Not thread-safe: use it from the live session's thread (the Unity layer uses the main thread).</remarks>
    public sealed class ThespisChat : IDisposable
    {
        private readonly ThespisChatOptions _options;
        private readonly Action<Action> _post;
        private readonly LinkedList<Job> _queue = new LinkedList<Job>();
        private Job _current;
        private bool _disposed;

        /// <summary>Creates the chat on a session (it doesn't connect it).</summary>
        public ThespisChat(LiveSession session, ThespisChatOptions options = null)
        {
            Session = session ?? throw new ArgumentNullException(nameof(session));
            _options = options ?? new ThespisChatOptions();
            _post = _options.Post ?? (a => a());
            Session.Router.MessageReceived += OnFrame;
            Session.Router.AuthFailed += OnAuthError;
            Session.Router.AuthSucceeded += OnAuthSucceeded;
            Session.AuthFailed += OnSessionAuthFailed;
            Session.Connected += OnConnected;
            Session.Disconnected += OnDisconnected;
            Session.StateChanged += OnStateChanged;
        }

        /// <summary>The live session underneath.</summary>
        public LiveSession Session { get; }

        /// <summary>The line in flight (not one given up and draining), or null.</summary>
        public ThespisTurn Current => _current != null && !_current.Abandoned ? _current.Turn : null;

        /// <summary>Lines waiting behind the one in flight.</summary>
        public int Queued => _queue.Count;

        /// <summary>Lines accepted this session (what <see cref="ThespisChatOptions.MaxLinesPerSession"/> counts).</summary>
        public int LinesAccepted { get; private set; }

        /// <summary>
        /// Sends a line to <paramref name="personaId"/> and returns its turn at once: await it for the reply. The line
        /// waits while another is in flight or the socket is reconnecting. It fails without sending for a line the
        /// server would refuse (<c>bad_request</c>, <see cref="ThespisErrors.InvalidRequest"/>), with no socket address
        /// or product (<c>not_configured</c>), when the socket is closed or refused (connect <c>Plaiful.Live</c> first),
        /// and past the game's line cap (<c>throttled</c>, <see cref="ThespisErrors.LineCap"/>).
        /// </summary>
        /// <param name="personaId">The character (its id in the CMS).</param>
        /// <param name="message">The player's words; empty for a world event (<see cref="ThespisSayOptions.Event"/>).</param>
        /// <param name="options">The situation, live state, world event, local generation.</param>
        /// <param name="cancellationToken">Gives up on the line (see <see cref="ThespisTurn.Cancel"/>).</param>
        public ThespisTurn Say(string personaId, string message, ThespisSayOptions options = null, CancellationToken cancellationToken = default)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ThespisChat));
            options = options ?? new ThespisSayOptions();
            var turn = new ThespisTurn(personaId, options.SituationId, message, options.Event, options.LocalRelease);
            var built = ThespisMessages.SendMessage(personaId, message, options, Session.Product, Session.PlayerId ?? "-", _options.MaxMessageChars);
            PlaifulError refused = null;
            if (Session.Url == null) refused = PlaifulError.NotConfigured("No prismWsUrl for this environment: characters talk over the live socket.");
            else if (!built.Ok) refused = built.Error;
            else if (options.LocalRelease != null && _options.LocalGenerator == null) refused = PlaifulError.NotConfigured("LocalRelease needs a LocalGenerator (ThespisChatOptions.LocalGenerator) to write the reply on this machine.");
            else if (Session.State == LiveConnectionState.Refused) refused = Session.LastError ?? new PlaifulError(PlaifulErrorCode.Forbidden, 0, Session.LastAuthFailure?.Error, "The live socket refused the player.");
            else if (Session.State == LiveConnectionState.Disconnected)
            {
                // A connect that just failed for want of a player or a setting says so; otherwise the socket is simply off.
                var last = Session.LastError;
                refused = last != null && (last.Code == PlaifulErrorCode.Unauthorized || last.Code == PlaifulErrorCode.NotConfigured)
                    ? last
                    : NotConnected("The live socket isn't connected: connect it (Plaiful.Live.ConnectAsync) before talking to a character.");
            }
            else if (_options.MaxLinesPerSession > 0 && LinesAccepted >= _options.MaxLinesPerSession) refused = new PlaifulError(PlaifulErrorCode.Throttled, 0, ThespisErrors.LineCap, "The game's cap of " + _options.MaxLinesPerSession + " lines this session is reached.");
            else if (cancellationToken.IsCancellationRequested) refused = PlaifulError.Cancelled();
            if (refused != null)
            {
                turn.Finish(PlaifulResult<ThespisReply>.Failure(refused));
                return turn;
            }

            LinesAccepted++;
            turn.TurnId = (string)built.Value["turnId"];
            var job = new Job(turn, built.Value, options.LocalRelease != null, options.Timeout ?? _options.TurnTimeout);
            turn.SetCancel(() => _post(() => Cancel(job)));
            if (cancellationToken.CanBeCanceled) job.CancelRegistration = cancellationToken.Register(() => _post(() => Cancel(job)));
            _queue.AddLast(job);
            Pump();
            return turn;
        }

        /// <summary>Gives up on every line, the one in flight and those waiting.</summary>
        public void CancelAll()
        {
            foreach (var job in new List<Job>(_queue)) Cancel(job);
            if (_current != null) Cancel(_current);
        }

        /// <summary>Starts the line count again (for <see cref="ThespisChatOptions.MaxLinesPerSession"/>).</summary>
        public void ResetLineCount()
        {
            LinesAccepted = 0;
        }

        /// <summary>Stops listening to the session; lines not finished complete as cancelled.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Session.Router.MessageReceived -= OnFrame;
            Session.Router.AuthFailed -= OnAuthError;
            Session.Router.AuthSucceeded -= OnAuthSucceeded;
            Session.AuthFailed -= OnSessionAuthFailed;
            Session.Connected -= OnConnected;
            Session.Disconnected -= OnDisconnected;
            Session.StateChanged -= OnStateChanged;
            FailAll(PlaifulError.Cancelled());
        }

        // ---- Sending -----------------------------------------------------------------------------------------

        private void Pump()
        {
            if (_current != null || _disposed || Session.State != LiveConnectionState.Connected) return;
            while (_queue.Count > 0)
            {
                var job = _queue.First.Value;
                _queue.RemoveFirst();
                if (job.Turn.IsDone)
                {
                    job.Dispose();
                    continue;
                }

                if (!SendLine(job, job.Frame))
                {
                    _queue.AddFirst(job);
                    return;
                }

                _current = job;
                job.Turn.MarkSent();
                StartTimer(job, job.Timeout, OnTurnTimeout);
                return;
            }
        }

        private bool SendLine(Job job, JObject frame)
        {
            var f = (JObject)frame.DeepClone();
            f["userId"] = Session.PlayerId; // the uid the socket authenticated: memory and reset are keyed by it
            f["product"] = Session.Product;
            return Session.Send(f);
        }

        // ---- Frames ------------------------------------------------------------------------------------------

        private void OnFrame(LiveMessage m)
        {
            var job = _current;
            if (job == null || m?.Type == null) return;
            // A frame for another line (the server tags each frame with the line's turnId) isn't this turn's. The local
            // job's own frames carry its id instead.
            var frameTurn = m.Str("turnId");
            if (frameTurn != null && m.Type != LiveMessageTypes.LocalGenerate && m.Type != LiveMessageTypes.LocalDeclined
                && job.Turn.TurnId != null && frameTurn != job.Turn.TurnId && frameTurn != job.LocalTurnId)
            {
                return;
            }

            switch (m.Type)
            {
                case LiveMessageTypes.Status:
                    if (!job.Abandoned) job.Turn.OnStatus(new ThespisStatus(m.Str("status"), m.Str("message")));
                    break;
                case LiveMessageTypes.Chunk:
                    if (!job.Abandoned) job.Turn.OnChunk(m.Str("text") ?? m.Str("content"));
                    break;
                case LiveMessageTypes.StreamReset:
                    if (!job.Abandoned) job.Turn.OnReset();
                    break;
                case LiveMessageTypes.StateDelta:
                    var d = ThespisDelta.FromFrame(m.Raw);
                    if (d == null || job.Abandoned) break;
                    job.Delta = job.Delta != null ? job.Delta.Merge(d) : d;
                    job.Turn.OnDelta(d);
                    break;
                case LiveMessageTypes.LocalGenerate:
                    OnLocalGenerate(job, m);
                    break;
                case LiveMessageTypes.LocalDeclined:
                    OnLocalDeclined(job, m);
                    break;
                case LiveMessageTypes.Complete:
                    if (job.Abandoned)
                    {
                        Release(job);
                        break;
                    }

                    ContractVersion.Shared.Observe(m.Str("contract"), m.Str("contractDeprecated")); // the game contract version
                    var reply = new ThespisReply(job.Turn.PersonaId, job.Turn.SituationId, m.Raw, job.Turn.Text, job.Delta);
                    var final = ThespisDelta.FromFrame(m.Raw);
                    if (final != null) job.Turn.OnDelta(final);
                    Finish(job, PlaifulResult<ThespisReply>.Success(reply, 0));
                    break;
                case LiveMessageTypes.Error:
                    if (job.Abandoned) Release(job);
                    else Finish(job, PlaifulResult<ThespisReply>.Failure(ThespisMessages.ErrorFrom(m)));
                    break;
            }
        }

        private void OnAuthError(LiveAuthFailure failure)
        {
            var job = _current;
            if (job == null || failure.Type != LiveMessageTypes.AuthError) return;
            if (job.Abandoned)
            {
                Release(job);
                return;
            }

            // Chat needs a verified handshake: when the session is sending a fresh token, wait for it and send once more.
            if (failure.Error == LiveAuthErrors.AuthRequired && !job.ReauthTried && Session.IsReauthenticating)
            {
                job.ReauthTried = true;
                job.ReauthPending = true;
                job.Turn.OnStatus(new ThespisStatus("authenticating", "Signing the player in again before the line goes."));
                StartTimer(job, _options.ReauthTimeout, j => Finish(j, PlaifulResult<ThespisReply>.Failure(failure.ToError())));
                return;
            }

            Finish(job, PlaifulResult<ThespisReply>.Failure(failure.ToError()));
        }

        private void OnAuthSucceeded(LiveAuthSuccess success)
        {
            var job = _current;
            if (job == null || !job.ReauthPending) return;
            job.ReauthPending = false;
            if (!SendLine(job, job.FellBack ? ThespisMessages.WithoutLocal(job.Frame) : job.Frame))
            {
                Finish(job, PlaifulResult<ThespisReply>.Failure(NotConnected("The live socket closed before the line could go again.")));
                return;
            }

            StartTimer(job, job.Timeout, OnTurnTimeout);
        }

        private void OnSessionAuthFailed(LiveAuthFailure failure)
        {
            // The session couldn't get a fresh token: the line waiting for it fails now.
            var job = _current;
            if (job != null && job.ReauthPending) Finish(job, PlaifulResult<ThespisReply>.Failure(failure.ToError()));
        }

        private void OnConnected(LiveAuthSuccess success)
        {
            Pump();
        }

        private void OnDisconnected(string reason)
        {
            var job = _current;
            if (job == null) return;
            if (job.Abandoned)
            {
                Release(job);
                return;
            }

            // The reply was going to that connection: it won't come to the next one.
            Finish(job, PlaifulResult<ThespisReply>.Failure(new PlaifulError(PlaifulErrorCode.Network, 0, ThespisErrors.Disconnected,
                "The live socket dropped while the reply was coming (" + reason + "); the line may have reached the character.")));
        }

        private void OnStateChanged(LiveConnectionState state)
        {
            if (state == LiveConnectionState.Refused)
            {
                FailAll(Session.LastError ?? new PlaifulError(PlaifulErrorCode.Forbidden, 0, null, "The live socket refused the player."));
            }
            else if (state == LiveConnectionState.Disconnected)
            {
                FailAll(Session.LastError != null && Session.LastError.Code == PlaifulErrorCode.Unauthorized
                    ? Session.LastError
                    : NotConnected("The live socket closed."));
            }
        }

        // ---- Local generation --------------------------------------------------------------------------------

        private void OnLocalGenerate(Job job, LiveMessage m)
        {
            var turnId = m.Str("turnId");
            if (string.IsNullOrEmpty(turnId)) return;
            job.LocalTurnId = turnId;
            if (job.Abandoned || !job.Local || job.FellBack || job.LocalRunning || _options.LocalGenerator == null)
            {
                Session.Send(ThespisMessages.LocalGenerateResult(turnId, LocalGenerateReply.Fail(job.Abandoned ? "cancelled" : "no_runtime")));
                return;
            }

            job.LocalRunning = true;
            job.LocalCancel = new CancellationTokenSource();
            job.Turn.OnStatus(new ThespisStatus("generating", "Writing the reply on this machine."));
            var request = new LocalGenerateRequest(m.Raw, text => _post(() =>
            {
                if (_current == job && !job.Abandoned && !job.FellBack) job.Turn.OnChunk(text);
            }));
            _ = RunLocal(job, turnId, request, job.LocalCancel.Token);
        }

        private async Task RunLocal(Job job, string turnId, LocalGenerateRequest request, CancellationToken token)
        {
            LocalGenerateReply reply;
            try
            {
                reply = await _options.LocalGenerator(request, token) ?? LocalGenerateReply.Fail("no_reply");
            }
            catch (OperationCanceledException)
            {
                reply = LocalGenerateReply.Fail("cancelled");
            }
            catch (Exception e)
            {
                PlaifulLog.Warning("THESPIS: the local generator failed: " + e.Message);
                reply = LocalGenerateReply.Fail("crashed");
            }

            _post(() =>
            {
                job.LocalRunning = false;
                if (_current != job) return; // the connection dropped: the turn is gone with it

                // A line the player gave up on isn't stored as the character's words: drop the parked turn instead.
                if (job.Abandoned && reply.Failed == null) reply = LocalGenerateReply.Fail("cancelled");
                if (reply.Failed != null && !job.Abandoned) job.Turn.OnReset();
                if (!Session.Send(ThespisMessages.LocalGenerateResult(turnId, reply)) && !job.Abandoned)
                {
                    Finish(job, PlaifulResult<ThespisReply>.Failure(NotConnected("The live socket closed before the local reply could go.")));
                }
            });
        }

        private void OnLocalDeclined(Job job, LiveMessage m)
        {
            if (job.Abandoned)
            {
                Release(job);
                return;
            }

            var reason = m.Str("reason") ?? "failed";
            if (_options.LocalFallbackToServer && !job.FellBack)
            {
                // The server dropped the parked turn: the line goes again, for the server to write.
                job.FellBack = true;
                job.Turn.OnReset();
                job.Turn.OnStatus(new ThespisStatus("thinking", "This machine couldn't write the reply (" + reason + "); asking the server."));
                if (!SendLine(job, ThespisMessages.WithoutLocal(job.Frame)))
                {
                    Finish(job, PlaifulResult<ThespisReply>.Failure(NotConnected("The live socket closed before the line could go again.")));
                    return;
                }

                StartTimer(job, job.Timeout, OnTurnTimeout);
                return;
            }

            Finish(job, PlaifulResult<ThespisReply>.Failure(new PlaifulError(PlaifulErrorCode.Server, 0, ThespisErrors.LocalDeclined, "This machine couldn't write the reply (" + reason + ").")));
        }

        // ---- Ending turns ------------------------------------------------------------------------------------

        private void OnTurnTimeout(Job job)
        {
            if (job != _current || job.Abandoned) return;
            job.Turn.Finish(PlaifulResult<ThespisReply>.Failure(PlaifulError.Timeout("THESPIS didn't finish the reply within " + job.Timeout.TotalSeconds + " s.")));
            Abandon(job);
        }

        private void Cancel(Job job)
        {
            if (job.Turn.IsDone && job != _current) return;
            if (job != _current)
            {
                _queue.Remove(job);
                job.Turn.Finish(PlaifulResult<ThespisReply>.Failure(PlaifulError.Cancelled()));
                job.Dispose();
                return;
            }

            if (job.Abandoned) return;
            job.Turn.Finish(PlaifulResult<ThespisReply>.Failure(PlaifulError.Cancelled()));
            Abandon(job);
        }

        private void Abandon(Job job)
        {
            // The line is out: its reply may still come, and would be taken for the next line's. Wait for it (or a while).
            job.Abandoned = true;
            job.ReauthPending = false;
            try
            {
                job.LocalCancel?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            StartTimer(job, _options.DrainTimeout, Release);
        }

        private void Finish(Job job, PlaifulResult<ThespisReply> result)
        {
            if (_current == job) _current = null;
            job.Dispose();
            job.Turn.Finish(result);
            Pump();
        }

        private void Release(Job job)
        {
            if (_current != job) return;
            _current = null;
            job.Dispose();
            Pump();
        }

        private void FailAll(PlaifulError error)
        {
            var jobs = new List<Job>();
            if (_current != null) jobs.Add(_current);
            jobs.AddRange(_queue);
            _current = null;
            _queue.Clear();
            foreach (var job in jobs)
            {
                try
                {
                    job.LocalCancel?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                job.Dispose();
                job.Turn.Finish(PlaifulResult<ThespisReply>.Failure(error));
            }
        }

        private void StartTimer(Job job, TimeSpan after, Action<Job> fire)
        {
            job.CancelTimer();
            var cts = new CancellationTokenSource();
            job.Timer = cts;
            _ = Fire(job, cts, after, fire);
        }

        private async Task Fire(Job job, CancellationTokenSource cts, TimeSpan after, Action<Job> fire)
        {
            try
            {
                await (_options.Delay != null ? _options.Delay(after, cts.Token) : Task.Delay(after, cts.Token));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            _post(() =>
            {
                if (job.Timer == cts && !cts.IsCancellationRequested) fire(job);
            });
        }

        private static PlaifulError NotConnected(string message)
        {
            return new PlaifulError(PlaifulErrorCode.Network, 0, ThespisErrors.NotConnected, message);
        }

        private sealed class Job
        {
            public Job(ThespisTurn turn, JObject frame, bool local, TimeSpan timeout)
            {
                Turn = turn;
                Frame = frame;
                Local = local;
                Timeout = timeout;
            }

            public ThespisTurn Turn { get; }

            public JObject Frame { get; }

            public bool Local { get; }

            public TimeSpan Timeout { get; }

            public bool Abandoned { get; set; }

            public bool ReauthTried { get; set; }

            public bool ReauthPending { get; set; }

            public bool FellBack { get; set; }

            public bool LocalRunning { get; set; }

            public string LocalTurnId { get; set; }

            public CancellationTokenSource LocalCancel { get; set; }

            public CancellationTokenSource Timer { get; set; }

            public CancellationTokenRegistration CancelRegistration { get; set; }

            public ThespisDelta Delta { get; set; }

            public void CancelTimer()
            {
                var t = Timer;
                Timer = null;
                if (t == null) return;
                try
                {
                    t.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                t.Dispose();
            }

            public void Dispose()
            {
                CancelTimer();
                CancelRegistration.Dispose();
            }
        }
    }
}
