using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// Turns the server's frames into C# events, one per message type. It calls no game code: the game (or the SDK's
    /// own modules) subscribes to what it needs. A handler that throws is logged and doesn't stop the others. Lifted
    /// from Mana Burn's <c>PrismMessageRouter</c>, which called the game's managers directly.
    /// </summary>
    public sealed class LiveMessageRouter
    {
        /// <summary>Every frame that parsed as a JSON object, before its own event (chat frames included).</summary>
        public event Action<LiveMessage> MessageReceived;

        /// <summary><c>auth_success</c>.</summary>
        public event Action<LiveAuthSuccess> AuthSucceeded;

        /// <summary><c>auth_failed</c> or <c>auth_error</c>.</summary>
        public event Action<LiveAuthFailure> AuthFailed;

        /// <summary><c>pong</c>.</summary>
        public event Action Pong;

        /// <summary>A readable <c>encounter_push</c> (it has an encounter with an id).</summary>
        public event Action<EncounterPush> EncounterPushed;

        /// <summary>An <c>encounter_push</c> the SDK couldn't read (the session answers it with <c>nackPush</c>).</summary>
        public event Action<PushRejection> PushRejected;

        /// <summary><c>quest_update</c> (not sent today).</summary>
        public event Action<QuestUpdate> QuestUpdated;

        /// <summary><c>world_event</c> (not sent today).</summary>
        public event Action<LiveWorldEvent> WorldEvent;

        /// <summary><c>archetype_update</c> (not sent today).</summary>
        public event Action<ArchetypeUpdate> ArchetypeUpdated;

        /// <summary><c>error</c>.</summary>
        public event Action<LiveServerError> Error;

        /// <summary>
        /// Parses one frame and raises its event. Returns the parsed message, or null when the frame isn't a JSON
        /// object (it's logged and dropped).
        /// </summary>
        public LiveMessage Route(string frame)
        {
            if (string.IsNullOrWhiteSpace(frame)) return null;
            JObject raw;
            try
            {
                raw = JToken.Parse(frame) as JObject;
            }
            catch (JsonException e)
            {
                PlaifulLog.Warning("The live socket sent a frame that isn't JSON: " + e.Message);
                return null;
            }

            if (raw == null)
            {
                PlaifulLog.Warning("The live socket sent a frame that isn't a JSON object.");
                return null;
            }

            var message = Parse(raw);
            Raise(MessageReceived, message);
            switch (message)
            {
                case LiveAuthSuccess s:
                    Raise(AuthSucceeded, s);
                    break;
                case LiveAuthFailure f:
                    Raise(AuthFailed, f);
                    break;
                case EncounterPush p:
                    Raise(EncounterPushed, p);
                    break;
                case QuestUpdate q:
                    Raise(QuestUpdated, q);
                    break;
                case LiveWorldEvent w:
                    Raise(WorldEvent, w);
                    break;
                case ArchetypeUpdate a:
                    Raise(ArchetypeUpdated, a);
                    break;
                case LiveServerError e:
                    Raise(Error, e);
                    break;
                default:
                    if (message.Type == LiveMessageTypes.Pong) Raise(Pong);
                    else if (message.Type == LiveMessageTypes.EncounterPush) Raise(PushRejected, Rejection(message));
                    break;
            }

            return message;
        }

        /// <summary>
        /// The typed message for a frame: <see cref="LiveAuthSuccess"/>, <see cref="LiveAuthFailure"/>,
        /// <see cref="EncounterPush"/> (only when its encounter is readable and has an id), <see cref="QuestUpdate"/>,
        /// <see cref="LiveWorldEvent"/>, <see cref="ArchetypeUpdate"/>, <see cref="LiveServerError"/>, else a plain
        /// <see cref="LiveMessage"/>.
        /// </summary>
        public static LiveMessage Parse(JObject raw)
        {
            var type = raw?["type"]?.Type == JTokenType.String ? (string)raw["type"] : null;
            switch (type)
            {
                case LiveMessageTypes.AuthSuccess: return new LiveAuthSuccess(raw);
                case LiveMessageTypes.AuthFailed:
                case LiveMessageTypes.AuthError:
                    return new LiveAuthFailure(raw);
                case LiveMessageTypes.EncounterPush:
                    var encounter = raw["encounter"] is JObject e ? OvidJson.ToObject<OvidQuest>(e) : null;
                    if (encounter != null && encounter.EnsureQuestId()) return new EncounterPush(raw, encounter);
                    return new LiveMessage(raw);
                case LiveMessageTypes.QuestUpdate: return new QuestUpdate(raw);
                case LiveMessageTypes.WorldEvent: return new LiveWorldEvent(raw);
                case LiveMessageTypes.ArchetypeUpdate: return new ArchetypeUpdate(raw);
                case LiveMessageTypes.Error: return new LiveServerError(raw);
                default: return new LiveMessage(raw);
            }
        }

        private static PushRejection Rejection(LiveMessage message)
        {
            var enc = message.Raw["encounter"];
            string reason;
            if (enc == null || enc.Type == JTokenType.Null) reason = "null_encounter";
            else if (!(enc is JObject)) reason = "deserialize_failed: encounter isn't an object";
            else reason = "missing_quest_id";
            var questId = (enc as JObject)?["questId"]?.ToString();
            return new PushRejection(message, message.Str("pushId"), string.IsNullOrEmpty(questId) ? null : questId, reason);
        }

        internal static void Raise(Action handler)
        {
            if (handler == null) return;
            foreach (Action h in handler.GetInvocationList())
            {
                try
                {
                    h();
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("A live socket handler threw: " + e);
                }
            }
        }

        internal static void Raise<T>(Action<T> handler, T arg)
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
                    PlaifulLog.Error("A live socket handler threw: " + e);
                }
            }
        }
    }
}
