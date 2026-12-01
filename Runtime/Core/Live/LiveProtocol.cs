using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>The actions a game client sends on the live socket (PRISM's WebSocket).</summary>
    public static class LiveActions
    {
        /// <summary>The handshake: binds the socket to the product and the player.</summary>
        public const string Authenticate = "authenticate";

        /// <summary>The heartbeat; the server answers <c>pong</c>.</summary>
        public const string Ping = "ping";

        /// <summary>Receipt of a push, sent before the push is handled.</summary>
        public const string AckPush = "ackPush";

        /// <summary>A push the client couldn't apply.</summary>
        public const string NackPush = "nackPush";

        /// <summary>The game's current state; OVID checks for interstitial pushes on each one.</summary>
        public const string ReportState = "reportState";

        /// <summary>A chat line to a character (THESPIS).</summary>
        public const string SendMessage = "sendMessage";

        /// <summary>The reply a game wrote on the player's machine for a <c>localGenerate</c> request (or <c>failed</c>).</summary>
        public const string LocalGenerateResult = "localGenerateResult";
    }

    /// <summary>The <c>type</c> of the frames the server sends a game client.</summary>
    public static class LiveMessageTypes
    {
        /// <summary>The handshake was accepted.</summary>
        public const string AuthSuccess = "auth_success";

        /// <summary>The handshake was refused; <c>error</c> says why (<see cref="LiveAuthErrors"/>).</summary>
        public const string AuthFailed = "auth_failed";

        /// <summary>One later message was refused (for example chat before a verified handshake).</summary>
        public const string AuthError = "auth_error";

        /// <summary>The answer to <c>ping</c>.</summary>
        public const string Pong = "pong";

        /// <summary>An interstitial encounter for the player: the full quest definition.</summary>
        public const string EncounterPush = "encounter_push";

        /// <summary>A quest notification. OVID doesn't send it today; reserved.</summary>
        public const string QuestUpdate = "quest_update";

        /// <summary>A world notification. OVID doesn't send it today; reserved.</summary>
        public const string WorldEvent = "world_event";

        /// <summary>The player's archetype changed. Not sent today; reserved.</summary>
        public const string ArchetypeUpdate = "archetype_update";

        /// <summary>A server error for one message.</summary>
        public const string Error = "error";

        /// <summary>A chat reply's progress (<c>thinking</c>, <c>searching</c>, <c>generating</c>) and a line to show.</summary>
        public const string Status = "status";

        /// <summary>A piece of a chat reply's text.</summary>
        public const string Chunk = "chunk";

        /// <summary>The chat reply is done: <c>fullResponse</c>, and for THESPIS <c>delta</c>, <c>thespisState</c>, <c>taskJudgment</c>.</summary>
        public const string Complete = "complete";

        /// <summary>The text streamed so far is withdrawn (the server is starting the reply again).</summary>
        public const string StreamReset = "stream_reset";

        /// <summary>A world-state delta outside <c>complete</c>.</summary>
        public const string StateDelta = "state_delta";

        /// <summary>THESPIS asks the game to write the reply on the player's machine (a <c>generation: "local"</c> line).</summary>
        public const string LocalGenerate = "localGenerate";

        /// <summary>The server dropped a local turn the game couldn't write; the line goes again without <c>generation</c>.</summary>
        public const string LocalDeclined = "localDeclined";
    }

    /// <summary>The <c>error</c> values of <c>auth_failed</c> and <c>auth_error</c> frames.</summary>
    public static class LiveAuthErrors
    {
        /// <summary>The token didn't verify against the product's Firebase project: refresh it once and authenticate again.</summary>
        public const string InvalidToken = "invalid_token";

        /// <summary>No token, and the product is gated: get a fresh token and authenticate again once.</summary>
        public const string AuthTokenRequired = "auth_token_required";

        /// <summary>The account isn't on the access list, or the product is closed: show the access screen.</summary>
        public const string NotApproved = "not_approved";

        /// <summary>The product is gated but has no Firebase project recorded in this environment (a setup error).</summary>
        public const string AccessNotConfigured = "access_not_configured";

        /// <summary>
        /// The handshake named no product and its token didn't tell one (once the server's socket check enforces). The
        /// SDK always sends the config's product, so this means the config has none: a setup error.
        /// </summary>
        public const string ProductRequired = "product_required";

        /// <summary>The handshake's player id isn't the token's uid (once the server's socket check enforces): a client bug.</summary>
        public const string PlayerMismatch = "player_mismatch";

        /// <summary>A chat message before a verified handshake: authenticate again with a fresh token.</summary>
        public const string AuthRequired = "auth_required";

        /// <summary>Chat to an engine a game may not reach.</summary>
        public const string EngineNotAllowed = "engine_not_allowed";

        /// <summary>A game sent <c>personaOverride</c> (the CMS Tuning Studio's alone).</summary>
        public const string PersonaOverrideNotAllowed = "persona_override_not_allowed";

        /// <summary>A <c>situationOverride</c> over 32 KB.</summary>
        public const string SituationOverrideTooLarge = "situation_override_too_large";

        /// <summary>True for the errors a fresh token may cure (one refresh, one more handshake).</summary>
        public static bool IsTokenProblem(string error)
        {
            return error == InvalidToken || error == AuthTokenRequired || error == AuthRequired;
        }
    }

    /// <summary>The game states OVID's interstitial phases read from <c>reportState</c>.</summary>
    public static class GameStates
    {
        /// <summary>On the road: the outbound and return phases fire only in this state.</summary>
        public const string Traveling = "traveling";

        /// <summary>In a fight.</summary>
        public const string InCombat = "in_combat";

        /// <summary>Doing nothing in particular.</summary>
        public const string Idle = "idle";

        /// <summary>In a settlement.</summary>
        public const string InTown = "in_town";
    }

    /// <summary>A point on the game's map, for <see cref="GameStateReport.Position"/>.</summary>
    [Preserve]
    public sealed class LivePosition
    {
        /// <summary>Creates a position.</summary>
        public LivePosition(double x, double y)
        {
            X = x;
            Y = y;
        }

        /// <summary>The x coordinate.</summary>
        public double X { get; }

        /// <summary>The y coordinate.</summary>
        public double Y { get; }
    }

    /// <summary>
    /// What <c>reportState</c> tells the server. OVID checks for interstitial pushes on each report, and only when
    /// <see cref="ActiveQuests"/> is non-empty. Send one on every game-state change.
    /// </summary>
    public sealed class GameStateReport
    {
        /// <summary>The state: one of <see cref="GameStates"/>, or the game's own word.</summary>
        public string State { get; set; } = GameStates.Idle;

        /// <summary>The ids of the quests the player has active (the quests interstitials hang off).</summary>
        public IList<string> ActiveQuests { get; set; } = new List<string>();

        /// <summary>The player's position on the map, or null.</summary>
        public LivePosition Position { get; set; }

        /// <summary>The biome the player is in, or null.</summary>
        public string CurrentBiome { get; set; }

        /// <summary>The region the player is in, or null.</summary>
        public string Kingdom { get; set; }

        /// <summary>Where the player is travelling to (any JSON object), or null.</summary>
        public JObject TravelDestination { get; set; }

        /// <summary>A copy (the lists and objects copied too).</summary>
        public GameStateReport Clone()
        {
            return new GameStateReport
            {
                State = State,
                ActiveQuests = new List<string>(ActiveQuests ?? Array.Empty<string>()),
                Position = Position,
                CurrentBiome = CurrentBiome,
                Kingdom = Kingdom,
                TravelDestination = (JObject)TravelDestination?.DeepClone(),
            };
        }
    }

    /// <summary>Builds the frames a game client sends, exactly as the server reads them.</summary>
    public static class LiveMessages
    {
        /// <summary>
        /// The socket's address: <c>{prismWsUrl}?playerId={uid}&amp;clientType=game</c>.
        /// </summary>
        /// <exception cref="ArgumentException">The URL or uid is empty.</exception>
        public static string ConnectUrl(string prismWsUrl, string playerId)
        {
            var url = ConfigValues.CleanUrl(prismWsUrl);
            if (url == null) throw new ArgumentException("The live socket URL is empty.", nameof(prismWsUrl));
            if (string.IsNullOrEmpty(playerId)) throw new ArgumentException("The player id is empty.", nameof(playerId));
            var sep = url.IndexOf('?') >= 0 ? "&" : "?";
            return url + sep + "playerId=" + Uri.EscapeDataString(playerId) + "&clientType=game";
        }

        /// <summary>
        /// <c>{ action: "authenticate", playerId, product, sessionToken, clientVersion, clientType: "game" }</c>. The
        /// server binds the socket to <paramref name="product"/> and the player here; with a gated product it verifies
        /// <paramref name="sessionToken"/> and uses the token's uid.
        /// </summary>
        public static JObject Authenticate(string playerId, string product, string sessionToken, string clientVersion)
        {
            var o = new JObject
            {
                ["action"] = LiveActions.Authenticate,
                ["playerId"] = playerId,
                ["product"] = product,
                ["sessionToken"] = sessionToken,
                ["clientType"] = "game",
            };
            if (!string.IsNullOrEmpty(clientVersion)) o["clientVersion"] = clientVersion;
            return o;
        }

        /// <summary><c>{ action: "ping" }</c>.</summary>
        public static JObject Ping()
        {
            return new JObject { ["action"] = LiveActions.Ping };
        }

        /// <summary><c>{ action: "ackPush", pushId, playerId, questId, product }</c>: sent before the push is handled.</summary>
        public static JObject AckPush(string pushId, string playerId, string questId, string product)
        {
            var o = new JObject { ["action"] = LiveActions.AckPush, ["pushId"] = pushId, ["playerId"] = playerId };
            if (!string.IsNullOrEmpty(questId)) o["questId"] = questId;
            o["product"] = product;
            return o;
        }

        /// <summary>
        /// <c>{ action: "nackPush", pushId, playerId, questId, reason, product }</c>. Without <c>questId</c> the server
        /// only logs it.
        /// </summary>
        public static JObject NackPush(string pushId, string playerId, string questId, string reason, string product)
        {
            var o = new JObject { ["action"] = LiveActions.NackPush, ["pushId"] = pushId, ["playerId"] = playerId };
            if (!string.IsNullOrEmpty(questId)) o["questId"] = questId;
            o["reason"] = string.IsNullOrEmpty(reason) ? "unknown" : reason;
            o["product"] = product;
            return o;
        }

        /// <summary><c>{ action: "reportState", playerId, product, state, activeQuests, position?, currentBiome?, kingdom?, travelDestination? }</c>.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="report"/> is null.</exception>
        public static JObject ReportState(GameStateReport report, string playerId, string product)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            var active = new JArray();
            foreach (var q in report.ActiveQuests ?? Array.Empty<string>())
            {
                if (!string.IsNullOrEmpty(q)) active.Add(q);
            }

            var o = new JObject
            {
                ["action"] = LiveActions.ReportState,
                ["playerId"] = playerId,
                ["product"] = product,
                ["state"] = string.IsNullOrEmpty(report.State) ? GameStates.Idle : report.State,
                ["activeQuests"] = active,
            };
            if (report.Position != null) o["position"] = new JObject { ["x"] = report.Position.X, ["y"] = report.Position.Y };
            if (!string.IsNullOrEmpty(report.CurrentBiome)) o["currentBiome"] = report.CurrentBiome;
            if (!string.IsNullOrEmpty(report.Kingdom)) o["kingdom"] = report.Kingdom;
            if (report.TravelDestination != null) o["travelDestination"] = report.TravelDestination.DeepClone();
            return o;
        }
    }
}
