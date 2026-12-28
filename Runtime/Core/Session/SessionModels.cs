using System;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>The session routes' error codes (<see cref="PlaifulError.ServerCode"/>), and helpers to read them.</summary>
    public static class SessionErrors
    {
        /// <summary><c>409</c> on a claim: another device holds a live lease. Ask the player; claim with takeover to play here. <see cref="LastSeenSeconds"/> says how long ago that device was seen.</summary>
        public const string AlreadyActive = "session_already_active";

        /// <summary><c>429</c> on a claim: 5 takeovers in the hour already. <see cref="RetryAfterSeconds"/> says when the player can try again.</summary>
        public const string TakeoverRateLimited = "session_takeover_rate_limited";

        /// <summary><c>409</c> on a heartbeat: another device took the lease. Leave the game.</summary>
        public const string Superseded = "session_superseded";

        /// <summary><c>404</c> on a heartbeat: no lease (released, or cleared). Claim again.</summary>
        public const string NotFound = "session_not_found";

        /// <summary><c>404</c>: the game has no sessions table in this environment yet (its provisioning isn't caught up to v24).</summary>
        public const string NotProvisioned = "sessions_not_provisioned";

        /// <summary><c>503</c>: the game's gateway isn't set up for sessions here (no game Firebase project).</summary>
        public const string Unconfigured = "session_unconfigured";

        /// <summary><c>400</c>: a field was refused (<c>field</c>: <c>device_id</c>, <c>session_id</c> or <c>body</c>).</summary>
        public const string InvalidRequest = "invalid_request";

        /// <summary>True for <c>409 session_already_active</c>.</summary>
        public static bool IsAlreadyActive(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.Conflict && error.ServerCode == AlreadyActive;
        }

        /// <summary>True for <c>429 session_takeover_rate_limited</c>.</summary>
        public static bool IsTakeoverRateLimited(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.Throttled && error.ServerCode == TakeoverRateLimited;
        }

        /// <summary>True for <c>409 session_superseded</c>.</summary>
        public static bool IsSuperseded(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.Conflict && error.ServerCode == Superseded;
        }

        /// <summary>True for <c>404 session_not_found</c>.</summary>
        public static bool IsNotFound(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.NotFound && error.ServerCode == NotFound;
        }

        /// <summary>True for <c>404 sessions_not_provisioned</c>.</summary>
        public static bool IsNotProvisioned(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.NotFound && error.ServerCode == NotProvisioned;
        }

        /// <summary>With <c>409 session_already_active</c>: how long ago the other device was seen (in 10 s steps), or null.</summary>
        public static int? LastSeenSeconds(PlaifulError error)
        {
            return IsAlreadyActive(error) ? IntOf(error.Details, "last_seen_seconds") : null;
        }

        /// <summary>With <c>429 session_takeover_rate_limited</c>: seconds until a takeover is allowed again, or null.</summary>
        public static int? RetryAfterSeconds(PlaifulError error)
        {
            return IsTakeoverRateLimited(error) ? IntOf(error.Details, "retry_after_seconds") : null;
        }

        private static int? IntOf(JObject o, string name)
        {
            var n = JsonRead.Num(o, name);
            return n.HasValue ? (int?)(int)Math.Max(0, Math.Round(n.Value)) : null;
        }
    }

    /// <summary>Where the player's session lease is, on this device.</summary>
    public enum SessionState
    {
        /// <summary>No lease: not claimed yet, released, or the player changed.</summary>
        None,

        /// <summary>This device holds the lease; the heartbeat keeps it.</summary>
        Active,

        /// <summary>Another device took the lease (<c>session_superseded</c>). Stop writing and leave the game; claim with takeover to play here again.</summary>
        Superseded,

        /// <summary>The lease was gone and couldn't be claimed back (another device has it, takeovers are rate limited, or the game has no sessions here).</summary>
        Lost,
    }

    /// <summary>A lease this device holds, from <c>POST /game/session/claim</c>.</summary>
    public sealed class SessionLease
    {
        /// <summary>The heartbeat interval when the server sends none (Mana Burn's, the platform's default).</summary>
        public static readonly TimeSpan DefaultHeartbeatInterval = TimeSpan.FromSeconds(30);

        /// <summary>The stale window when the server sends none.</summary>
        public static readonly TimeSpan DefaultStaleAfter = TimeSpan.FromSeconds(120);

        /// <summary>Creates one.</summary>
        public SessionLease(string sessionId, TimeSpan heartbeatInterval, TimeSpan staleAfter, DateTimeOffset? serverTime, bool tookOver)
        {
            SessionId = sessionId;
            HeartbeatInterval = heartbeatInterval;
            StaleAfter = staleAfter;
            ServerTime = serverTime;
            TookOver = tookOver;
        }

        /// <summary>The lease's id (sent with each heartbeat and the release).</summary>
        public string SessionId { get; }

        /// <summary>How often to heartbeat (the server's; it may change it with a heartbeat's answer).</summary>
        public TimeSpan HeartbeatInterval { get; }

        /// <summary>How long without a heartbeat before the lease is free for any device.</summary>
        public TimeSpan StaleAfter { get; }

        /// <summary>The server's clock at the claim, or null.</summary>
        public DateTimeOffset? ServerTime { get; }

        /// <summary>True when the claim asked for a takeover.</summary>
        public bool TookOver { get; }

        internal static SessionLease Read(JToken t, bool takeover)
        {
            return new SessionLease(
                JsonRead.Str(t, "session_id"),
                SessionTiming.Interval(JsonRead.Num(t, "heartbeat_interval_seconds")) ?? DefaultHeartbeatInterval,
                SessionTiming.Seconds(JsonRead.Num(t, "stale_after_seconds"), 15, 3600) ?? DefaultStaleAfter,
                SessionTiming.Time(JsonRead.Num(t, "server_time")),
                takeover);
        }
    }

    /// <summary>A heartbeat's answer.</summary>
    public sealed class SessionHeartbeat
    {
        /// <summary>Creates one.</summary>
        public SessionHeartbeat(TimeSpan? heartbeatInterval, DateTimeOffset? serverTime)
        {
            HeartbeatInterval = heartbeatInterval;
            ServerTime = serverTime;
        }

        /// <summary>The interval to follow from now on, or null when the server sent none.</summary>
        public TimeSpan? HeartbeatInterval { get; }

        /// <summary>The server's clock, or null.</summary>
        public DateTimeOffset? ServerTime { get; }

        internal static SessionHeartbeat Read(JToken t)
        {
            return new SessionHeartbeat(SessionTiming.Interval(JsonRead.Num(t, "heartbeat_interval_seconds")), SessionTiming.Time(JsonRead.Num(t, "server_time")));
        }
    }

    /// <summary>The player's lease as the server has it, from <c>GET /game/session</c>.</summary>
    public sealed class SessionStatus
    {
        /// <summary>Creates one.</summary>
        public SessionStatus(bool active, int? lastSeenSeconds, string deviceIdPrefix, string clientVersion, int? staleAfterSeconds, DateTimeOffset? serverTime, bool isThisDevice)
        {
            Active = active;
            LastSeenSeconds = lastSeenSeconds;
            DeviceIdPrefix = deviceIdPrefix;
            ClientVersion = clientVersion;
            StaleAfterSeconds = staleAfterSeconds;
            ServerTime = serverTime;
            IsThisDevice = isThisDevice;
        }

        /// <summary>True when a device holds a live lease.</summary>
        public bool Active { get; }

        /// <summary>How long ago the holder was seen, or null.</summary>
        public int? LastSeenSeconds { get; }

        /// <summary>The first 12 characters of the holder's device id (never the whole id), or null.</summary>
        public string DeviceIdPrefix { get; }

        /// <summary>The holder's game version, or null.</summary>
        public string ClientVersion { get; }

        /// <summary>The stale window, or null.</summary>
        public int? StaleAfterSeconds { get; }

        /// <summary>The server's clock, or null.</summary>
        public DateTimeOffset? ServerTime { get; }

        /// <summary>True when the holder is this install (its device id starts with <see cref="DeviceIdPrefix"/>).</summary>
        public bool IsThisDevice { get; }

        internal static SessionStatus Read(JToken t, string deviceId)
        {
            var prefix = JsonRead.Str(t, "device_id_prefix");
            var active = JsonRead.Bool(t, "active");
            var lastSeen = JsonRead.Num(t, "last_seen_seconds");
            var stale = JsonRead.Num(t, "stale_after_seconds");
            var mine = active && !string.IsNullOrEmpty(prefix) && !string.IsNullOrEmpty(deviceId) && deviceId.StartsWith(prefix, StringComparison.Ordinal);
            return new SessionStatus(active, lastSeen.HasValue ? (int?)(int)lastSeen.Value : null, prefix, JsonRead.Str(t, "client_version"), stale.HasValue ? (int?)(int)stale.Value : null, SessionTiming.Time(JsonRead.Num(t, "server_time")), mine);
        }
    }

    /// <summary>The per-install device id a claim sends: random, made once and kept on the device. Never the hardware id.</summary>
    public static class SessionDeviceIds
    {
        private static readonly Regex Valid = new Regex("^[\\x21-\\x7E]{8,128}$", RegexOptions.CultureInvariant);

        /// <summary>A new id: 32 random hex characters.</summary>
        public static string New()
        {
            return Guid.NewGuid().ToString("N");
        }

        /// <summary>True for an id the server takes: 8 to 128 printable characters, no spaces.</summary>
        public static bool IsValid(string id)
        {
            return id != null && Valid.IsMatch(id);
        }

        /// <summary>The kept id from <paramref name="load"/>; when there's none (or it isn't valid), a new one, given to <paramref name="save"/>.</summary>
        public static string GetOrCreate(Func<string> load, Action<string> save)
        {
            string id = null;
            try
            {
                id = load?.Invoke();
            }
            catch (Exception e)
            {
                PlaifulLog.Warning("The session device id couldn't be read: " + e.Message);
            }

            if (IsValid(id)) return id;
            id = New();
            try
            {
                save?.Invoke(id);
            }
            catch (Exception e)
            {
                PlaifulLog.Warning("The session device id couldn't be kept (a new one next launch): " + e.Message);
            }

            return id;
        }
    }

    internal static class SessionTiming
    {
        public static TimeSpan? Interval(double? seconds)
        {
            return Seconds(seconds, 5, 300);
        }

        public static TimeSpan? Seconds(double? seconds, double min, double max)
        {
            if (!seconds.HasValue || double.IsNaN(seconds.Value) || seconds.Value <= 0) return null;
            return TimeSpan.FromSeconds(Math.Max(min, Math.Min(max, seconds.Value)));
        }

        public static DateTimeOffset? Time(double? epochSeconds)
        {
            if (!epochSeconds.HasValue || epochSeconds.Value <= 0) return null;
            try
            {
                return DateTimeOffset.FromUnixTimeMilliseconds((long)(epochSeconds.Value * 1000));
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }
    }
}
