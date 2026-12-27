using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>One step's progress.</summary>
    public sealed class OnboardingStepProgress
    {
        /// <summary>True once the step finished.</summary>
        public bool Completed { get; set; }

        /// <summary>How many times it fired.</summary>
        public int TriggerCount { get; set; }

        /// <summary>When it first fired (UTC), or null.</summary>
        public DateTime? FirstAt { get; set; }

        /// <summary>When it last fired (UTC), or null.</summary>
        public DateTime? LastAt { get; set; }

        /// <summary>When it finished (UTC), or null.</summary>
        public DateTime? CompletedAt { get; set; }

        /// <summary>The game's own fields, kept as they were.</summary>
        public JObject Extra { get; set; } = new JObject();

        /// <summary>A deep copy.</summary>
        public OnboardingStepProgress Clone()
        {
            var c = (OnboardingStepProgress)MemberwiseClone();
            c.Extra = (JObject)(Extra ?? new JObject()).DeepClone();
            return c;
        }
    }

    /// <summary>
    /// The player's onboarding progress, kept in the profile's <c>client_state.ftue</c>:
    /// <c>{steps: {id: {completed, trigger_count, first_at, last_at, completed_at}}, event_counts, complete,
    /// session_count, reset_at}</c>. It's display state, not value. Fields the SDK doesn't name are kept. Support can
    /// reset it from the admin app: that sets a new <see cref="ResetAt"/>, and <see cref="OnboardingProgressStore.Load"/>
    /// drops a device copy older than it.
    /// </summary>
    public sealed class OnboardingProgress
    {
        /// <summary>Each step's progress, by step id.</summary>
        public IDictionary<string, OnboardingStepProgress> Steps { get; set; } = new Dictionary<string, OnboardingStepProgress>(StringComparer.Ordinal);

        /// <summary>How many times each game event happened (conditions read them).</summary>
        public IDictionary<string, long> EventCounts { get; set; } = new Dictionary<string, long>(StringComparer.Ordinal);

        /// <summary>True once onboarding finished.</summary>
        public bool Complete { get; set; }

        /// <summary>The player's sessions so far.</summary>
        public int SessionCount { get; set; }

        /// <summary>When support last reset this progress (UTC), or null.</summary>
        public DateTime? ResetAt { get; set; }

        /// <summary>The game's own fields, kept as they were.</summary>
        public JObject Extra { get; set; } = new JObject();

        /// <summary>The step's progress, made when it's absent.</summary>
        public OnboardingStepProgress Step(string stepId)
        {
            if (string.IsNullOrEmpty(stepId)) throw new ArgumentException("A step id is required.", nameof(stepId));
            if (!Steps.TryGetValue(stepId, out var s)) Steps[stepId] = s = new OnboardingStepProgress();
            return s;
        }

        /// <summary>True when the step finished.</summary>
        public bool IsCompleted(string stepId)
        {
            return stepId != null && Steps.TryGetValue(stepId, out var s) && s.Completed;
        }

        /// <summary>Records that the step fired at <paramref name="nowUtc"/>.</summary>
        public OnboardingStepProgress MarkTriggered(string stepId, DateTime nowUtc)
        {
            var s = Step(stepId);
            s.TriggerCount++;
            if (s.FirstAt == null) s.FirstAt = nowUtc.ToUniversalTime();
            s.LastAt = nowUtc.ToUniversalTime();
            return s;
        }

        /// <summary>Records that the step finished at <paramref name="nowUtc"/> (the first finish is kept).</summary>
        public OnboardingStepProgress MarkCompleted(string stepId, DateTime nowUtc)
        {
            var s = Step(stepId);
            s.Completed = true;
            if (s.CompletedAt == null) s.CompletedAt = nowUtc.ToUniversalTime();
            return s;
        }

        /// <summary>Counts one game event (or <paramref name="by"/>); returns the new count.</summary>
        public long CountEvent(string key, long by = 1)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("An event key is required.", nameof(key));
            EventCounts.TryGetValue(key, out var n);
            EventCounts[key] = n + by;
            return n + by;
        }

        /// <summary>A deep copy.</summary>
        public OnboardingProgress Clone()
        {
            return new OnboardingProgress
            {
                Steps = Steps.ToDictionary(kv => kv.Key, kv => kv.Value.Clone(), StringComparer.Ordinal),
                EventCounts = new Dictionary<string, long>(EventCounts, StringComparer.Ordinal),
                Complete = Complete,
                SessionCount = SessionCount,
                ResetAt = ResetAt,
                Extra = (JObject)(Extra ?? new JObject()).DeepClone(),
            };
        }

        /// <summary>The <c>client_state.ftue</c> JSON.</summary>
        public JObject ToJson()
        {
            var o = (JObject)(Extra ?? new JObject()).DeepClone();
            var steps = new JObject();
            foreach (var kv in Steps.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var s = kv.Value ?? new OnboardingStepProgress();
                var so = (JObject)(s.Extra ?? new JObject()).DeepClone();
                so["completed"] = s.Completed;
                so["trigger_count"] = s.TriggerCount;
                Time(so, "first_at", s.FirstAt);
                Time(so, "last_at", s.LastAt);
                Time(so, "completed_at", s.CompletedAt);
                steps[kv.Key] = so;
            }

            var counts = new JObject();
            foreach (var kv in EventCounts.OrderBy(k => k.Key, StringComparer.Ordinal)) counts[kv.Key] = kv.Value;
            o["steps"] = steps;
            o["event_counts"] = counts;
            o["complete"] = Complete;
            o["session_count"] = SessionCount;
            Time(o, "reset_at", ResetAt);
            return o;
        }

        /// <summary>Reads <c>client_state.ftue</c>; null or an odd shape is empty progress (fields of an odd shape read as missing).</summary>
        public static OnboardingProgress FromJson(JToken json)
        {
            var p = new OnboardingProgress();
            if (!(json is JObject raw)) return p;
            var o = (JObject)OnboardingJson.Normalize(raw).DeepClone();
            if (o["steps"] is JObject steps)
            {
                foreach (var prop in steps.Properties())
                {
                    if (!(prop.Value is JObject so)) continue;
                    p.Steps[prop.Name] = new OnboardingStepProgress
                    {
                        Completed = JsonRead.Bool(so, "completed"),
                        TriggerCount = JsonRead.Int(so, "trigger_count"),
                        FirstAt = ReadTime(so["first_at"]),
                        LastAt = ReadTime(so["last_at"]),
                        CompletedAt = ReadTime(so["completed_at"]),
                        Extra = Without(so, "completed", "trigger_count", "first_at", "last_at", "completed_at"),
                    };
                }
            }

            foreach (var kv in JsonRead.LongMap(o["event_counts"])) p.EventCounts[kv.Key] = kv.Value;
            p.Complete = JsonRead.Bool(o, "complete");
            p.SessionCount = JsonRead.Int(o, "session_count");
            p.ResetAt = ReadTime(o["reset_at"]);
            p.Extra = Without(o, "steps", "event_counts", "complete", "session_count", "reset_at");
            return p;
        }

        internal static DateTime? ReadTime(JToken t)
        {
            var s = OnboardingJson.Text(t);
            if (string.IsNullOrEmpty(s)) return null;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : (DateTime?)null;
        }

        private static void Time(JObject o, string name, DateTime? value)
        {
            if (value.HasValue) o[name] = value.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
            else o.Remove(name);
        }

        private static JObject Without(JObject o, params string[] names)
        {
            var c = (JObject)o.DeepClone();
            foreach (var n in names) c.Remove(n);
            return c;
        }
    }

    /// <summary>What <see cref="OnboardingProgressStore.SaveAsync"/> saved.</summary>
    public sealed class OnboardingProgressSave
    {
        /// <summary>Creates one.</summary>
        public OnboardingProgressSave(PlayerProfile profile, OnboardingProgress progress, bool merged)
        {
            Profile = profile;
            Progress = progress;
            Merged = merged;
        }

        /// <summary>The profile as saved (use its version for the next save).</summary>
        public PlayerProfile Profile { get; }

        /// <summary>The progress as saved: carry on from this one (it may hold the server's too, or a support reset).</summary>
        public OnboardingProgress Progress { get; }

        /// <summary>True when another save had won, so the progress was merged with the server's copy and saved again.</summary>
        public bool Merged { get; }
    }

    /// <summary>
    /// Reads and saves onboarding progress in the player's profile, touching only <c>client_state.ftue</c>: a profile
    /// save replaces the whole <c>client_state</c>, so the rest of it is carried over as the profile has it. Each save
    /// needs the profile's current version (<c>expected_version</c>) and the whole request is capped at 64 KiB.
    /// </summary>
    public static class OnboardingProgressStore
    {
        /// <summary>The <c>client_state</c> key progress lives under.</summary>
        public const string ClientStateKey = "ftue";

        /// <summary>The player service's request cap (64 KiB of UTF-8 JSON).</summary>
        public const int MaxBodyBytes = 64 * 1024;

        /// <summary>The server code of a save refused before sending because it's too large.</summary>
        public const string TooLargeCode = "onboarding_progress_too_large";

        /// <summary>
        /// The progress in <paramref name="profile"/>, merged with the device's <paramref name="local"/> copy when
        /// given. A support reset wins: a local copy older than the server's <c>reset_at</c> is dropped. Otherwise the
        /// two are joined (a step finished on either is finished; counts take the larger; first times the earlier, last
        /// times the later).
        /// </summary>
        public static OnboardingProgress Load(PlayerProfile profile, OnboardingProgress local = null)
        {
            var server = OnboardingProgress.FromJson(profile?.ClientState?[ClientStateKey]);
            if (local == null) return server;
            if (server.ResetAt.HasValue && (!local.ResetAt.HasValue || local.ResetAt.Value < server.ResetAt.Value))
            {
                PlaifulLog.Info("Onboarding progress was reset on the server (" + server.ResetAt.Value.ToString("o", CultureInfo.InvariantCulture) + "): the device's older copy is dropped.");
                return server;
            }

            return Join(server, local);
        }

        /// <summary>
        /// <paramref name="clientState"/> (copied; null is empty) with <c>ftue</c> set to <paramref name="progress"/>,
        /// every other key as it was. Use it when the game saves its own <c>client_state</c> too.
        /// </summary>
        public static JObject WithProgress(JObject clientState, OnboardingProgress progress)
        {
            if (progress == null) throw new ArgumentNullException(nameof(progress));
            var o = (JObject)(clientState ?? new JObject()).DeepClone();
            o[ClientStateKey] = progress.ToJson();
            return o;
        }

        /// <summary>
        /// The profile fields to save <paramref name="progress"/> into <paramref name="profile"/> (its whole
        /// <c>client_state</c>, only <c>ftue</c> changed), or a failure (<see cref="PlaifulErrorCode.BadRequest"/>,
        /// <see cref="TooLargeCode"/>) when the request would pass 64 KiB.
        /// </summary>
        public static PlaifulResult<ProfileFields> Prepare(PlayerProfile profile, OnboardingProgress progress)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var fields = new ProfileFields { ClientState = WithProgress(profile.ClientState, progress) };
            var bytes = Encoding.UTF8.GetByteCount(fields.ToJson(profile.ProfileVersion).ToString(Formatting.None));
            if (bytes > MaxBodyBytes)
            {
                return PlaifulResult<ProfileFields>.Failure(new PlaifulError(PlaifulErrorCode.BadRequest, 0, TooLargeCode,
                    "Saving onboarding progress would send " + bytes + " bytes; the profile takes " + MaxBodyBytes + ". Trim client_state (event_counts, the game's own keys)."));
            }

            return PlaifulResult<ProfileFields>.Success(fields, 0);
        }

        /// <summary>
        /// Saves <paramref name="progress"/> into the player's profile against <paramref name="profile"/>'s version. When
        /// another save won (<c>409</c>), the profile is read again, the progress merged with it (<see cref="Load"/>:
        /// a support reset wins), and saved once more. Never retried otherwise; a timeout's outcome is unknown.
        /// </summary>
        public static async Task<PlaifulResult<OnboardingProgressSave>> SaveAsync(IProfileStore store, PlayerProfile profile, OnboardingProgress progress, CancellationToken cancellationToken = default)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (progress == null) throw new ArgumentNullException(nameof(progress));
            var fields = Prepare(profile, progress);
            if (!fields.Ok) return fields.AsFailure<OnboardingProgressSave>();
            var saved = await store.SaveAsync(profile.ProfileVersion, fields.Value, cancellationToken);
            if (saved.Ok) return PlaifulResult<OnboardingProgressSave>.Success(new OnboardingProgressSave(saved.Value, progress.Clone(), false), saved.Status);
            if (saved.Error.Code != PlaifulErrorCode.Conflict) return saved.AsFailure<OnboardingProgressSave>();

            var fresh = await store.LoadAsync(cancellationToken);
            if (!fresh.Ok) return fresh.AsFailure<OnboardingProgressSave>();
            var merged = Load(fresh.Value, progress);
            fields = Prepare(fresh.Value, merged);
            if (!fields.Ok) return fields.AsFailure<OnboardingProgressSave>();
            saved = await store.SaveAsync(fresh.Value.ProfileVersion, fields.Value, cancellationToken);
            return saved.Ok
                ? PlaifulResult<OnboardingProgressSave>.Success(new OnboardingProgressSave(saved.Value, merged, true), saved.Status)
                : saved.AsFailure<OnboardingProgressSave>();
        }

        private static OnboardingProgress Join(OnboardingProgress server, OnboardingProgress local)
        {
            var j = server.Clone();
            foreach (var kv in local.Steps)
            {
                var l = kv.Value ?? new OnboardingStepProgress();
                if (!j.Steps.TryGetValue(kv.Key, out var s))
                {
                    j.Steps[kv.Key] = l.Clone();
                    continue;
                }

                s.Completed = s.Completed || l.Completed;
                s.TriggerCount = Math.Max(s.TriggerCount, l.TriggerCount);
                s.FirstAt = Earlier(s.FirstAt, l.FirstAt);
                s.LastAt = Later(s.LastAt, l.LastAt);
                s.CompletedAt = Earlier(s.CompletedAt, l.CompletedAt);
                s.Extra.Merge(l.Extra ?? new JObject(), new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            }

            foreach (var kv in local.EventCounts)
            {
                j.EventCounts.TryGetValue(kv.Key, out var n);
                j.EventCounts[kv.Key] = Math.Max(n, kv.Value);
            }

            j.Complete = server.Complete || local.Complete;
            j.SessionCount = Math.Max(server.SessionCount, local.SessionCount);
            j.ResetAt = Later(server.ResetAt, local.ResetAt);
            j.Extra.Merge(local.Extra ?? new JObject(), new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
            return j;
        }

        private static DateTime? Earlier(DateTime? a, DateTime? b)
        {
            if (!a.HasValue) return b;
            if (!b.HasValue) return a;
            return a.Value <= b.Value ? a : b;
        }

        private static DateTime? Later(DateTime? a, DateTime? b)
        {
            if (!a.HasValue) return b;
            if (!b.HasValue) return a;
            return a.Value >= b.Value ? a : b;
        }
    }
}
