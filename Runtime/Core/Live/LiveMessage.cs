using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>A frame from the server: its <see cref="Type"/> and the whole JSON object.</summary>
    public class LiveMessage
    {
        /// <summary>Wraps a parsed frame.</summary>
        public LiveMessage(JObject raw)
        {
            Raw = raw ?? new JObject();
            Type = Raw["type"]?.Type == JTokenType.String ? (string)Raw["type"] : null;
        }

        /// <summary>The frame's <c>type</c> (<see cref="LiveMessageTypes"/>, or a chat frame's <c>status</c>, <c>chunk</c>, <c>complete</c>), or null.</summary>
        public string Type { get; }

        /// <summary>The frame as the server sent it.</summary>
        public JObject Raw { get; }

        /// <summary>A string field of the frame, or null.</summary>
        public string Str(string name)
        {
            var t = Raw[name];
            return t != null && (t.Type == JTokenType.String || t.Type == JTokenType.Integer || t.Type == JTokenType.Float || t.Type == JTokenType.Boolean) ? t.ToString() : null;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Raw.ToString(Newtonsoft.Json.Formatting.None);
        }
    }

    /// <summary><c>auth_success</c>: the socket is bound to the product and the player.</summary>
    public sealed class LiveAuthSuccess : LiveMessage
    {
        /// <summary>Wraps the frame.</summary>
        public LiveAuthSuccess(JObject raw)
            : base(raw)
        {
        }

        /// <summary>The server's id for this connection.</summary>
        public string ConnectionId => Str("connectionId");

        /// <summary>The server's time (ISO 8601).</summary>
        public string ServerTime => Str("serverTime");
    }

    /// <summary><c>auth_failed</c> (the handshake was refused) or <c>auth_error</c> (one later message was refused).</summary>
    public sealed class LiveAuthFailure : LiveMessage
    {
        /// <summary>Wraps the frame.</summary>
        public LiveAuthFailure(JObject raw)
            : base(raw)
        {
        }

        /// <summary>Why: one of <see cref="LiveAuthErrors"/>.</summary>
        public string Error => Str("error");

        /// <summary>True for <c>not_approved</c>: show the access screen; don't retry unchanged.</summary>
        public bool IsNotApproved => Error == LiveAuthErrors.NotApproved;

        /// <summary>
        /// The same failure as a <see cref="PlaifulError"/> (<c>forbidden</c> for access, <c>unauthorized</c> for a token
        /// problem, <c>bad_request</c> for a chat line the server refused as built).
        /// </summary>
        public PlaifulError ToError()
        {
            var code = LiveAuthErrors.IsTokenProblem(Error) ? PlaifulErrorCode.Unauthorized
                : Error == LiveAuthErrors.SituationOverrideTooLarge || Error == LiveAuthErrors.PersonaOverrideNotAllowed ? PlaifulErrorCode.BadRequest
                : PlaifulErrorCode.Forbidden;
            string message;
            switch (Error)
            {
                case LiveAuthErrors.InvalidToken:
                    message = "The live socket refused the player's token (it didn't verify against the product's Firebase project).";
                    break;
                case LiveAuthErrors.AuthTokenRequired:
                    message = "The live socket needs the player's token: the product is gated.";
                    break;
                case LiveAuthErrors.NotApproved:
                    message = "The player isn't on the product's access list (or the product is closed): show the access screen.";
                    break;
                case LiveAuthErrors.AccessNotConfigured:
                    message = "The product is gated but has no Firebase project recorded in this environment: run Set Firebase on the product in DevOps > Deployment, or ask Plaiful to record it.";
                    break;
                case LiveAuthErrors.AuthRequired:
                    message = "Chat needs a verified sign-in, and the socket's handshake didn't verify the player's token (a fresh token didn't help: the product may have no game Firebase project recorded in this environment).";
                    break;
                case LiveAuthErrors.EngineNotAllowed:
                    message = "A game may chat with THESPIS only (engineId thespis).";
                    break;
                case LiveAuthErrors.PersonaOverrideNotAllowed:
                    message = "A game can't send personaOverride: it's the CMS Tuning Studio's.";
                    break;
                case LiveAuthErrors.SituationOverrideTooLarge:
                    message = "The situationOverride is over 32 KB.";
                    break;
                default:
                    message = "The live socket refused the player (" + (Error ?? "no reason") + ").";
                    break;
            }

            return new PlaifulError(code, 0, Error, message);
        }
    }

    /// <summary>
    /// <c>encounter_push</c>: an interstitial encounter for the player, with the full quest definition. Acknowledge it
    /// (<c>ackPush</c>, which the SDK sends for you by default) before handling it, play it at a moment that suits its
    /// phase, and close it with <c>/v1/quest-resolution</c> on <see cref="QuestId"/>.
    /// </summary>
    public sealed class EncounterPush : LiveMessage
    {
        /// <summary>Wraps the frame and its encounter.</summary>
        public EncounterPush(JObject raw, OvidQuest encounter)
            : base(raw)
        {
            Encounter = encounter;
        }

        /// <summary>The push's id (for <c>ackPush</c> / <c>nackPush</c>).</summary>
        public string PushId => Str("pushId");

        /// <summary>When it was sent (ISO 8601).</summary>
        public string Timestamp => Str("timestamp");

        /// <summary>The player it's for.</summary>
        public string PlayerId => Str("playerId");

        /// <summary>The encounter: a quest with a graph (or stages), <c>quest_context: interstitial</c>, and its trigger.</summary>
        public OvidQuest Encounter { get; }

        /// <summary>The encounter's id: send it as <c>quest_id</c> to close it.</summary>
        public string QuestId => Encounter?.QuestId;
    }

    /// <summary>A push the SDK couldn't read (and answered with <c>nackPush</c>).</summary>
    public sealed class PushRejection
    {
        /// <summary>Creates one.</summary>
        public PushRejection(LiveMessage message, string pushId, string questId, string reason)
        {
            Message = message;
            PushId = pushId;
            QuestId = questId;
            Reason = reason;
        }

        /// <summary>The frame.</summary>
        public LiveMessage Message { get; }

        /// <summary>The push's id, or null.</summary>
        public string PushId { get; }

        /// <summary>The encounter's id when it could be read, or null.</summary>
        public string QuestId { get; }

        /// <summary>Why it was refused.</summary>
        public string Reason { get; }
    }

    /// <summary><c>quest_update</c> (reserved: OVID doesn't send it today; refresh from <c>/v1/narrative</c>).</summary>
    public sealed class QuestUpdate : LiveMessage
    {
        /// <summary>Wraps the frame.</summary>
        public QuestUpdate(JObject raw)
            : base(raw)
        {
        }

        /// <summary>The kind of update.</summary>
        public string UpdateType => Str("update_type");

        /// <summary>The quest's summary, or null.</summary>
        public JObject QuestSummary => Raw["quest_summary"] as JObject;
    }

    /// <summary><c>world_event</c> (reserved: not sent today).</summary>
    public sealed class LiveWorldEvent : LiveMessage
    {
        /// <summary>Wraps the frame.</summary>
        public LiveWorldEvent(JObject raw)
            : base(raw)
        {
        }

        /// <summary>The kind of event.</summary>
        public string EventType => Str("event_type");

        /// <summary>The event's data, or null.</summary>
        public JObject Data => Raw["data"] as JObject;
    }

    /// <summary><c>archetype_update</c> (reserved: not sent today): the player's archetype changed.</summary>
    public sealed class ArchetypeUpdate : LiveMessage
    {
        /// <summary>Wraps the frame.</summary>
        public ArchetypeUpdate(JObject raw)
            : base(raw)
        {
        }

        /// <summary>The player.</summary>
        public string PlayerId => Str("playerId");

        /// <summary>The archetype's label (the payload's <c>archetype</c> key), or null.</summary>
        public string Label => (Raw["archetype"] as JObject)?["archetype"]?.ToString();

        /// <summary>The classification's confidence (0 to 1).</summary>
        public double Confidence => (Raw["archetype"] as JObject)?["confidence"]?.Type is JTokenType t && (t == JTokenType.Float || t == JTokenType.Integer) ? (double)Raw["archetype"]["confidence"] : 0;

        /// <summary>How many samples it rests on.</summary>
        public int SampleSize => (Raw["archetype"] as JObject)?["sample_size"]?.Type == JTokenType.Integer ? (int)Raw["archetype"]["sample_size"] : 0;
    }

    /// <summary><c>error</c>: the server couldn't handle one message.</summary>
    public sealed class LiveServerError : LiveMessage
    {
        /// <summary>Wraps the frame.</summary>
        public LiveServerError(JObject raw)
            : base(raw)
        {
        }

        /// <summary>The error text (the frame's <c>error</c>, else its <c>message</c>).</summary>
        public string Error => Str("error") ?? Str("message");

        /// <summary>The error's code, or null.</summary>
        public string Code => Str("code");
    }
}
