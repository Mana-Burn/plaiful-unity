using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// A server-issued attempt at a reward from play on the device (a harvest node, a lock, a chest): the server checked
    /// the target, rolled the reward and froze it, and pays it once when the attempt is finished. Times are on the
    /// device's clock.
    /// </summary>
    public sealed class Attempt
    {
        /// <summary>Creates one (the SDK reads it from the server's answer; a game may rebuild one it kept).</summary>
        public Attempt(string id, string kind, string targetId, DateTimeOffset finishAfter, DateTimeOffset? expiresAt, TimeSpan minDuration, RewardSummary reward, bool reused, JObject raw = null)
        {
            Id = id;
            Kind = kind;
            TargetId = targetId;
            FinishAfter = finishAfter;
            ExpiresAt = expiresAt;
            MinDuration = minDuration;
            Reward = reward;
            Reused = reused;
            Raw = raw ?? new JObject();
        }

        /// <summary>The attempt's id (one use).</summary>
        public string Id { get; }

        /// <summary>The attempt kind (<c>harvest</c>, <c>lockpick</c>).</summary>
        public string Kind { get; }

        /// <summary>The target.</summary>
        public string TargetId { get; }

        /// <summary>The earliest a successful finish is taken, on the device's clock (the minigame's minimum time).</summary>
        public DateTimeOffset FinishAfter { get; }

        /// <summary>When the attempt expires, on the device's clock, or null.</summary>
        public DateTimeOffset? ExpiresAt { get; }

        /// <summary>The minigame's declared minimum time.</summary>
        public TimeSpan MinDuration { get; }

        /// <summary>The frozen reward, when the game's declaration reveals it at start (<c>reveal: "on_start"</c>); else null until the finish.</summary>
        public RewardSummary Reward { get; }

        /// <summary>True when the target already had an open attempt: this is it, with the same roll.</summary>
        public bool Reused { get; }

        /// <summary>The server's answer.</summary>
        public JObject Raw { get; }

        /// <summary>True when a successful finish would be taken at <paramref name="now"/> (the device's clock).</summary>
        public bool CanFinish(DateTimeOffset now)
        {
            return now >= FinishAfter;
        }

        /// <summary>How long until a successful finish is taken (zero when it already is).</summary>
        public TimeSpan Remaining(DateTimeOffset now)
        {
            var left = FinishAfter - now;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        /// <summary>True when it has expired at <paramref name="now"/>.</summary>
        public bool IsExpired(DateTimeOffset now)
        {
            return ExpiresAt.HasValue && now >= ExpiresAt.Value;
        }

        internal static Attempt Read(string kind, string targetId, JObject o, DateTimeOffset localAtAnswer, TimeSpan margin)
        {
            var id = JsonRead.Str(o, "attempt_id") ?? JsonRead.Str(o, "id");
            if (string.IsNullOrEmpty(id)) return null;
            var serverTime = PlayerStateJson.Time(o["server_time"]);
            var minMs = JsonRead.Num(o, "min_duration_ms") ?? 0;
            var min = TimeSpan.FromMilliseconds(Math.Max(0, minMs));
            DateTimeOffset Local(DateTimeOffset server)
            {
                return serverTime.HasValue ? ServerClock.ToLocal(server, serverTime.Value, localAtAnswer) : server;
            }

            var finishServer = PlayerStateJson.Time(o["finish_after"]);
            var finish = finishServer.HasValue ? Local(finishServer.Value) : localAtAnswer + min;
            var expires = PlayerStateJson.Time(o["expires_at"]);
            return new Attempt(id, JsonRead.Str(o, "kind") ?? kind, JsonRead.Str(o, "target_id") ?? targetId, finish + margin,
                expires.HasValue ? Local(expires.Value) : (DateTimeOffset?)null, min, RewardSummary.ReadOrNull(o["reward"]), JsonRead.Bool(o, "reused"), (JObject)o.DeepClone());
        }
    }

    /// <summary>What an attempt's finish did (<c>POST /game/attempts/finish</c>), already applied to the player's state and wallet.</summary>
    public sealed class AttemptResult
    {
        internal AttemptResult(string attemptId, JObject o, DateTimeOffset localAtAnswer, bool queued)
        {
            AttemptId = attemptId;
            Raw = o ?? new JObject();
            Queued = queued;
            Result = JsonRead.Str(Raw, "result");
            Rewards = RewardSummary.ReadOrNull(Raw["rewards"]) ?? new RewardSummary(new JObject());
            Balances = JsonRead.LongMap(Raw["balances"]);
            Replayed = JsonRead.Bool(Raw, "replayed");
            var serverTime = PlayerStateJson.Time(Raw["server_time"]);
            var until = PlayerStateJson.Time(Raw["cooldown_until"]);
            CooldownUntil = until.HasValue && serverTime.HasValue ? ServerClock.ToLocal(until.Value, serverTime.Value, localAtAnswer) : until;
        }

        /// <summary>The attempt.</summary>
        public string AttemptId { get; }

        /// <summary>True when the finish couldn't reach the server now: it's kept on the device and sent later (the attempt outbox); nothing else is set yet.</summary>
        public bool Queued { get; }

        /// <summary><c>paid</c> or <c>failed</c> (null while <see cref="Queued"/>).</summary>
        public string Result { get; }

        /// <summary>True when the reward was paid.</summary>
        public bool Paid => Result == "paid";

        /// <summary>What it paid (a failure may pay its declared <c>fail_rewards</c>).</summary>
        public RewardSummary Rewards { get; }

        /// <summary>The player's balances after it (empty when nothing was granted in a currency).</summary>
        public IReadOnlyDictionary<string, long> Balances { get; }

        /// <summary>When the target can be attempted again, on the device's clock, or null.</summary>
        public DateTimeOffset? CooldownUntil { get; }

        /// <summary>True when the server had taken this finish before: the stored result.</summary>
        public bool Replayed { get; }

        /// <summary>The server's answer.</summary>
        public JObject Raw { get; }

        internal static AttemptResult QueuedFor(string attemptId)
        {
            return new AttemptResult(attemptId, null, DateTimeOffset.UtcNow, true);
        }
    }

    /// <summary>A finish kept on the device until the server takes it.</summary>
    public sealed class AttemptOutboxItem
    {
        /// <summary>The attempt's id (one finish per attempt is kept).</summary>
        public string AttemptId { get; set; }

        /// <summary>The player it's for: it's only ever sent for that player.</summary>
        public string Uid { get; set; }

        /// <summary>The attempt kind.</summary>
        public string Kind { get; set; }

        /// <summary>The target.</summary>
        public string TargetId { get; set; }

        /// <summary>Won or lost.</summary>
        public bool Success { get; set; }

        /// <summary>Not sent before this (Unix milliseconds on the device's clock): the attempt's <see cref="Attempt.FinishAfter"/>.</summary>
        public long NotBeforeMs { get; set; }

        /// <summary>When the attempt expires (Unix milliseconds on the device's clock), or 0.</summary>
        public long ExpiresMs { get; set; }

        /// <summary>When it was queued (Unix milliseconds).</summary>
        public long CreatedMs { get; set; }

        /// <summary>How many times it was tried.</summary>
        public int Attempts { get; set; }

        /// <summary>The last failure, or null.</summary>
        public string LastError { get; set; }

        internal JObject ToJson()
        {
            return new JObject
            {
                ["attempt_id"] = AttemptId, ["uid"] = Uid, ["kind"] = Kind, ["target_id"] = TargetId, ["success"] = Success, ["notBeforeMs"] = NotBeforeMs,
                ["expiresMs"] = ExpiresMs, ["createdMs"] = CreatedMs, ["attempts"] = Attempts, ["lastError"] = LastError,
            };
        }

        internal static AttemptOutboxItem FromJson(JObject o)
        {
            var id = JsonRead.Str(o, "attempt_id");
            var uid = JsonRead.Str(o, "uid");
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(uid)) return null;
            return new AttemptOutboxItem
            {
                AttemptId = id, Uid = uid, Kind = JsonRead.Str(o, "kind"), TargetId = JsonRead.Str(o, "target_id"), Success = JsonRead.Bool(o, "success"),
                NotBeforeMs = JsonRead.Long(o, "notBeforeMs") ?? 0, ExpiresMs = JsonRead.Long(o, "expiresMs") ?? 0, CreatedMs = JsonRead.Long(o, "createdMs") ?? 0,
                Attempts = JsonRead.Int(o, "attempts"), LastError = JsonRead.Str(o, "lastError"),
            };
        }
    }
}
