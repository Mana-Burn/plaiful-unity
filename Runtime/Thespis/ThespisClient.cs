using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.Thespis</c>. Every one is optional.</summary>
    public sealed class ThespisClientOptions
    {
        /// <summary>How long a line may wait for its reply. Default 90 s.</summary>
        public TimeSpan TurnTimeout { get; set; } = TimeSpan.FromSeconds(90);

        /// <summary>After a line is given up, how long its late reply is waited for before the next line goes. Default 30 s.</summary>
        public TimeSpan DrainTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>The longest line, in characters. Default 2000; 0 for no cap.</summary>
        public int MaxMessageChars { get; set; } = 2000;

        /// <summary>The most lines per session (each costs model time; the server has no cap yet). Default 0: no cap.</summary>
        public int MaxLinesPerSession { get; set; }

        /// <summary>Connect <c>Plaiful.Live</c> when a line is sent while it's disconnected. Default true.</summary>
        public bool ConnectIfNeeded { get; set; } = true;

        /// <summary>Writes replies on the player's machine for lines with <see cref="ThespisSayOptions.LocalRelease"/>.</summary>
        public LocalGenerator LocalGenerator { get; set; }

        /// <summary>When the server drops a local turn, send the line again for the server to write. Default true.</summary>
        public bool LocalFallbackToServer { get; set; } = true;
    }

    /// <summary>
    /// <c>Plaiful.Thespis</c>: the game's THESPIS characters, over the live socket (<c>Plaiful.Live</c>, shared with
    /// OVID's pushes). One line is in flight at a time; the others wait their turn. Each line's events are raised on
    /// the main thread. Chat needs a verified sign-in: the socket's handshake must have verified the player's token.
    /// </summary>
    /// <example>
    /// <code>
    /// var turn = Plaiful.Thespis.SayAsync("vale", "Can you get the scrubber running?", new ThespisSayOptions { SituationId = "hard-landing" });
    /// turn.Chunk += piece => subtitle.text += piece;
    /// var reply = await turn;
    /// if (reply.Ok) ApplyDelta(reply.Value.Delta);
    /// await Plaiful.Thespis.ResetMemoryAsync("vale");   // new game: the character forgets the player
    /// </code>
    /// </example>
    public sealed class ThespisClient : IDisposable
    {
        private readonly LiveClient _live;
        private readonly ThespisClientOptions _options;
        private bool _disposed;

        /// <summary>Creates the client.</summary>
        /// <param name="live">The live socket.</param>
        /// <param name="rest">The reset route on the product's gateway.</param>
        /// <param name="options">Optional settings.</param>
        public ThespisClient(LiveClient live, ThespisRestClient rest, ThespisClientOptions options = null)
        {
            _live = live ?? throw new ArgumentNullException(nameof(live));
            Rest = rest ?? throw new ArgumentNullException(nameof(rest));
            _options = options ?? new ThespisClientOptions();
            Chat = new ThespisChat(live.Session, new ThespisChatOptions
            {
                TurnTimeout = _options.TurnTimeout,
                DrainTimeout = _options.DrainTimeout,
                MaxMessageChars = _options.MaxMessageChars,
                MaxLinesPerSession = _options.MaxLinesPerSession,
                LocalGenerator = _options.LocalGenerator,
                LocalFallbackToServer = _options.LocalFallbackToServer,
                Post = Post,
                Delay = MainThreadDispatcher.Delay,
            });
        }

        /// <summary>The chat underneath (the queue, the line in flight).</summary>
        public ThespisChat Chat { get; }

        /// <summary>The reset route underneath.</summary>
        public ThespisRestClient Rest { get; }

        /// <summary>The line in flight, or null.</summary>
        public ThespisTurn Current => Chat.Current;

        /// <summary>
        /// Sends <paramref name="text"/> to the character <paramref name="personaId"/> and returns the line's turn at once:
        /// subscribe to its <c>Chunk</c> to show the reply as it streams, and await it for the whole reply, the delta
        /// and the character's mood. Connects the live socket first when it's disconnected
        /// (<see cref="ThespisClientOptions.ConnectIfNeeded"/>). Call it from the main thread.
        /// </summary>
        /// <exception cref="InvalidOperationException">Called off the main thread.</exception>
        public ThespisTurn SayAsync(string personaId, string text, ThespisSayOptions options = null, CancellationToken cancellationToken = default)
        {
            if (!MainThreadDispatcher.IsMainThread) throw new InvalidOperationException("Call Plaiful.Thespis.SayAsync from the main thread.");
            if (_disposed) throw new ObjectDisposedException(nameof(ThespisClient));
            if (_options.ConnectIfNeeded && _live.State == LiveConnectionState.Disconnected && _live.Session.Url != null)
            {
                _ = _live.ConnectAsync(); // the session is connecting by the time the line is queued
            }

            return Chat.Say(personaId, text, options, cancellationToken);
        }

        /// <summary>A world event for the character to react to (narration, no player line).</summary>
        public ThespisTurn NarrateAsync(string personaId, string worldEvent, ThespisSayOptions options = null, CancellationToken cancellationToken = default)
        {
            options = options ?? new ThespisSayOptions();
            options.Event = worldEvent;
            return SayAsync(personaId, string.Empty, options, cancellationToken);
        }

        /// <summary>
        /// "New game": <paramref name="personaIds"/> forget the player (<c>POST {apiBaseUrl}/game/thespis/reset-threads</c>).
        /// <c>404 thespis_not_provisioned</c>: THESPIS isn't on for the product; <c>503 thespis_not_configured</c>: the
        /// product has no game Firebase project here yet.
        /// </summary>
        public async Task<PlaifulResult<ThespisReset>> ResetMemoryAsync(IEnumerable<string> personaIds, CancellationToken cancellationToken = default)
        {
            var r = await Rest.ResetMemoryAsync(personaIds, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>"New game" for the characters named.</summary>
        public Task<PlaifulResult<ThespisReset>> ResetMemoryAsync(params string[] personaIds)
        {
            return ResetMemoryAsync((IEnumerable<string>)personaIds);
        }

        /// <summary>Gives up on every line.</summary>
        public void CancelAll()
        {
            Run(Chat.CancelAll);
        }

        /// <summary>The signed-in player changed: lines waiting for the old one are cancelled. <c>Plaiful</c> calls it.</summary>
        public void OnUserChanged(string uid)
        {
            Run(() =>
            {
                Chat.CancelAll();
                Chat.ResetLineCount();
            });
        }

        /// <summary>Stops the chat; lines not finished complete as cancelled.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Run(Chat.Dispose);
        }

        private static void Post(Action action)
        {
            if (MainThreadDispatcher.IsMainThread) action();
            else MainThreadDispatcher.Post(action);
        }

        private static void Run(Action action)
        {
            if (MainThreadDispatcher.IsMainThread) action();
            else MainThreadDispatcher.Post(action);
        }
    }
}
