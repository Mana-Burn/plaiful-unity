using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>The activity routes' error codes (<see cref="PlaifulError.ServerCode"/>), and helpers to read them.</summary>
    public static class ActivityErrors
    {
        /// <summary><c>400</c>: a report was refused (<see cref="Problems"/> says which and why); nothing in the request was stored. Also the SDK's own check, before sending.</summary>
        public const string InvalidActivity = "invalid_activity";

        /// <summary><c>400</c>: the body isn't JSON.</summary>
        public const string InvalidJson = "invalid_json";

        /// <summary><c>400</c>: a read's <c>since</c> or <c>limit</c> was refused.</summary>
        public const string InvalidRequest = "invalid_request";

        /// <summary><c>413</c>: the request was over 64 KiB.</summary>
        public const string PayloadTooLarge = "payload_too_large";

        /// <summary><c>404</c>: the game has no activity table in this environment yet (its provisioning isn't caught up to v24).</summary>
        public const string NotProvisioned = "activity_not_provisioned";

        /// <summary>The outbox was full: its oldest report was dropped to make room.</summary>
        public const string OutboxFull = "outbox_full";

        /// <summary>True for <c>404 activity_not_provisioned</c>.</summary>
        public static bool IsNotProvisioned(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.NotFound && error.ServerCode == NotProvisioned;
        }

        /// <summary>True for a report refused as invalid (by the SDK before sending, or by the server).</summary>
        public static bool IsInvalid(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.BadRequest && (error.ServerCode == InvalidActivity || error.ServerCode == InvalidJson || error.ServerCode == PayloadTooLarge);
        }

        /// <summary>The problems listed with <c>invalid_activity</c> (<c>errors: [{index, field, message}]</c>), or an empty list.</summary>
        public static IReadOnlyList<ActivityProblem> Problems(PlaifulError error)
        {
            var list = new List<ActivityProblem>();
            if (error?.Details?["errors"] is JArray a)
            {
                foreach (var t in a)
                {
                    if (!(t is JObject o)) continue;
                    var index = o["index"] != null && o["index"].Type == JTokenType.Integer ? (int?)(int)o["index"] : null;
                    list.Add(new ActivityProblem(index, JsonRead.Str(o, "field"), JsonRead.Str(o, "message")));
                }
            }

            return list;
        }

        internal static PlaifulError Invalid(IReadOnlyList<ActivityProblem> problems)
        {
            var errors = new JArray(problems.Select(p => (object)new JObject { ["index"] = p.Index.HasValue ? (JToken)p.Index.Value : JValue.CreateNull(), ["field"] = p.Field, ["message"] = p.Message }).ToArray());
            var first = problems.Count > 0 ? problems[0] : null;
            var message = first == null ? "The report was refused." : (first.Index.HasValue ? "activities[" + first.Index + "]." : string.Empty) + first.Field + ": " + first.Message + (problems.Count > 1 ? " (and " + (problems.Count - 1) + " more)" : string.Empty);
            return new PlaifulError(PlaifulErrorCode.BadRequest, 0, InvalidActivity, message, new JObject { ["error"] = InvalidActivity, ["errors"] = errors });
        }
    }

    /// <summary>One problem with a report: which one (its index in the batch, or null for the batch), the field, and why.</summary>
    public sealed class ActivityProblem
    {
        /// <summary>Creates one.</summary>
        public ActivityProblem(int? index, string field, string message)
        {
            Index = index;
            Field = field;
            Message = message;
        }

        /// <summary>The report's index in the batch, or null when the problem is the batch's.</summary>
        public int? Index { get; }

        /// <summary><c>activity_type</c>, <c>details</c>, <c>occurred_at</c> or <c>activities</c>.</summary>
        public string Field { get; }

        /// <summary>Why.</summary>
        public string Message { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            return (Index.HasValue ? "[" + Index + "] " : string.Empty) + Field + ": " + Message;
        }
    }

    /// <summary>
    /// One thing the player did, for <c>POST /game/activity</c>: its type (the game's own word, mapped to a category by
    /// the game's activity declaration), optional details, and when it happened (now, when not given).
    /// </summary>
    public sealed class ActivityReport
    {
        /// <summary>Creates a report.</summary>
        /// <param name="type">Letters, digits, spaces, <c>-</c> or <c>_</c>, starting with a letter, 64 at most. Sent upper case with spaces and hyphens as <c>_</c> (<c>"puzzle solved"</c> is <c>PUZZLE_SOLVED</c>).</param>
        /// <param name="details">A JSON object (a <see cref="JObject"/> or a <c>Dictionary&lt;string, object&gt;</c>), 4 KiB at most, nested 8 levels at most; or null.</param>
        /// <param name="occurredAt">When it happened; null for now (stamped when it's queued, so a report sent later keeps its time).</param>
        public ActivityReport(string type, object details = null, DateTimeOffset? occurredAt = null)
        {
            Type = type;
            Details = details;
            OccurredAt = occurredAt;
        }

        /// <summary>The activity type, as given.</summary>
        public string Type { get; }

        /// <summary>The details, as given (a <see cref="JObject"/>, a dictionary, or null).</summary>
        public object Details { get; }

        /// <summary>When it happened, or null for now.</summary>
        public DateTimeOffset? OccurredAt { get; }
    }

    /// <summary>Builds and checks activity reports with the server's own rules: a refused one is never sent.</summary>
    public static class ActivityRequests
    {
        /// <summary>The most reports in one request.</summary>
        public const int MaxBatch = 25;

        /// <summary>The most bytes of JSON in a report's details.</summary>
        public const int MaxDetailsBytes = 4 * 1024;

        /// <summary>The deepest a report's details may nest.</summary>
        public const int MaxDetailsDepth = 8;

        /// <summary>The largest request body the server takes.</summary>
        public const int MaxBodyBytes = 64 * 1024;

        /// <summary>The body size the SDK fills a batch to (under <see cref="MaxBodyBytes"/>, leaving room for the envelope).</summary>
        public const int BatchBodyBudget = 60 * 1024;

        private static readonly Regex TypePattern = new Regex("^[A-Za-z][A-Za-z0-9 _-]{0,63}$", RegexOptions.CultureInvariant);

        /// <summary>The type as the server stores it: upper case, spaces and hyphens as <c>_</c>. Null when it isn't a valid type.</summary>
        public static string CanonicalType(string type)
        {
            if (type == null) return null;
            var t = type.Trim();
            if (!TypePattern.IsMatch(t)) return null;
            return t.ToUpperInvariant().Replace(' ', '_').Replace('-', '_');
        }

        /// <summary>The time as sent: ISO-8601 UTC with milliseconds (<c>2026-12-27T18:04:11.000Z</c>).</summary>
        public static string FormatTime(DateTimeOffset time)
        {
            return time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The report as one entry of a request (<c>{activity_type, details?, occurred_at}</c>), with
        /// <paramref name="now"/> as its time when it has none, or the problems that would get it refused.
        /// </summary>
        public static PlaifulResult<JObject> Build(ActivityReport report, DateTimeOffset now, int? index = null)
        {
            var problems = new List<ActivityProblem>();
            var entry = Entry(report, now, index, problems);
            return problems.Count > 0 ? PlaifulResult<JObject>.Failure(ActivityErrors.Invalid(problems)) : PlaifulResult<JObject>.Success(entry, 0);
        }

        /// <summary>
        /// Every report as a request entry, or every problem (by index) when any would be refused: like the server, all or
        /// nothing. 0 reports is a problem; more than <see cref="MaxBatch"/> is fine here (they're sent in batches).
        /// </summary>
        public static PlaifulResult<IReadOnlyList<JObject>> BuildAll(IEnumerable<ActivityReport> reports, DateTimeOffset now)
        {
            var list = (reports ?? Enumerable.Empty<ActivityReport>()).ToList();
            var problems = new List<ActivityProblem>();
            if (list.Count == 0) problems.Add(new ActivityProblem(null, "activities", "at least one report"));
            var entries = new List<JObject>();
            for (var i = 0; i < list.Count; i++) entries.Add(Entry(list[i], now, i, problems));
            return problems.Count > 0
                ? PlaifulResult<IReadOnlyList<JObject>>.Failure(ActivityErrors.Invalid(problems))
                : PlaifulResult<IReadOnlyList<JObject>>.Success(entries, 0);
        }

        /// <summary>The request body for entries already built: <c>{activities: [...]}</c>.</summary>
        public static JObject Body(IEnumerable<JObject> entries)
        {
            return new JObject { ["activities"] = new JArray(entries.Select(e => (object)e).ToArray()) };
        }

        /// <summary>The bytes an entry adds to a request body.</summary>
        public static int SizeOf(JObject entry)
        {
            return Encoding.UTF8.GetByteCount(entry.ToString(Formatting.None)) + 1;
        }

        /// <summary>How deep a JSON value nests (a scalar 0, <c>{"a":1}</c> 1), as the server counts it.</summary>
        public static int DepthOf(JToken token)
        {
            if (token is JObject o) return 1 + (o.Count == 0 ? 0 : o.Properties().Max(p => DepthOf(p.Value)));
            if (token is JArray a) return 1 + (a.Count == 0 ? 0 : a.Max(DepthOf));
            return 0;
        }

        private static JObject Entry(ActivityReport report, DateTimeOffset now, int? index, List<ActivityProblem> problems)
        {
            if (report == null)
            {
                problems.Add(new ActivityProblem(index, "activity_type", "a report is null"));
                return null;
            }

            var type = CanonicalType(report.Type);
            if (type == null) problems.Add(new ActivityProblem(index, "activity_type", "letters, digits, spaces, - or _, starting with a letter (64 at most)"));
            JObject details = null;
            if (report.Details != null)
            {
                details = ToObject(report.Details, out var why);
                if (details == null) problems.Add(new ActivityProblem(index, "details", why));
                else if (Encoding.UTF8.GetByteCount(details.ToString(Formatting.None)) > MaxDetailsBytes) problems.Add(new ActivityProblem(index, "details", MaxDetailsBytes + " bytes of JSON at most"));
                else if (DepthOf(details) > MaxDetailsDepth) problems.Add(new ActivityProblem(index, "details", "nested " + MaxDetailsDepth + " levels at most"));
            }

            var o = new JObject { ["activity_type"] = type };
            if (details != null && details.Count > 0) o["details"] = details;
            o["occurred_at"] = FormatTime(report.OccurredAt ?? now);
            return o;
        }

        private static JObject ToObject(object value, out string why)
        {
            why = null;
            try
            {
                switch (value)
                {
                    case JObject o:
                        return (JObject)o.DeepClone();
                    case string _:
                    case JToken _:
                    case IEnumerable _ when !(value is IDictionary):
                        why = "a JSON object (a JObject or a Dictionary<string, object>)";
                        return null;
                    default:
                        if (JToken.FromObject(value) is JObject made) return made;
                        why = "a JSON object (a JObject or a Dictionary<string, object>)";
                        return null;
                }
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
            {
                why = "couldn't be written as JSON: " + e.Message;
                return null;
            }
        }
    }

    /// <summary>One report the server took: its row id, its type as stored, and the category the game's map gave it.</summary>
    public sealed class ActivityAccepted
    {
        /// <summary>Creates one.</summary>
        public ActivityAccepted(string activityId, string activityType, string category)
        {
            ActivityId = activityId;
            ActivityType = activityType;
            Category = category;
        }

        /// <summary>The row's id (<c>{ISO time}#{TYPE}#{uuid}</c>).</summary>
        public string ActivityId { get; }

        /// <summary>The type as stored (upper case).</summary>
        public string ActivityType { get; }

        /// <summary>The category from the game's activity map; <c>OTHER</c> for a type the map doesn't name.</summary>
        public string Category { get; }

        /// <summary>True when the game's activity map doesn't name the type (it's kept, and the classifier skips it).</summary>
        public bool IsUnknown => Category == "OTHER";

        internal static ActivityAccepted Read(JToken t)
        {
            return new ActivityAccepted(JsonRead.Str(t, "activity_id"), JsonRead.Str(t, "activity_type"), JsonRead.Str(t, "category"));
        }
    }

    /// <summary>The server's answer to one <c>POST /game/activity</c>.</summary>
    public sealed class ActivityBatchResult
    {
        /// <summary>Creates one.</summary>
        public ActivityBatchResult(int accepted, IReadOnlyList<ActivityAccepted> activities, IReadOnlyList<string> unknownTypes)
        {
            Accepted = accepted;
            Activities = activities ?? Array.Empty<ActivityAccepted>();
            UnknownTypes = unknownTypes ?? Array.Empty<string>();
        }

        /// <summary>How many reports were stored.</summary>
        public int Accepted { get; }

        /// <summary>Each report's row, in the order sent.</summary>
        public IReadOnlyList<ActivityAccepted> Activities { get; }

        /// <summary>Types the game's activity map doesn't name (stored as <c>OTHER</c>): add them to the map to count them.</summary>
        public IReadOnlyList<string> UnknownTypes { get; }

        internal static ActivityBatchResult Read(JToken t)
        {
            var list = new List<ActivityAccepted>();
            if (t?["activities"] is JArray a)
            {
                foreach (var x in a) list.Add(ActivityAccepted.Read(x));
            }

            var unknown = t is JObject o && o["unknown"] is JObject u ? JsonRead.StrList(u, "types") : new List<string>();
            return new ActivityBatchResult(JsonRead.Int(t, "accepted", list.Count), list, unknown);
        }
    }

    /// <summary>
    /// What <c>Plaiful.Activity.ReportAsync</c> did with reports that passed the checks: sent now (the server's rows),
    /// or kept on the device to send later (offline, the server busy, or the game's activity not set up here yet).
    /// </summary>
    public sealed class ActivityReceipt
    {
        /// <summary>Creates one.</summary>
        public ActivityReceipt(bool sent, IReadOnlyList<ActivityAccepted> activities, IReadOnlyList<string> unknownTypes, int queued, PlaifulError deferredBy)
        {
            Sent = sent;
            Activities = activities ?? Array.Empty<ActivityAccepted>();
            UnknownTypes = unknownTypes ?? Array.Empty<string>();
            Queued = queued;
            DeferredBy = deferredBy;
        }

        /// <summary>True when the server stored every report now.</summary>
        public bool Sent { get; }

        /// <summary>The server's row for each report sent now, in the order given.</summary>
        public IReadOnlyList<ActivityAccepted> Activities { get; }

        /// <summary>The reports' types the game's activity map doesn't name (stored as <c>OTHER</c>).</summary>
        public IReadOnlyList<string> UnknownTypes { get; }

        /// <summary>How many of these reports are kept on the device, to send later.</summary>
        public int Queued { get; }

        /// <summary>Why they're kept (offline, a timeout, <c>5xx</c>, <c>activity_not_provisioned</c>), or null.</summary>
        public PlaifulError DeferredBy { get; }
    }

    /// <summary>One row of the player's activity, from <c>GET /game/activity</c>.</summary>
    public sealed class ActivityRecord
    {
        /// <summary>Reads a row.</summary>
        public ActivityRecord(JObject raw)
        {
            Raw = raw ?? new JObject();
            ActivityId = JsonRead.Str(Raw, "activity_id");
            ActivityType = JsonRead.Str(Raw, "activity_type");
            Category = JsonRead.Str(Raw, "category");
            OccurredAt = TimeOf(Raw["occurred_at"]);
            OccurredAtText = Raw["occurred_at"]?.Type == JTokenType.Date ? (OccurredAt.HasValue ? ActivityRequests.FormatTime(OccurredAt.Value) : null) : JsonRead.Str(Raw, "occurred_at");
            Details = JsonRead.Obj(Raw, "details");
            Source = JsonRead.Str(Raw, "source");
            Product = JsonRead.Str(Raw, "product");
            CreatedAt = TimeOf(Raw["created_at"]);
        }

        /// <summary>The row's id.</summary>
        public string ActivityId { get; }

        /// <summary>The type (upper case).</summary>
        public string ActivityType { get; }

        /// <summary>The category.</summary>
        public string Category { get; }

        /// <summary>When it happened, or null when unreadable.</summary>
        public DateTimeOffset? OccurredAt { get; }

        /// <summary>When it happened, as sent (pass it as the next read's <c>since</c>).</summary>
        public string OccurredAtText { get; }

        /// <summary>The details, or null.</summary>
        public JObject Details { get; }

        /// <summary>Who wrote it: <c>game-client</c> for the game's reports; OVID's quest and encounter rows have their own.</summary>
        public string Source { get; }

        /// <summary>The product.</summary>
        public string Product { get; }

        /// <summary>When the server received it, or null.</summary>
        public DateTimeOffset? CreatedAt { get; }

        /// <summary>The row as sent (every field).</summary>
        public JObject Raw { get; }

        // Json.NET reads ISO strings as dates unless told not to; take either.
        internal static DateTimeOffset? TimeOf(JToken t)
        {
            if (t == null) return null;
            if (t.Type == JTokenType.Date)
            {
                var v = ((JValue)t).Value;
                if (v is DateTimeOffset dto) return dto.ToUniversalTime();
                if (v is DateTime dt) return new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime());
                return null;
            }

            return t.Type == JTokenType.String ? ParseTime((string)t) : null;
        }

        internal static DateTimeOffset? ParseTime(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : (DateTimeOffset?)null;
        }
    }

    /// <summary>A page of the player's activity, newest first.</summary>
    public sealed class ActivityPage
    {
        /// <summary>Creates one.</summary>
        public ActivityPage(IReadOnlyList<ActivityRecord> activities, bool more)
        {
            Activities = activities ?? Array.Empty<ActivityRecord>();
            More = more;
        }

        /// <summary>The rows, newest first.</summary>
        public IReadOnlyList<ActivityRecord> Activities { get; }

        /// <summary>True when there are older rows past the limit.</summary>
        public bool More { get; }
    }
}
