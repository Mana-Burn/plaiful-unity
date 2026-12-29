using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Who may write a section: its <c>mode</c> in the game's <c>player_state</c> declaration.</summary>
    public enum SectionMode
    {
        /// <summary>The client may write it (checked against the section's schema and size cap): map, quests, loadouts, a saved run.</summary>
        Client,

        /// <summary>It changes only through the game's declared actions, attempts and commits: inventory, spellbook, progression.</summary>
        Server,
    }

    /// <summary>A section's shape.</summary>
    public enum SectionShape
    {
        /// <summary>One JSON value per player.</summary>
        Document,

        /// <summary>One record per item (each with its own id and version), for things that grow.</summary>
        Collection,
    }

    /// <summary>Where the player's state came from.</summary>
    public enum PlayerStateSource
    {
        /// <summary>Downloaded now.</summary>
        Network,

        /// <summary>The copy kept on the device (confirmed current by the server when <see cref="PlayerStateLoad.IsCurrent"/>).</summary>
        Cache,
    }

    /// <summary>Why the player's state changed (<see cref="PlayerStateChange.Reason"/>).</summary>
    public enum PlayerStateChangeReason
    {
        /// <summary>The bundle was read (from the server or the device).</summary>
        Load,

        /// <summary>One section was read again.</summary>
        Refresh,

        /// <summary>The game changed a client section on the device (not saved yet).</summary>
        Local,

        /// <summary>A client section's save was confirmed.</summary>
        Save,

        /// <summary>An action's result.</summary>
        Action,

        /// <summary>An attempt's finish.</summary>
        Attempt,

        /// <summary>A progression commit.</summary>
        Progression,

        /// <summary>A save lost to another write: the server's copy replaced the device's.</summary>
        Conflict,

        /// <summary>The player changed (or signed out): the previous player's state was cleared.</summary>
        Cleared,
    }

    /// <summary>Which sections changed, and why.</summary>
    public sealed class PlayerStateChange
    {
        /// <summary>Creates one.</summary>
        public PlayerStateChange(IReadOnlyList<string> sections, PlayerStateChangeReason reason)
        {
            Sections = sections ?? Array.Empty<string>();
            Reason = reason;
        }

        /// <summary>The sections that changed (empty when only progression did).</summary>
        public IReadOnlyList<string> Sections { get; }

        /// <summary>Why.</summary>
        public PlayerStateChangeReason Reason { get; }

        /// <summary>True when <paramref name="section"/> is among <see cref="Sections"/>.</summary>
        public bool Includes(string section)
        {
            return section != null && Sections.Contains(section);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Reason + ": " + string.Join(", ", Sections);
        }
    }

    /// <summary>One record of a collection section.</summary>
    /// <typeparam name="T">The record's type.</typeparam>
    public sealed class PlayerStateRecord<T>
    {
        /// <summary>Creates one.</summary>
        public PlayerStateRecord(string id, long version, T value)
        {
            Id = id;
            Version = version;
            Value = value;
        }

        /// <summary>The record's id.</summary>
        public string Id { get; }

        /// <summary>Its version (goes up with each write).</summary>
        public long Version { get; }

        /// <summary>Its value.</summary>
        public T Value { get; }
    }

    /// <summary>A copy of one section as the device has it.</summary>
    public sealed class PlayerStateSection
    {
        internal PlayerStateSection(string id, SectionMode mode, SectionShape shape, long version, JToken value, IReadOnlyList<PlayerStateRecord<JToken>> records, bool hasUnsavedChanges)
        {
            Id = id;
            Mode = mode;
            Shape = shape;
            Version = version;
            Value = value;
            Records = records ?? Array.Empty<PlayerStateRecord<JToken>>();
            HasUnsavedChanges = hasUnsavedChanges;
        }

        /// <summary>The section's id.</summary>
        public string Id { get; }

        /// <summary>Who may write it.</summary>
        public SectionMode Mode { get; }

        /// <summary>Its shape.</summary>
        public SectionShape Shape { get; }

        /// <summary>The version the server last confirmed (0 for a section the player doesn't have yet).</summary>
        public long Version { get; }

        /// <summary>A document's value (with the device's unsaved changes, when there are some), or null for a collection.</summary>
        public JToken Value { get; }

        /// <summary>A collection's records, or empty.</summary>
        public IReadOnlyList<PlayerStateRecord<JToken>> Records { get; }

        /// <summary>True when a client section has a change the server hasn't confirmed yet.</summary>
        public bool HasUnsavedChanges { get; }
    }

    /// <summary>What <c>LoadAsync</c> read.</summary>
    public sealed class PlayerStateLoad
    {
        internal PlayerStateLoad(PlayerStateSource source, bool isCurrent, PlaifulError error, string etag, DateTime? fetchedAtUtc, DateTimeOffset? serverTime, long? partVersion, string product, string environment, IReadOnlyList<string> sections)
        {
            Source = source;
            IsCurrent = isCurrent;
            Error = error;
            ETag = etag;
            FetchedAtUtc = fetchedAtUtc;
            ServerTime = serverTime;
            PartVersion = partVersion;
            Product = product;
            Environment = environment;
            Sections = sections ?? Array.Empty<string>();
        }

        /// <summary>Downloaded now, or the copy kept on the device.</summary>
        public PlayerStateSource Source { get; }

        /// <summary>True when the state is the server's current one (downloaded, or the kept copy confirmed with <c>304</c>).</summary>
        public bool IsCurrent { get; }

        /// <summary>Why the server's copy couldn't be read (offline, <c>401</c>, <c>5xx</c>…) when the kept copy was served; else null.</summary>
        public PlaifulError Error { get; }

        /// <summary>The bundle's <c>ETag</c> (<c>"ps-{hash}"</c>), or null.</summary>
        public string ETag { get; }

        /// <summary>When the copy was downloaded (UTC), or null.</summary>
        public DateTime? FetchedAtUtc { get; }

        /// <summary>The server's clock when it answered, or null.</summary>
        public DateTimeOffset? ServerTime { get; }

        /// <summary>The published <c>player_state</c> declaration's version, or null.</summary>
        public long? PartVersion { get; }

        /// <summary>The product the state is for.</summary>
        public string Product { get; }

        /// <summary>The environment the state is for.</summary>
        public string Environment { get; }

        /// <summary>The sections the player has.</summary>
        public IReadOnlyList<string> Sections { get; }
    }

    /// <summary>A save that lost to another write (<c>409 stale_version</c>): the device's value and the server's.</summary>
    public class SectionConflict
    {
        internal SectionConflict(string section, JToken yours, JToken server, long serverVersion, PlaifulError error)
        {
            Section = section;
            YoursJson = yours;
            ServerJson = server;
            ServerVersion = serverVersion;
            Error = error;
        }

        /// <summary>The section.</summary>
        public string Section { get; }

        /// <summary>The value the device tried to save.</summary>
        public JToken YoursJson { get; }

        /// <summary>The server's value, now in the device's copy.</summary>
        public JToken ServerJson { get; }

        /// <summary>The server's version.</summary>
        public long ServerVersion { get; }

        /// <summary>The server's refusal.</summary>
        public PlaifulError Error { get; }
    }

    /// <summary>A save that lost to another write, typed as the saver's section.</summary>
    /// <typeparam name="T">The section's type.</typeparam>
    public sealed class SectionConflict<T> : SectionConflict
    {
        internal SectionConflict(SectionConflict raw, T yours, T server)
            : base(raw.Section, raw.YoursJson, raw.ServerJson, raw.ServerVersion, raw.Error)
        {
            Yours = yours;
            Server = server;
        }

        /// <summary>The value the device tried to save.</summary>
        public T Yours { get; }

        /// <summary>The server's value.</summary>
        public T Server { get; }
    }

    /// <summary>What a player-state, action, attempt or progression call failed with (<see cref="PlayerStateErrors.KindOf"/>).</summary>
    public enum PlayerStateErrorKind
    {
        /// <summary>Not a failure.</summary>
        None,

        /// <summary>No answer, a timeout, or <c>5xx</c>: try again later (an action's request id is kept, so a retry can't run it twice).</summary>
        Unavailable,

        /// <summary>Nobody is signed in, or the token was refused.</summary>
        Unauthorized,

        /// <summary><c>400 invalid_input</c>: an input is wrong (<see cref="PlayerStateErrors.Problems"/>), or the SDK refused to send it.</summary>
        InvalidInput,

        /// <summary><c>404 unknown_action</c>.</summary>
        UnknownAction,

        /// <summary><c>404 unknown_section</c>.</summary>
        UnknownSection,

        /// <summary><c>404 unknown_target</c>: the attempt's target isn't in the game's world data.</summary>
        UnknownTarget,

        /// <summary><c>404 unknown_attempt</c>.</summary>
        UnknownAttempt,

        /// <summary><c>409 stale_version</c>: another write came first (<see cref="PlayerStateErrors.CurrentVersion"/>).</summary>
        StaleVersion,

        /// <summary><c>409 precondition_failed</c>: the player can't do it now (<see cref="PlayerStateErrors.FailedChecks"/>).</summary>
        PreconditionFailed,

        /// <summary><c>409 requirements_not_met</c>: the player doesn't meet the attempt's requirements.</summary>
        RequirementsNotMet,

        /// <summary><c>409 request_reused</c>: the same request id with different inputs.</summary>
        RequestReused,

        /// <summary><c>409 busy</c>: still conflicting after the server's retries. Try again (with the same request id).</summary>
        Busy,

        /// <summary><c>409 not_declared</c>: the game has no <c>player_state</c> part in this environment.</summary>
        NotDeclared,

        /// <summary><c>409 wallet_required</c>: the action charges or grants, but the game's wallet isn't <c>"platform"</c>.</summary>
        WalletRequired,

        /// <summary><c>409 on_cooldown</c>: the target is on cooldown (<see cref="PlayerStateErrors.CooldownUntil"/>).</summary>
        OnCooldown,

        /// <summary><c>409 too_fast</c>: finished before the minigame's minimum time.</summary>
        TooFast,

        /// <summary><c>402 insufficient</c>: not enough to pay (<see cref="PlayerStateErrors.Shortfall"/>). Nothing was spent.</summary>
        Insufficient,

        /// <summary><c>410 attempt_expired</c>.</summary>
        AttemptExpired,

        /// <summary><c>413 too_large</c>: the section is over its size cap.</summary>
        TooLarge,

        /// <summary><c>422 invalid</c>: a client write broke the section's schema (<see cref="PlayerStateErrors.Problems"/>).</summary>
        Invalid,

        /// <summary><c>429 rate_limited</c>: over the action's per-player rate.</summary>
        RateLimited,

        /// <summary><c>429 backstop_reached</c>: the hourly backstop for this kind of reward.</summary>
        BackstopReached,

        /// <summary><c>404 player_state_not_provisioned</c>: the game isn't caught up here (no player-state table).</summary>
        NotProvisioned,

        /// <summary>
        /// <c>409 already_claimed</c>: this claim was paid before (by another request: a retry of the same request id
        /// replays instead). Treat it as done; nothing was paid now (<see cref="PlayerStateErrors.ClaimId"/>).
        /// </summary>
        AlreadyClaimed,

        /// <summary>Anything else.</summary>
        Other,
    }

    /// <summary>What <c>402 insufficient</c> says.</summary>
    public sealed class InsufficientBalance
    {
        internal InsufficientBalance(string kind, long need, long have)
        {
            Kind = kind;
            Need = need;
            Have = have;
        }

        /// <summary>The kind short.</summary>
        public string Kind { get; }

        /// <summary>What it costs.</summary>
        public long Need { get; }

        /// <summary>What the player has.</summary>
        public long Have { get; }
    }

    /// <summary>One problem in an <c>invalid_input</c> or <c>invalid</c> refusal.</summary>
    public sealed class InputProblem
    {
        internal InputProblem(string path, string message)
        {
            Path = path;
            Message = message;
        }

        /// <summary>Where (<c>inputs.target</c>, <c>value.slots[2]</c>), or null.</summary>
        public string Path { get; }

        /// <summary>What's wrong.</summary>
        public string Message { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            return Path != null ? Path + ": " + Message : Message;
        }
    }

    /// <summary>The server's error codes for player state, actions, attempts and progression, and helpers to read them.</summary>
    public static class PlayerStateErrors
    {
        /// <summary><c>400</c>: an input is wrong.</summary>
        public const string InvalidInput = "invalid_input";

        /// <summary><c>404</c>.</summary>
        public const string UnknownAction = "unknown_action";

        /// <summary><c>404</c>.</summary>
        public const string UnknownSection = "unknown_section";

        /// <summary><c>404</c>.</summary>
        public const string UnknownTarget = "unknown_target";

        /// <summary><c>404</c>.</summary>
        public const string UnknownAttempt = "unknown_attempt";

        /// <summary><c>409</c>: another write came first.</summary>
        public const string StaleVersion = "stale_version";

        /// <summary><c>409</c>.</summary>
        public const string PreconditionFailed = "precondition_failed";

        /// <summary><c>409</c>.</summary>
        public const string RequirementsNotMet = "requirements_not_met";

        /// <summary><c>409</c>.</summary>
        public const string RequestReused = "request_reused";

        /// <summary><c>409</c>.</summary>
        public const string Busy = "busy";

        /// <summary><c>409</c>.</summary>
        public const string NotDeclared = "not_declared";

        /// <summary><c>409</c>.</summary>
        public const string WalletRequired = "wallet_required";

        /// <summary><c>409</c>.</summary>
        public const string OnCooldown = "on_cooldown";

        /// <summary><c>409</c>.</summary>
        public const string TooFast = "too_fast";

        /// <summary><c>402</c>.</summary>
        public const string Insufficient = "insufficient";

        /// <summary><c>410</c>.</summary>
        public const string AttemptExpired = "attempt_expired";

        /// <summary><c>413</c>.</summary>
        public const string TooLarge = "too_large";

        /// <summary><c>422</c>.</summary>
        public const string Invalid = "invalid";

        /// <summary><c>429</c>.</summary>
        public const string RateLimited = "rate_limited";

        /// <summary><c>429</c>.</summary>
        public const string BackstopReached = "backstop_reached";

        /// <summary><c>404</c>: no player-state table for the game here.</summary>
        public const string NotProvisioned = "player_state_not_provisioned";

        /// <summary><c>409</c>: the claim was paid before (<c>claim_id</c>).</summary>
        public const string AlreadyClaimed = "already_claimed";

        /// <summary>The SDK refused to send a request as built (nothing was sent).</summary>
        public const string InvalidRequest = "invalid_request";

        /// <summary>A queue on the device is full.</summary>
        public const string OutboxFull = "outbox_full";

        /// <summary>What <paramref name="error"/> means; <see cref="PlayerStateErrorKind.None"/> for null.</summary>
        public static PlayerStateErrorKind KindOf(PlaifulError error)
        {
            if (error == null) return PlayerStateErrorKind.None;
            switch (error.ServerCode)
            {
                case InvalidInput:
                case InvalidRequest:
                    return PlayerStateErrorKind.InvalidInput;
                case UnknownAction: return PlayerStateErrorKind.UnknownAction;
                case UnknownSection: return PlayerStateErrorKind.UnknownSection;
                case UnknownTarget: return PlayerStateErrorKind.UnknownTarget;
                case UnknownAttempt: return PlayerStateErrorKind.UnknownAttempt;
                case StaleVersion: return PlayerStateErrorKind.StaleVersion;
                case PreconditionFailed: return PlayerStateErrorKind.PreconditionFailed;
                case RequirementsNotMet: return PlayerStateErrorKind.RequirementsNotMet;
                case RequestReused: return PlayerStateErrorKind.RequestReused;
                case Busy: return PlayerStateErrorKind.Busy;
                case NotDeclared: return PlayerStateErrorKind.NotDeclared;
                case WalletRequired: return PlayerStateErrorKind.WalletRequired;
                case OnCooldown: return PlayerStateErrorKind.OnCooldown;
                case TooFast: return PlayerStateErrorKind.TooFast;
                case Insufficient: return PlayerStateErrorKind.Insufficient;
                case AttemptExpired: return PlayerStateErrorKind.AttemptExpired;
                case TooLarge: return PlayerStateErrorKind.TooLarge;
                case Invalid: return PlayerStateErrorKind.Invalid;
                case RateLimited: return PlayerStateErrorKind.RateLimited;
                case BackstopReached: return PlayerStateErrorKind.BackstopReached;
                case NotProvisioned: return PlayerStateErrorKind.NotProvisioned;
                case AlreadyClaimed: return PlayerStateErrorKind.AlreadyClaimed;
            }

            switch (error.Code)
            {
                case PlaifulErrorCode.Network:
                case PlaifulErrorCode.Timeout:
                case PlaifulErrorCode.Server:
                    return PlayerStateErrorKind.Unavailable;
                case PlaifulErrorCode.Unauthorized:
                case PlaifulErrorCode.Forbidden:
                    return PlayerStateErrorKind.Unauthorized;
                case PlaifulErrorCode.Insufficient:
                    return PlayerStateErrorKind.Insufficient;
                case PlaifulErrorCode.Throttled:
                    return PlayerStateErrorKind.RateLimited;
            }

            if (error.Status == 413) return PlayerStateErrorKind.TooLarge;
            if (error.Status == 410) return PlayerStateErrorKind.AttemptExpired;
            if (error.Status == 422) return PlayerStateErrorKind.Invalid;
            return PlayerStateErrorKind.Other;
        }

        /// <summary>True for <c>409 stale_version</c>.</summary>
        public static bool IsStaleVersion(PlaifulError error)
        {
            return KindOf(error) == PlayerStateErrorKind.StaleVersion;
        }

        /// <summary>True for <c>402 insufficient</c>.</summary>
        public static bool IsInsufficient(PlaifulError error)
        {
            return KindOf(error) == PlayerStateErrorKind.Insufficient;
        }

        /// <summary>True for <c>409 precondition_failed</c>.</summary>
        public static bool IsPreconditionFailed(PlaifulError error)
        {
            return KindOf(error) == PlayerStateErrorKind.PreconditionFailed;
        }

        /// <summary>True for <c>409 on_cooldown</c>.</summary>
        public static bool IsOnCooldown(PlaifulError error)
        {
            return KindOf(error) == PlayerStateErrorKind.OnCooldown;
        }

        /// <summary>True for <c>409 too_fast</c>.</summary>
        public static bool IsTooFast(PlaifulError error)
        {
            return KindOf(error) == PlayerStateErrorKind.TooFast;
        }

        /// <summary>True for <c>409 already_claimed</c>: the claim was paid before, so the thing is done (nothing paid now).</summary>
        public static bool IsAlreadyClaimed(PlaifulError error)
        {
            return KindOf(error) == PlayerStateErrorKind.AlreadyClaimed;
        }

        /// <summary>True for <c>429</c> (<c>rate_limited</c> or <c>backstop_reached</c>).</summary>
        public static bool IsRateLimited(PlaifulError error)
        {
            var k = KindOf(error);
            return k == PlayerStateErrorKind.RateLimited || k == PlayerStateErrorKind.BackstopReached;
        }

        /// <summary>What <c>402 insufficient</c> says (<c>kind</c>, <c>need</c>, <c>have</c>), or null.</summary>
        public static InsufficientBalance Shortfall(PlaifulError error)
        {
            if (!IsInsufficient(error) || error.Details == null) return null;
            return new InsufficientBalance(JsonRead.Str(Field(error, "kind")), JsonRead.Long(Field(error, "need")) ?? 0, JsonRead.Long(Field(error, "have")) ?? 0);
        }

        /// <summary>The checks <c>409 precondition_failed</c> (or <c>requirements_not_met</c>) names (<c>failed</c>), or empty.</summary>
        public static IReadOnlyList<string> FailedChecks(PlaifulError error)
        {
            var list = new List<string>();
            var failed = Field(error, "failed");
            if (failed is JArray a)
            {
                foreach (var t in a) Add(list, t);
            }
            else if (failed != null)
            {
                Add(list, failed);
            }

            return list;
        }

        /// <summary>When the cooldown in <c>409 on_cooldown</c> ends (<c>until</c>, the server's clock), or null.</summary>
        public static DateTimeOffset? CooldownUntil(PlaifulError error)
        {
            return PlayerStateJson.Time(Field(error, "until") ?? Field(error, "cooldown_until"));
        }

        /// <summary>When a <c>409 too_fast</c> attempt can be finished (<c>finish_after</c>, the server's clock), or null.</summary>
        public static DateTimeOffset? FinishAfter(PlaifulError error)
        {
            return PlayerStateJson.Time(Field(error, "finish_after"));
        }

        /// <summary>The server's version in <c>409 stale_version</c> (<c>current_version</c>), or null.</summary>
        public static long? CurrentVersion(PlaifulError error)
        {
            return JsonRead.Long(Field(error, "current_version"));
        }

        /// <summary>The claim <c>409 already_claimed</c> names (<c>claim_id</c>), or null.</summary>
        public static string ClaimId(PlaifulError error)
        {
            return JsonRead.Str(Field(error, "claim_id"));
        }

        /// <summary>The problems in <c>400 invalid_input</c> or <c>422 invalid</c> (<c>errors: [{path, message}]</c>), or empty.</summary>
        public static IReadOnlyList<InputProblem> Problems(PlaifulError error)
        {
            var list = new List<InputProblem>();
            if (!(Field(error, "errors") is JArray a)) return list;
            foreach (var t in a)
            {
                if (t is JObject o) list.Add(new InputProblem(JsonRead.Str(o, "path"), JsonRead.Str(o, "message") ?? o.ToString(Formatting.None)));
                else if (t != null && t.Type == JTokenType.String) list.Add(new InputProblem(null, (string)t));
            }

            return list;
        }

        /// <summary>
        /// A refusal's field: at the top of the error body (<c>{error, message, kind, need, have}</c>, as the server answers
        /// now), else under <c>extra</c> (<c>{error, message, extra: {…}}</c>, as it answered before).
        /// </summary>
        private static JToken Field(PlaifulError error, string name)
        {
            var d = error?.Details;
            if (d == null) return null;
            var t = d[name];
            if (t != null && t.Type != JTokenType.Null) return t;
            t = (d["extra"] as JObject)?[name];
            return t != null && t.Type != JTokenType.Null ? t : null;
        }

        internal static PlaifulError InvalidRequestError(string message)
        {
            return new PlaifulError(PlaifulErrorCode.BadRequest, 0, InvalidRequest, message);
        }

        internal static PlaifulError NotSignedIn(string what)
        {
            return new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in: " + what + " is the signed-in player's.");
        }

        internal static PlaifulError Missing()
        {
            return PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config.");
        }

        /// <summary>
        /// True when a request that failed this way may have reached the server, or may pass if sent again: no answer,
        /// a timeout, <c>5xx</c>, <c>429</c>, <c>409 busy</c>, or a cancellation.
        /// </summary>
        internal static bool MayPass(PlaifulError e)
        {
            return e.IsTransient || e.Code == PlaifulErrorCode.Cancelled || e.ServerCode == Busy;
        }

        private static void Add(List<string> list, JToken t)
        {
            if (t == null) return;
            if (t.Type == JTokenType.String)
            {
                list.Add((string)t);
                return;
            }

            if (t is JObject o)
            {
                var name = JsonRead.Str(o, "check") ?? JsonRead.Str(o, "id") ?? JsonRead.Str(o, "type");
                list.Add(name ?? o.ToString(Formatting.None));
                return;
            }

            list.Add(t.ToString(Formatting.None));
        }
    }
}
