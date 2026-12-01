using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>The server's error codes for THESPIS, and the ones the SDK sets.</summary>
    public static class ThespisErrors
    {
        /// <summary>The SDK refused to send a line or a reset as built (nothing was sent).</summary>
        public const string InvalidRequest = "invalid_request";

        /// <summary>The server's <c>error</c> frame named no code.</summary>
        public const string ServerError = "thespis_error";

        /// <summary>The live socket dropped while the reply was coming.</summary>
        public const string Disconnected = "disconnected";

        /// <summary>The live socket isn't connected (connect <c>Plaiful.Live</c> first), or it closed.</summary>
        public const string NotConnected = "not_connected";

        /// <summary>The game's own cap on lines per session (<see cref="ThespisChatOptions.MaxLinesPerSession"/>).</summary>
        public const string LineCap = "line_cap";

        /// <summary>
        /// The server's cap on a player's lines per hour (an <c>error</c> frame with <c>code: "throttled"</c> and
        /// <c>retryAfterS</c>): <see cref="PlaifulErrorCode.Throttled"/>.
        /// </summary>
        public const string ServerLineCap = "throttled";

        /// <summary>A local turn the server dropped, with no fallback to the server.</summary>
        public const string LocalDeclined = "local_declined";

        /// <summary><c>400</c> from reset-threads: the body or an id is wrong.</summary>
        public const string InvalidPersonaIds = "invalid_persona_ids";

        /// <summary><c>404</c> from reset-threads: THESPIS isn't turned on for the product.</summary>
        public const string NotProvisioned = "thespis_not_provisioned";

        /// <summary><c>503</c> from reset-threads: the product's API isn't set up here (usually no game Firebase project yet).</summary>
        public const string NotConfigured = "thespis_not_configured";

        internal static PlaifulError Invalid(string message)
        {
            return new PlaifulError(PlaifulErrorCode.BadRequest, 0, InvalidRequest, message);
        }
    }

    /// <summary>Builds and checks the frames a game sends THESPIS, exactly as the server reads them.</summary>
    public static class ThespisMessages
    {
        /// <summary>The only engine a game may chat with.</summary>
        public const string EngineId = "thespis";

        /// <summary>The largest <c>situationOverride</c> the server takes, in characters of JSON.</summary>
        public const int MaxSituationOverrideChars = 32 * 1024;

        /// <summary>The most characters reset-threads takes at once.</summary>
        public const int MaxResetIds = 50;

        private static readonly Regex Id = new Regex("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal)
        {
            "action", "engineId", "product", "playerId", "userId", "personaId", "situationId", "message", "event",
            "liveState", "situationOverride", "personaOverride", "freshContext", "generation", "release", "turnId", "stream",
        };

        /// <summary>True for a persona or situation id the server accepts: 1 to 64 letters, digits, <c>_</c> or <c>-</c>.</summary>
        public static bool IsValidId(string id)
        {
            return id != null && Id.IsMatch(id);
        }

        /// <summary>
        /// <c>{ action: "sendMessage", engineId: "thespis", product, personaId, situationId?, userId, message, event?,
        /// liveState?, situationOverride?, freshContext?, generation?, release?, turnId, stream? }</c>, or the reason it
        /// can't be sent. <c>turnId</c> is <see cref="ThespisSayOptions.TurnId"/>, or a new one; every frame of the reply
        /// carries it back. <c>stream: true</c> (<see cref="ThespisSayOptions.Stream"/>) asks for the reply word by word.
        /// </summary>
        /// <param name="personaId">The character.</param>
        /// <param name="message">The player's line (empty for a world event with <see cref="ThespisSayOptions.Event"/>).</param>
        /// <param name="options">The rest of the line.</param>
        /// <param name="product">The product the socket authenticated with.</param>
        /// <param name="uid">The player's Firebase uid (memory, mood and reset are keyed by it).</param>
        /// <param name="maxMessageChars">The game's cap on a line's length; 0 for none.</param>
        public static PlaifulResult<JObject> SendMessage(string personaId, string message, ThespisSayOptions options, string product, string uid, int maxMessageChars)
        {
            options = options ?? new ThespisSayOptions();
            if (!IsValidId(personaId)) return Fail("personaId must be 1 to 64 letters, digits, _ or - (the id your team gave the character).");
            if (options.SituationId != null && !IsValidId(options.SituationId)) return Fail("situationId must be 1 to 64 letters, digits, _ or -.");
            if (options.TurnId != null && !IsValidId(options.TurnId)) return Fail("TurnId must be 1 to 64 letters, digits, _ or -.");
            message = message ?? string.Empty;
            if (message.Trim().Length == 0 && string.IsNullOrWhiteSpace(options.Event)) return Fail("A line needs the player's words, or an Event (narration) for the character to react to.");
            if (maxMessageChars > 0 && message.Length > maxMessageChars) return Fail("The line is " + message.Length + " characters; the game's cap is " + maxMessageChars + ".");
            if (options.LiveState?.Task != null)
            {
                var problem = options.LiveState.Task.Problem();
                if (problem != null) return Fail("The guided task would be dropped by the server: " + problem + ".");
            }

            if (options.SituationOverride != null && options.SituationOverride.Type != JTokenType.Null &&
                options.SituationOverride.ToString(Formatting.None).Length > MaxSituationOverrideChars)
            {
                return Fail("The situationOverride is over 32 KB.");
            }

            if (options.LocalRelease != null && !Regex.IsMatch(options.LocalRelease, "^[a-z0-9][a-z0-9.\\-]{2,120}$", RegexOptions.CultureInvariant))
            {
                return Fail("LocalRelease isn't a release id.");
            }

            if (string.IsNullOrEmpty(product)) return PlaifulResult<JObject>.Failure(PlaifulError.NotConfigured("No productId in the config: chat goes to the product's characters."));
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<JObject>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in: a character remembers the signed-in player."));

            var o = new JObject();
            if (options.Extra != null)
            {
                foreach (var p in options.Extra.Properties())
                {
                    if (!Reserved.Contains(p.Name)) o[p.Name] = p.Value.DeepClone();
                }
            }

            o["action"] = LiveActions.SendMessage;
            o["engineId"] = EngineId;
            o["product"] = product;
            o["personaId"] = personaId;
            if (options.SituationId != null) o["situationId"] = options.SituationId;
            o["userId"] = uid; // the Firebase uid: memory, mood and reset-threads are keyed by it
            o["message"] = message;
            if (!string.IsNullOrWhiteSpace(options.Event)) o["event"] = options.Event;
            if (options.LiveState != null) o["liveState"] = options.LiveState.ToJson();
            if (options.SituationOverride != null && options.SituationOverride.Type != JTokenType.Null) o["situationOverride"] = options.SituationOverride.DeepClone();
            if (options.FreshContext) o["freshContext"] = true;
            o["turnId"] = options.TurnId ?? NewTurnId();
            if (options.Stream) o["stream"] = true;
            if (options.LocalRelease != null)
            {
                o["generation"] = "local";
                o["release"] = options.LocalRelease;
            }

            return PlaifulResult<JObject>.Success(o, 0);
        }

        /// <summary>The same line without local generation: what's sent again after <c>localDeclined</c>.</summary>
        public static JObject WithoutLocal(JObject sendMessage)
        {
            var o = (JObject)sendMessage.DeepClone();
            o.Remove("generation");
            o.Remove("release");
            return o;
        }

        /// <summary><c>{ action: "localGenerateResult", turnId, text, candidates?, totalMs?, firstMs? }</c>, or <c>{ turnId, failed }</c>.</summary>
        public static JObject LocalGenerateResult(string turnId, LocalGenerateReply reply)
        {
            var o = new JObject { ["action"] = LiveActions.LocalGenerateResult, ["turnId"] = turnId };
            if (reply == null || reply.Failed != null || string.IsNullOrWhiteSpace(reply.Text))
            {
                o["failed"] = LocalGenerateReply.CleanCode(reply?.Failed ?? (reply == null ? "no_reply" : "empty_reply"));
                return o;
            }

            o["text"] = reply.Text;
            if (reply.Candidates != null && reply.Candidates.Count > 0) o["candidates"] = new JArray(reply.Candidates.Where(c => c != null).Take(8).Cast<object>().ToArray());
            if (reply.TotalMs.HasValue && reply.TotalMs.Value >= 0) o["totalMs"] = reply.TotalMs.Value;
            if (reply.FirstMs.HasValue && reply.FirstMs.Value >= 0) o["firstMs"] = reply.FirstMs.Value;
            return o;
        }

        /// <summary>The ids for reset-threads, de-duplicated, or the reason they can't be sent (1 to 50 valid ids).</summary>
        public static PlaifulResult<IReadOnlyList<string>> ResetIds(IEnumerable<string> personaIds)
        {
            if (personaIds == null) return PlaifulResult<IReadOnlyList<string>>.Failure(ThespisErrors.Invalid("Name the characters to reset."));
            var ids = new List<string>();
            foreach (var id in personaIds)
            {
                if (!IsValidId(id)) return PlaifulResult<IReadOnlyList<string>>.Failure(ThespisErrors.Invalid("\"" + id + "\" isn't a persona id (1 to 64 letters, digits, _ or -)."));
                if (!ids.Contains(id)) ids.Add(id);
            }

            if (ids.Count == 0) return PlaifulResult<IReadOnlyList<string>>.Failure(ThespisErrors.Invalid("Name at least one character to reset."));
            if (ids.Count > MaxResetIds) return PlaifulResult<IReadOnlyList<string>>.Failure(ThespisErrors.Invalid("Reset at most " + MaxResetIds + " characters at once."));
            return PlaifulResult<IReadOnlyList<string>>.Success(ids, 0);
        }

        /// <summary>An <c>error</c> frame as an error: <c>server</c>, with the frame's <c>code</c> (else <see cref="ThespisErrors.ServerError"/>).</summary>
        public static PlaifulError ErrorFrom(LiveMessage frame)
        {
            var text = frame?.Str("error") ?? frame?.Str("message") ?? "THESPIS couldn't answer.";
            var code = frame?.Str("code") ?? ThespisErrors.ServerError;
            // The server's hourly cap on the player's lines: wait retryAfterS, don't send the line again at once.
            var kind = code == ThespisErrors.ServerLineCap ? PlaifulErrorCode.Throttled : PlaifulErrorCode.Server;
            return new PlaifulError(kind, 0, code, text, frame?.Raw);
        }

        /// <summary>A new turn id: 32 hex digits.</summary>
        public static string NewTurnId()
        {
            return Guid.NewGuid().ToString("N");
        }

        private static PlaifulResult<JObject> Fail(string message)
        {
            return PlaifulResult<JObject>.Failure(ThespisErrors.Invalid(message));
        }
    }

    /// <summary>
    /// The server's request to write a reply on the player's machine (<c>localGenerate</c>): the exact Ollama
    /// <c>/api/chat</c> body for a registered release, how many candidates to write and how to pick one, and the live
    /// board's readings. Text only: no tools and no world-state delta.
    /// </summary>
    public sealed class LocalGenerateRequest
    {
        private readonly Action<string> _stream;

        /// <summary>Reads the frame.</summary>
        public LocalGenerateRequest(JObject frame, Action<string> stream = null)
        {
            Raw = frame ?? new JObject();
            _stream = stream;
            TurnId = JsonRead.Str(Raw, "turnId");
            Release = JsonRead.Str(Raw, "release");
            Request = JsonRead.Obj(Raw, "request") ?? new JObject();
            var bestOf = JsonRead.Obj(Raw, "bestOf");
            BestOf = Math.Max(1, Math.Min(8, JsonRead.Int(bestOf, "n", 1)));
            Prefer = bestOf?["prefer"]?.DeepClone();
            Kind = JsonRead.Str(Raw, "kind");
            var readings = new List<JObject>();
            if (Raw["readings"] is JArray a)
            {
                foreach (var r in a)
                {
                    if (r is JObject ro) readings.Add(ro);
                }
            }

            Readings = readings;
        }

        /// <summary>The parked turn's id (sent back with the result).</summary>
        public string TurnId { get; }

        /// <summary>The release whose request this is.</summary>
        public string Release { get; }

        /// <summary>The Ollama <c>/api/chat</c> body (model, messages, options, <c>stream: true</c>); llama-server games translate it.</summary>
        public JObject Request { get; }

        /// <summary>How many candidates to write (1 to 8); keep one.</summary>
        public int BestOf { get; }

        /// <summary>How to pick: <c>"shortest"</c>, <c>"board"</c>, or <c>{ byKind: { kind: rule }, default: rule }</c>.</summary>
        public JToken Prefer { get; }

        /// <summary>The moment's kind for a per-kind <see cref="Prefer"/>, or null (use its default).</summary>
        public string Kind { get; }

        /// <summary>The live board's readings (<c>{ value, status?, trend? }</c>), for the "board" preference.</summary>
        public IReadOnlyList<JObject> Readings { get; }

        /// <summary>The frame as the server sent it.</summary>
        public JObject Raw { get; }

        /// <summary>Shows text as it's written (raises the turn's <c>Chunk</c>). Optional; any thread.</summary>
        public void Stream(string text)
        {
            if (!string.IsNullOrEmpty(text)) _stream?.Invoke(text);
        }
    }

    /// <summary>What the game's machine wrote for a <see cref="LocalGenerateRequest"/>.</summary>
    public sealed class LocalGenerateReply
    {
        /// <summary>The line kept (at most 600 characters and 60 words, no links or markup: the server checks).</summary>
        public string Text { get; set; }

        /// <summary>Every candidate written, for the server's record (at most 8).</summary>
        public IList<string> Candidates { get; set; }

        /// <summary>How long it took in all, in milliseconds.</summary>
        public long? TotalMs { get; set; }

        /// <summary>How long until the first token, in milliseconds.</summary>
        public long? FirstMs { get; set; }

        /// <summary>
        /// Set when the machine couldn't write it (<c>no_model</c>, <c>crashed</c>, <c>too_slow</c>: lower-case letters,
        /// digits and <c>_</c>): the server drops the turn and the line goes again to the server.
        /// </summary>
        public string Failed { get; set; }

        /// <summary>A written line.</summary>
        public static LocalGenerateReply Ok(string text, IList<string> candidates = null, long? totalMs = null, long? firstMs = null)
        {
            return new LocalGenerateReply { Text = text, Candidates = candidates, TotalMs = totalMs, FirstMs = firstMs };
        }

        /// <summary>A line the machine couldn't write.</summary>
        public static LocalGenerateReply Fail(string code)
        {
            return new LocalGenerateReply { Failed = CleanCode(code) };
        }

        internal static string CleanCode(string code)
        {
            return code != null && Regex.IsMatch(code, "^[a-z0-9_]{1,40}$", RegexOptions.CultureInvariant) ? code : "failed";
        }
    }

    /// <summary>Writes a THESPIS reply on the player's machine (Ollama, llama-server, an on-device model).</summary>
    /// <param name="request">The server's request.</param>
    /// <param name="cancellationToken">Cancelled when the player gives up on the line.</param>
    public delegate Task<LocalGenerateReply> LocalGenerator(LocalGenerateRequest request, CancellationToken cancellationToken);
}
