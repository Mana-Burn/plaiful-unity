using System;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>Where a line to a character is.</summary>
    public enum ThespisTurnState
    {
        /// <summary>Waiting: another line is in flight, or the socket is (re)connecting.</summary>
        Queued,

        /// <summary>Sent; the reply hasn't started.</summary>
        Sent,

        /// <summary>The reply is streaming in.</summary>
        Streaming,

        /// <summary>The reply is done (<see cref="ThespisTurn.Completion"/> has it).</summary>
        Completed,

        /// <summary>It didn't go through (<see cref="ThespisTurn.Completion"/> says why).</summary>
        Failed,

        /// <summary>The game gave up on it.</summary>
        Cancelled,
    }

    /// <summary>
    /// One line to a character and its reply. Subscribe to <see cref="Chunk"/> (or read <see cref="Text"/>) to show the
    /// reply as it streams in, and await the turn (or <see cref="Completion"/>) for the whole reply, its delta and the
    /// character's mood. Events are raised on the live socket's thread (the main thread in Unity). Awaiting never
    /// throws for network or server failures: check the result's <c>Ok</c>.
    /// </summary>
    /// <example>
    /// <code>
    /// var turn = Plaiful.Thespis.SayAsync("vale", "Can you get the scrubber running?", new ThespisSayOptions { SituationId = "hard-landing" });
    /// turn.Chunk += piece => subtitle.text += piece;
    /// var reply = await turn;
    /// if (reply.Ok) { subtitle.text = reply.Value.Text; ApplyDelta(reply.Value.Delta); }
    /// </code>
    /// </example>
    public sealed class ThespisTurn
    {
        private readonly TaskCompletionSource<PlaifulResult<ThespisReply>> _done = new TaskCompletionSource<PlaifulResult<ThespisReply>>();
        private readonly StringBuilder _text = new StringBuilder();
        private Action _cancel;

        internal ThespisTurn(string personaId, string situationId, string message, string worldEvent, string localRelease)
        {
            PersonaId = personaId;
            SituationId = situationId;
            Message = message ?? string.Empty;
            Event = worldEvent;
            LocalRelease = localRelease;
        }

        /// <summary>The status changed (<c>thinking</c>, <c>searching</c>, <c>generating</c>...).</summary>
        public event Action<ThespisStatus> StatusChanged;

        /// <summary>A piece of the reply arrived (append it).</summary>
        public event Action<string> Chunk;

        /// <summary>The text streamed so far was withdrawn: clear it (the reply starts again).</summary>
        public event Action TextReset;

        /// <summary>The character changed something in the game (raised for each delta, including the final one).</summary>
        public event Action<ThespisDelta> DeltaReceived;

        /// <summary>The turn finished (completed, failed or cancelled).</summary>
        public event Action<PlaifulResult<ThespisReply>> Finished;

        /// <summary>The character.</summary>
        public string PersonaId { get; }

        /// <summary>This line's id (sent as <c>turnId</c>; the server tags every frame of the reply with it). Null until sent.</summary>
        public string TurnId { get; internal set; }

        /// <summary>The situation, or null.</summary>
        public string SituationId { get; }

        /// <summary>The player's line.</summary>
        public string Message { get; }

        /// <summary>The world event's narration, or null.</summary>
        public string Event { get; }

        /// <summary>The local release asked for, or null (the server writes the reply).</summary>
        public string LocalRelease { get; }

        /// <summary>Where the turn is.</summary>
        public ThespisTurnState State { get; private set; } = ThespisTurnState.Queued;

        /// <summary>The reply's text so far.</summary>
        public string Text => _text.ToString();

        /// <summary>The last status, or null.</summary>
        public ThespisStatus Status { get; private set; }

        /// <summary>True once completed, failed or cancelled.</summary>
        public bool IsDone => _done.Task.IsCompleted;

        /// <summary>The whole reply, or why there isn't one. Never faults.</summary>
        public Task<PlaifulResult<ThespisReply>> Completion => _done.Task;

        /// <summary>Lets <c>await turn</c> wait for <see cref="Completion"/>.</summary>
        public TaskAwaiter<PlaifulResult<ThespisReply>> GetAwaiter()
        {
            return _done.Task.GetAwaiter();
        }

        /// <summary>
        /// Gives up on the line: it completes now as <c>cancelled</c>. A line already sent still runs on the server (and
        /// stays in the character's memory); its late reply is dropped, and the next line waits for it.
        /// </summary>
        public void Cancel()
        {
            _cancel?.Invoke();
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return PersonaId + " (" + State + "): " + Text;
        }

        internal void SetCancel(Action cancel)
        {
            _cancel = cancel;
        }

        internal void MarkSent()
        {
            if (!IsDone) State = ThespisTurnState.Sent;
        }

        internal void OnStatus(ThespisStatus status)
        {
            if (IsDone) return;
            Status = status;
            LiveMessageRouter.Raise(StatusChanged, status);
        }

        internal void OnChunk(string text)
        {
            if (IsDone || string.IsNullOrEmpty(text)) return;
            State = ThespisTurnState.Streaming;
            _text.Append(text);
            LiveMessageRouter.Raise(Chunk, text);
        }

        internal void OnReset()
        {
            if (IsDone || _text.Length == 0) return;
            _text.Clear();
            LiveMessageRouter.Raise(TextReset);
        }

        internal void OnDelta(ThespisDelta delta)
        {
            if (IsDone || delta == null) return;
            LiveMessageRouter.Raise(DeltaReceived, delta);
        }

        internal bool Finish(PlaifulResult<ThespisReply> result)
        {
            if (IsDone) return false;
            State = result.Ok ? ThespisTurnState.Completed
                : result.Error.Code == PlaifulErrorCode.Cancelled ? ThespisTurnState.Cancelled
                : ThespisTurnState.Failed;
            _cancel = null;
            _done.TrySetResult(result);
            LiveMessageRouter.Raise(Finished, result);
            return true;
        }
    }
}
