using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>What goes with one line to a character, besides the words. Every setting is optional.</summary>
    public sealed class ThespisSayOptions
    {
        /// <summary>The situation the character is in (its id in the CMS). Send it on every line.</summary>
        public string SituationId { get; set; }

        /// <summary>
        /// Something that happened, as narration (a world event), for the character to react to. With it the player's
        /// text may be empty.
        /// </summary>
        public string Event { get; set; }

        /// <summary>The live state the character should treat as true this turn: readings, concerns, a guided task.</summary>
        public ThespisLiveState LiveState { get; set; }

        /// <summary>The live moment of the story (what the character is going through now), up to 32 KB of JSON.</summary>
        public JToken SituationOverride { get; set; }

        /// <summary>Ignore the conversation so far for this one line.</summary>
        public bool FreshContext { get; set; }

        /// <summary>
        /// Write the reply on the player's machine with this registered release (released to players), through
        /// <see cref="ThespisChatOptions.LocalGenerator"/>. Null: the server writes it.
        /// </summary>
        public string LocalRelease { get; set; }

        /// <summary>How long to wait for the reply; null uses <see cref="ThespisChatOptions.TurnTimeout"/>.</summary>
        public TimeSpan? Timeout { get; set; }

        /// <summary>
        /// The reply word by word as the character writes it (<see cref="ThespisTurn.Chunk"/>, and
        /// <see cref="ThespisTurn.TextReset"/> when it starts again). Default true; false gets it in one piece.
        /// </summary>
        public bool Stream { get; set; } = true;

        /// <summary>This line's id (1 to 64 letters, digits, <c>_</c> or <c>-</c>); null makes one. Every frame of the reply carries it.</summary>
        public string TurnId { get; set; }

        /// <summary>Other fields THESPIS accepts, sent as they are (the SDK's own fields win; never <c>personaOverride</c>).</summary>
        public JObject Extra { get; set; }
    }

    /// <summary>One live reading a character can quote (<c>liveState.readings.{key}</c>).</summary>
    public sealed class ThespisReading
    {
        /// <summary>Creates a reading.</summary>
        public ThespisReading(string label, string value, string status = null, string trend = null)
        {
            Label = label;
            Value = value;
            Status = status;
            Trend = trend;
        }

        /// <summary>What it is ("O2").</summary>
        public string Label { get; set; }

        /// <summary>Its value as shown ("43%").</summary>
        public string Value { get; set; }

        /// <summary>A word for its state ("low"), or null.</summary>
        public string Status { get; set; }

        /// <summary>Which way it's going ("down"), or null.</summary>
        public string Trend { get; set; }
    }

    /// <summary>One step of a guided task.</summary>
    public sealed class ThespisTaskStep
    {
        /// <summary>Creates a step.</summary>
        public ThespisTaskStep(string id, string guidance)
        {
            Id = id;
            Guidance = guidance;
        }

        /// <summary>The step's id.</summary>
        public string Id { get; set; }

        /// <summary>The substance the player must convey (at most 300 characters).</summary>
        public string Guidance { get; set; }
    }

    /// <summary>
    /// A guided task: a fix the player talks the character through (<c>liveState.task</c>). The server doesn't remember
    /// which steps were covered: keep <see cref="Covered"/> and send it every turn (<see cref="MarkCovered"/> adds a
    /// judgment's steps).
    /// </summary>
    public sealed class ThespisTask
    {
        /// <summary>The most steps a task may have.</summary>
        public const int MaxSteps = 12;

        /// <summary>The longest guidance.</summary>
        public const int MaxGuidanceChars = 300;

        /// <summary>The task's id (required).</summary>
        public string Id { get; set; }

        /// <summary>The aim in one line, or null.</summary>
        public string Goal { get; set; }

        /// <summary>The steps (at least one with an id, at most 12).</summary>
        public List<ThespisTaskStep> Steps { get; set; } = new List<ThespisTaskStep>();

        /// <summary>The step ids covered so far.</summary>
        public List<string> Covered { get; set; } = new List<string>();

        /// <summary>The character has done it before: any clear instruction completes it.</summary>
        public bool Learned { get; set; }

        /// <summary>How long it takes in game seconds (20 or under: on the spot), or null.</summary>
        public double? DurationS { get; set; }

        /// <summary>Adds the steps <paramref name="judgment"/> says this line covered. True when any was new.</summary>
        public bool MarkCovered(ThespisTaskJudgment judgment)
        {
            if (judgment == null || (judgment.TaskId != null && Id != null && judgment.TaskId != Id)) return false;
            var added = false;
            foreach (var id in judgment.Covered)
            {
                if (Covered.Contains(id)) continue;
                Covered.Add(id);
                added = true;
            }

            return added;
        }

        /// <summary>Why the server would drop it, or null when it's fine.</summary>
        public string Problem()
        {
            if (string.IsNullOrWhiteSpace(Id)) return "the task needs an id";
            var steps = Steps ?? new List<ThespisTaskStep>();
            if (!steps.Any(s => s != null && !string.IsNullOrWhiteSpace(s.Id))) return "the task needs at least one step with an id";
            if (steps.Count > MaxSteps) return "a task has at most " + MaxSteps + " steps";
            if (steps.Any(s => s?.Guidance != null && s.Guidance.Length > MaxGuidanceChars)) return "a step's guidance is at most " + MaxGuidanceChars + " characters";
            return null;
        }

        /// <summary>The task as THESPIS reads it.</summary>
        public JObject ToJson()
        {
            var steps = new JArray();
            foreach (var s in Steps ?? new List<ThespisTaskStep>())
            {
                if (s == null || string.IsNullOrWhiteSpace(s.Id)) continue;
                var o = new JObject { ["id"] = s.Id };
                if (!string.IsNullOrEmpty(s.Guidance)) o["guidance"] = s.Guidance;
                steps.Add(o);
            }

            var task = new JObject { ["id"] = Id };
            if (!string.IsNullOrEmpty(Goal)) task["goal"] = Goal;
            task["steps"] = steps;
            task["covered"] = new JArray((Covered ?? new List<string>()).Where(c => !string.IsNullOrEmpty(c)).Distinct().Cast<object>().ToArray());
            task["learned"] = Learned;
            if (DurationS.HasValue) task["durationS"] = DurationS.Value;
            return task;
        }
    }

    /// <summary>The live state a character should treat as true this turn (<c>liveState</c>). Send it every turn the character must speak to live values.</summary>
    public sealed class ThespisLiveState
    {
        /// <summary>Readings by key (<c>o2</c>, <c>hull</c>, ...).</summary>
        public Dictionary<string, ThespisReading> Readings { get; set; } = new Dictionary<string, ThespisReading>();

        /// <summary>What's worrying right now, in words.</summary>
        public List<string> Concerns { get; set; } = new List<string>();

        /// <summary>A guided task, or null.</summary>
        public ThespisTask Task { get; set; }

        /// <summary>Other fields, sent as they are.</summary>
        public JObject Extra { get; set; }

        /// <summary>Adds (or replaces) a reading. Returns this, for chaining.</summary>
        public ThespisLiveState Reading(string key, string label, string value, string status = null, string trend = null)
        {
            Readings[key] = new ThespisReading(label, value, status, trend);
            return this;
        }

        /// <summary>The state as THESPIS reads it.</summary>
        public JObject ToJson()
        {
            var o = Extra != null ? (JObject)Extra.DeepClone() : new JObject();
            if (Readings != null && Readings.Count > 0)
            {
                var r = new JObject();
                foreach (var kv in Readings)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                    var one = new JObject();
                    if (kv.Value.Label != null) one["label"] = kv.Value.Label;
                    one["value"] = kv.Value.Value ?? string.Empty;
                    if (kv.Value.Status != null) one["status"] = kv.Value.Status;
                    if (kv.Value.Trend != null) one["trend"] = kv.Value.Trend;
                    r[kv.Key] = one;
                }

                o["readings"] = r;
            }

            if (Concerns != null && Concerns.Count > 0) o["concerns"] = new JArray(Concerns.Where(c => !string.IsNullOrEmpty(c)).Cast<object>().ToArray());
            if (Task != null) o["task"] = Task.ToJson();
            return o;
        }
    }

    /// <summary>A <c>status</c> frame: the reply's progress.</summary>
    public sealed class ThespisStatus
    {
        /// <summary>Creates one.</summary>
        public ThespisStatus(string status, string message)
        {
            Status = status;
            Message = message;
        }

        /// <summary><c>thinking</c>, <c>searching</c>, <c>generating</c>, or the server's own word.</summary>
        public string Status { get; }

        /// <summary>A line to show, or null.</summary>
        public string Message { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            return Status + (Message != null ? ": " + Message : string.Empty);
        }
    }

    /// <summary>
    /// What a character changed in the game (<c>complete.delta</c>), in the product's own vocabulary only (the server
    /// drops anything else). Apply it through the game's own rules; it's fine to ignore parts of it.
    /// </summary>
    public sealed class ThespisDelta
    {
        /// <summary>An empty delta.</summary>
        public ThespisDelta()
            : this(new JObject())
        {
        }

        private ThespisDelta(JObject raw)
        {
            Raw = raw;
            var conditions = new Dictionary<string, string>(StringComparer.Ordinal);
            if (raw["conditions"] is JObject c)
            {
                foreach (var p in c.Properties())
                {
                    var v = JsonRead.Str(c, p.Name);
                    if (v != null) conditions[p.Name] = v;
                }
            }

            Conditions = conditions;
            var telemetry = new Dictionary<string, double>(StringComparer.Ordinal);
            if (raw["telemetry"] is JObject t)
            {
                foreach (var p in t.Properties())
                {
                    var v = JsonRead.Num(p.Value);
                    if (v != null) telemetry[p.Name] = v.Value;
                }
            }

            Telemetry = telemetry;
            Urgency = JsonRead.Str(raw, "urgency");
            Status = JsonRead.Str(raw, "status");
            Alert = JsonRead.Str(raw, "alert");
        }

        /// <summary>Named parts of the world and their new state (<c>scrubber: nominal</c>).</summary>
        public IReadOnlyDictionary<string, string> Conditions { get; }

        /// <summary>Numbers the character set, already clamped to the vocabulary's range.</summary>
        public IReadOnlyDictionary<string, double> Telemetry { get; }

        /// <summary>The overall urgency, or null.</summary>
        public string Urgency { get; }

        /// <summary>The status word, or null.</summary>
        public string Status { get; }

        /// <summary>A short alert (at most 200 characters), or null.</summary>
        public string Alert { get; }

        /// <summary>The delta as the server sent it.</summary>
        public JObject Raw { get; }

        /// <summary>True when it changes nothing.</summary>
        public bool IsEmpty => Conditions.Count == 0 && Telemetry.Count == 0 && Urgency == null && Status == null && Alert == null;

        /// <summary>
        /// Reads a delta from a frame: its <c>delta</c>, else <c>stateDelta</c>, else <c>worldVariablesToSet</c> (as
        /// conditions). Null when the frame has none.
        /// </summary>
        public static ThespisDelta FromFrame(JObject frame)
        {
            if (frame == null) return null;
            if (frame["delta"] is JObject d) return new ThespisDelta((JObject)d.DeepClone());
            if (frame["stateDelta"] is JObject s) return new ThespisDelta((JObject)s.DeepClone());
            if (frame["worldVariablesToSet"] is JObject w) return new ThespisDelta(new JObject { ["conditions"] = w.DeepClone() });
            return null;
        }

        /// <summary>Reads a delta object.</summary>
        public static ThespisDelta Read(JObject delta)
        {
            return new ThespisDelta(delta != null ? (JObject)delta.DeepClone() : new JObject());
        }

        /// <summary>This delta with <paramref name="later"/> on top (its maps merged in, its single values winning).</summary>
        public ThespisDelta Merge(ThespisDelta later)
        {
            if (later == null) return this;
            var o = (JObject)Raw.DeepClone();
            foreach (var p in later.Raw.Properties())
            {
                if (p.Value is JObject inner && o[p.Name] is JObject mine) mine.Merge(inner.DeepClone(), new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace });
                else o[p.Name] = p.Value.DeepClone();
            }

            return new ThespisDelta(o);
        }
    }

    /// <summary>A character's mood (PAD), each 0 to 100.</summary>
    public sealed class ThespisMood
    {
        internal ThespisMood(JObject o)
        {
            Valence = JsonRead.Num(o, "valence") ?? 50;
            Arousal = JsonRead.Num(o, "arousal") ?? 50;
            Dominance = JsonRead.Num(o, "dominance") ?? 50;
        }

        /// <summary>Low: downcast; high: elated.</summary>
        public double Valence { get; }

        /// <summary>Low: calm; high: frantic.</summary>
        public double Arousal { get; }

        /// <summary>Low: timid; high: commanding.</summary>
        public double Dominance { get; }
    }

    /// <summary>The last turn's read of the player (<c>thespisState.last</c>).</summary>
    public sealed class ThespisAppraisal
    {
        internal ThespisAppraisal(JObject o)
        {
            Kind = JsonRead.Str(o, "kind");
            Threat = JsonRead.Num(o, "threat") ?? 0;
            TensionDelta = JsonRead.Num(o, "tension_delta") ?? 0;
            Reason = JsonRead.Str(o, "reason");
            Interpersonal = JsonRead.Str(o, "interpersonal");
            InterpersonalWeight = JsonRead.Num(o, "interpersonal_weight") ?? 0;
            InterpersonalReason = JsonRead.Str(o, "interpersonal_reason");
        }

        /// <summary><c>loader</c> (raised tension), <c>reliever</c> (lowered it) or <c>neutral</c>.</summary>
        public string Kind { get; }

        /// <summary>How threatening the line read, 0 to 100.</summary>
        public double Threat { get; }

        /// <summary>How much this turn moved the tension.</summary>
        public double TensionDelta { get; }

        /// <summary>Why, in words, or null.</summary>
        public string Reason { get; }

        /// <summary>The tone towards the player: <c>hostile</c>, <c>warm</c> or <c>neutral</c>.</summary>
        public string Interpersonal { get; }

        /// <summary>How strongly that tone is still felt, 0 to 100 (it fades).</summary>
        public double InterpersonalWeight { get; }

        /// <summary>What the tone is about, or null.</summary>
        public string InterpersonalReason { get; }
    }

    /// <summary>A character's live state after the turn (<c>thespisState</c>): mood, tension, and whether it's cornered.</summary>
    public sealed class ThespisState
    {
        private ThespisState(JObject raw)
        {
            Raw = raw;
            Mood = new ThespisMood(JsonRead.Obj(raw, "mood"));
            Tension = JsonRead.Num(raw, "tension") ?? 0;
            Cornered = JsonRead.Bool(raw, "cornered");
            BreakPoint = JsonRead.Num(raw, "breakPoint");
            PeakTension = JsonRead.Num(raw, "peak_tension");
            var last = JsonRead.Obj(raw, "last");
            Last = last != null ? new ThespisAppraisal(last) : null;
        }

        /// <summary>The mood (each axis 0 to 100).</summary>
        public ThespisMood Mood { get; }

        /// <summary>The tension meter, 0 to 100.</summary>
        public double Tension { get; }

        /// <summary>Past breaking point: the voice warps until a reliever pulls it back.</summary>
        public bool Cornered { get; }

        /// <summary>Where it breaks, or null.</summary>
        public double? BreakPoint { get; }

        /// <summary>The highest tension so far, or null.</summary>
        public double? PeakTension { get; }

        /// <summary>The last turn's read, or null.</summary>
        public ThespisAppraisal Last { get; }

        /// <summary>The state as the server sent it.</summary>
        public JObject Raw { get; }

        /// <summary>Reads it, or null.</summary>
        public static ThespisState Read(JToken token)
        {
            return token is JObject o ? new ThespisState((JObject)o.DeepClone()) : null;
        }
    }

    /// <summary>The verdict on a guided task for this line (<c>taskJudgment</c>).</summary>
    public sealed class ThespisTaskJudgment
    {
        private ThespisTaskJudgment(JObject raw)
        {
            Raw = raw;
            TaskId = JsonRead.Str(raw, "taskId");
            Covered = JsonRead.StrList(raw, "covered");
            Complete = JsonRead.Bool(raw, "complete");
            Reason = JsonRead.Str(raw, "reason");
        }

        /// <summary>The task.</summary>
        public string TaskId { get; }

        /// <summary>The steps this line conveyed (add them to the task's covered list).</summary>
        public IReadOnlyList<string> Covered { get; }

        /// <summary>The character can do the task now.</summary>
        public bool Complete { get; }

        /// <summary>Why, in words, or null.</summary>
        public string Reason { get; }

        /// <summary>The judgment as the server sent it.</summary>
        public JObject Raw { get; }

        /// <summary>Reads it, or null.</summary>
        public static ThespisTaskJudgment Read(JToken token)
        {
            return token is JObject o ? new ThespisTaskJudgment((JObject)o.DeepClone()) : null;
        }
    }

    /// <summary>The server's estimate of what the turn cost (<c>complete.cost</c>).</summary>
    public sealed class ThespisCost
    {
        private ThespisCost(JObject raw)
        {
            EstimatedUsd = JsonRead.Num(raw, "estimatedUsd") ?? 0;
            Model = JsonRead.Str(raw, "model");
        }

        /// <summary>US dollars, estimated.</summary>
        public double EstimatedUsd { get; }

        /// <summary>The model that wrote the reply (<c>local:{release}</c> for one written on the player's machine).</summary>
        public string Model { get; }

        /// <summary>Reads it, or null.</summary>
        public static ThespisCost Read(JToken token)
        {
            return token is JObject o ? new ThespisCost(o) : null;
        }
    }

    /// <summary>A character's finished reply (the <c>complete</c> frame).</summary>
    public sealed class ThespisReply
    {
        /// <summary>Builds a reply from the <c>complete</c> frame and what streamed before it.</summary>
        public ThespisReply(string personaId, string situationId, JObject complete, string streamedText, ThespisDelta streamedDelta = null)
        {
            Raw = complete ?? new JObject();
            PersonaId = personaId;
            SituationId = situationId;
            StreamedText = streamedText ?? string.Empty;
            var full = JsonRead.Str(Raw, "fullResponse");
            if (string.IsNullOrEmpty(full)) full = JsonRead.Str(Raw, "text");
            Text = string.IsNullOrEmpty(full) ? StreamedText : full;
            var delta = ThespisDelta.FromFrame(Raw);
            Delta = streamedDelta != null ? streamedDelta.Merge(delta) : delta ?? new ThespisDelta();
            State = ThespisState.Read(Raw["thespisState"]);
            TaskJudgment = ThespisTaskJudgment.Read(Raw["taskJudgment"]);
            Cost = ThespisCost.Read(Raw["cost"]);
            var local = JsonRead.Obj(Raw, "local");
            LocalRelease = local != null ? JsonRead.Str(local, "release") : null;
        }

        /// <summary>The character the line went to.</summary>
        public string PersonaId { get; }

        /// <summary>The situation, or null.</summary>
        public string SituationId { get; }

        /// <summary>The whole reply: <c>fullResponse</c> (it corrects what the pieces built), else the streamed text.</summary>
        public string Text { get; }

        /// <summary>The text as it streamed in.</summary>
        public string StreamedText { get; }

        /// <summary>What the character changed (empty when nothing): apply it through the game's own rules.</summary>
        public ThespisDelta Delta { get; }

        /// <summary>The character's mood and tension after the turn, or null.</summary>
        public ThespisState State { get; }

        /// <summary>The guided task's verdict, or null.</summary>
        public ThespisTaskJudgment TaskJudgment { get; }

        /// <summary>The server's cost estimate, or null.</summary>
        public ThespisCost Cost { get; }

        /// <summary>The release that wrote the reply on the player's machine, or null when the server wrote it.</summary>
        public string LocalRelease { get; }

        /// <summary>True when the reply was written on the player's machine.</summary>
        public bool IsLocal => LocalRelease != null;

        /// <summary>The <c>complete</c> frame.</summary>
        public JObject Raw { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            return PersonaId + ": " + Text;
        }
    }

    /// <summary>What <c>/game/thespis/reset-threads</c> did.</summary>
    public sealed class ThespisReset
    {
        /// <summary>Creates one.</summary>
        public ThespisReset(int personas, int deleted)
        {
            Personas = personas;
            Deleted = deleted;
        }

        /// <summary>How many different characters were reset.</summary>
        public int Personas { get; }

        /// <summary>How many stored rows (messages and state) were removed.</summary>
        public int Deleted { get; }
    }
}
