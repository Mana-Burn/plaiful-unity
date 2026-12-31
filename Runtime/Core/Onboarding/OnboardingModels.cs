using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// One onboarding step (FTUE), in the platform's step model (snake_case JSON). Every field but <see cref="StepId"/>
    /// is optional: on a server row or a cohort override, a missing field keeps the built-in value, and an empty list
    /// or empty text never clears anything (only <see cref="Clear"/> does). The kinds that go in it (action and
    /// condition types, trigger modes, comparisons, intents) are the game's own vocabulary; fields the SDK doesn't name
    /// are kept in <see cref="Extra"/>.
    /// </summary>
    [Preserve]
    public sealed class OnboardingStep
    {
        /// <summary>The step's stable id (the same in every environment; a built-in step's id is its override's).</summary>
        [JsonProperty("step_id")] public string StepId { get; set; }

        /// <summary>The name shown to authors.</summary>
        [JsonProperty("display_name", NullValueHandling = NullValueHandling.Ignore)] public string DisplayName { get; set; }

        /// <summary>What the step is for, in the game's vocabulary (for example <c>Teach</c>, <c>Prod</c>, <c>Celebrate</c>).</summary>
        [JsonProperty("intent", NullValueHandling = NullValueHandling.Ignore)] public string Intent { get; set; }

        /// <summary>The parent step's id; null for a root. In a merged manifest it's the resolved parent.</summary>
        [JsonProperty("parent_step_id", NullValueHandling = NullValueHandling.Ignore)] public string ParentStepId { get; set; }

        /// <summary>The step's place among its siblings (lower first).</summary>
        [JsonProperty("sort_order", NullValueHandling = NullValueHandling.Ignore)] public int? SortOrder { get; set; }

        /// <summary>True: the children run one at a time, in order; false: all together.</summary>
        [JsonProperty("serial_children", NullValueHandling = NullValueHandling.Ignore)] public bool? SerialChildren { get; set; }

        /// <summary>True: a root that doesn't wait for earlier roots.</summary>
        [JsonProperty("independent_root", NullValueHandling = NullValueHandling.Ignore)] public bool? IndependentRoot { get; set; }

        /// <summary>True: onboarding isn't complete until this step is.</summary>
        [JsonProperty("is_required", NullValueHandling = NullValueHandling.Ignore)] public bool? IsRequired { get; set; }

        /// <summary>Whether the step is on. Null means on (see <see cref="IsEnabled"/>).</summary>
        [JsonProperty("enabled", NullValueHandling = NullValueHandling.Ignore)] public bool? Enabled { get; set; }

        /// <summary>When the step fires.</summary>
        [JsonProperty("trigger", NullValueHandling = NullValueHandling.Ignore)] public OnboardingTrigger Trigger { get; set; }

        /// <summary>What the step does, in order.</summary>
        [JsonProperty("actions", NullValueHandling = NullValueHandling.Ignore)] public List<OnboardingAction> Actions { get; set; }

        /// <summary>The children's ids, in order. In a merged manifest, the resolved children.</summary>
        [JsonProperty("children", NullValueHandling = NullValueHandling.Ignore)] public List<string> Children { get; set; }

        /// <summary>The game's own analytics event name for this step, if it has one.</summary>
        [JsonProperty("analytics_event", NullValueHandling = NullValueHandling.Ignore)] public string AnalyticsEvent { get; set; }

        /// <summary>The step's number in the funnel (sent as <c>step_number</c>).</summary>
        [JsonProperty("analytics_step_number", NullValueHandling = NullValueHandling.Ignore)] public int? AnalyticsStepNumber { get; set; }

        /// <summary>
        /// True on a reward-only server step: rewards a tutorial the game runs in its own code pays through its
        /// <c>onboarding.reward</c> action, once per player. It's never run as onboarding:
        /// <see cref="OnboardingMerger.Merge"/> leaves it out, so the game's runner never schedules it. The server
        /// leaves it out of the launch read too; the SDK skips one anyway.
        /// </summary>
        [JsonProperty("reward_only", NullValueHandling = NullValueHandling.Ignore)] public bool? RewardOnly { get; set; }

        /// <summary>
        /// On a server row: <c>"override"</c> (changes a built-in step) or <c>"added"</c> (a server-only step). Null on
        /// built-in steps and in a merged manifest.
        /// </summary>
        [JsonProperty("origin", NullValueHandling = NullValueHandling.Ignore)] public string Origin { get; set; }

        /// <summary>
        /// On a server row or cohort override: what to clear before the row's own fields apply. <c>"children"</c>,
        /// <c>"actions"</c>, <c>"trigger.conditions"</c>, any field name (<c>"display_name"</c>), or
        /// <c>"trigger.&lt;field&gt;"</c>. Null in a merged manifest.
        /// </summary>
        [JsonProperty("clear", NullValueHandling = NullValueHandling.Ignore)] public List<string> Clear { get; set; }

        /// <summary>Every other field, kept as sent (the game's own step fields).</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>(StringComparer.Ordinal);

        /// <summary>True unless <see cref="Enabled"/> is false.</summary>
        [JsonIgnore] public bool IsEnabled => Enabled != false;

        /// <summary>True when <see cref="RewardOnly"/> is true: a step that only pays, never run.</summary>
        [JsonIgnore] public bool IsRewardOnly => RewardOnly == true;

        /// <summary>A deep copy.</summary>
        public OnboardingStep Clone()
        {
            var c = (OnboardingStep)MemberwiseClone();
            c.Trigger = Trigger?.Clone();
            c.Actions = Actions?.Select(a => a?.Clone()).ToList();
            c.Children = Children != null ? new List<string>(Children) : null;
            c.Clear = Clear != null ? new List<string>(Clear) : null;
            c.Extra = OnboardingJson.CloneExtra(Extra);
            return c;
        }

        /// <summary>The step as JSON (absent fields left out).</summary>
        public JObject ToJson()
        {
            return JObject.FromObject(this, OnboardingJson.Serializer);
        }

        /// <summary>Reads a step from JSON; throws <see cref="JsonException"/> when it isn't one.</summary>
        public static OnboardingStep FromJson(JToken json)
        {
            if (!(json is JObject o)) throw new JsonSerializationException("A step is a JSON object.");
            var step = OnboardingJson.Normalize(o).ToObject<OnboardingStep>(OnboardingJson.Serializer);
            if (step == null) throw new JsonSerializationException("A step is a JSON object.");
            if (step.Extra == null) step.Extra = new Dictionary<string, JToken>(StringComparer.Ordinal);
            return step;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return StepId + (DisplayName != null ? " (" + DisplayName + ")" : string.Empty);
        }
    }

    /// <summary>When a step fires. Every field optional (a missing one keeps the built-in value).</summary>
    [Preserve]
    public sealed class OnboardingTrigger
    {
        /// <summary>The game's trigger mode (for example <c>Immediate</c>, <c>Polling</c>, <c>EventDriven</c>).</summary>
        [JsonProperty("mode", NullValueHandling = NullValueHandling.Ignore)] public string Mode { get; set; }

        /// <summary>The game event an event-driven trigger waits for.</summary>
        [JsonProperty("event_class_name", NullValueHandling = NullValueHandling.Ignore)] public string EventClassName { get; set; }

        /// <summary>Seconds between checks for a polling trigger.</summary>
        [JsonProperty("polling_interval", NullValueHandling = NullValueHandling.Ignore)] public double? PollingInterval { get; set; }

        /// <summary>The conditions, all of which must pass.</summary>
        [JsonProperty("conditions", NullValueHandling = NullValueHandling.Ignore)] public List<OnboardingCondition> Conditions { get; set; }

        /// <summary>The most times the step fires.</summary>
        [JsonProperty("max_trigger_count", NullValueHandling = NullValueHandling.Ignore)] public int? MaxTriggerCount { get; set; }

        /// <summary>Seconds before it may fire again.</summary>
        [JsonProperty("cooldown_seconds", NullValueHandling = NullValueHandling.Ignore)] public double? CooldownSeconds { get; set; }

        /// <summary>How confused the player must seem before a prod fires (the game's own measure).</summary>
        [JsonProperty("confusion_threshold", NullValueHandling = NullValueHandling.Ignore)] public double? ConfusionThreshold { get; set; }

        /// <summary>Every other field, kept as sent.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>(StringComparer.Ordinal);

        /// <summary>A deep copy.</summary>
        public OnboardingTrigger Clone()
        {
            var c = (OnboardingTrigger)MemberwiseClone();
            c.Conditions = Conditions?.Select(x => x?.Clone()).ToList();
            c.Extra = OnboardingJson.CloneExtra(Extra);
            return c;
        }
    }

    /// <summary>One trigger condition: a kind from the game's vocabulary and the value it reads.</summary>
    [Preserve]
    public sealed class OnboardingCondition
    {
        /// <summary>The game's condition kind (for example <c>PlayerLevel</c>).</summary>
        [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)] public string Type { get; set; }

        /// <summary>The comparison (for example <c>GreaterThanOrEqual</c>).</summary>
        [JsonProperty("comparison", NullValueHandling = NullValueHandling.Ignore)] public string Comparison { get; set; }

        /// <summary>The text value, for kinds that read one.</summary>
        [JsonProperty("string_value", NullValueHandling = NullValueHandling.Ignore)] public string StringValue { get; set; }

        /// <summary>The number value, for kinds that read one.</summary>
        [JsonProperty("numeric_value", NullValueHandling = NullValueHandling.Ignore)] public double? NumericValue { get; set; }

        /// <summary>True: the condition passes when it would fail.</summary>
        [JsonProperty("invert", NullValueHandling = NullValueHandling.Ignore)] public bool? Invert { get; set; }

        /// <summary>Every other field, kept as sent.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Extra { get; set; } = new Dictionary<string, JToken>(StringComparer.Ordinal);

        /// <summary>A deep copy.</summary>
        public OnboardingCondition Clone()
        {
            var c = (OnboardingCondition)MemberwiseClone();
            c.Extra = OnboardingJson.CloneExtra(Extra);
            return c;
        }
    }

    /// <summary>
    /// One action of a step: <see cref="Type"/>, from the game's vocabulary, and that type's own fields in
    /// <see cref="Fields"/> (<c>dialogue_text</c>, <c>target_element_tag</c>…), kept as sent.
    /// </summary>
    [Preserve]
    public sealed class OnboardingAction
    {
        /// <summary>Creates an empty action.</summary>
        public OnboardingAction()
        {
        }

        /// <summary>Creates an action of <paramref name="type"/>.</summary>
        public OnboardingAction(string type)
        {
            Type = type;
        }

        /// <summary>The game's action kind (for example <c>Popup</c>).</summary>
        [JsonProperty("type", NullValueHandling = NullValueHandling.Ignore)] public string Type { get; set; }

        /// <summary>The type's own fields.</summary>
        [JsonExtensionData] public IDictionary<string, JToken> Fields { get; set; } = new Dictionary<string, JToken>(StringComparer.Ordinal);

        /// <summary>True when the field is present and not null.</summary>
        public bool Has(string name)
        {
            return Fields != null && Fields.TryGetValue(name, out var t) && t != null && t.Type != JTokenType.Null;
        }

        /// <summary>A text field, or null.</summary>
        public string GetString(string name)
        {
            return Has(name) ? OnboardingJson.Text(Fields[name]) : null;
        }

        /// <summary>A number field, or null.</summary>
        public double? GetNumber(string name)
        {
            return Has(name) ? JsonRead.Num(Fields[name]) : null;
        }

        /// <summary>A true/false field, or null.</summary>
        public bool? GetBool(string name)
        {
            if (!Has(name)) return null;
            var t = Fields[name];
            return t.Type == JTokenType.Boolean ? (bool)t : (bool?)null;
        }

        /// <summary>Sets a field (null removes it). Returns this action.</summary>
        public OnboardingAction Set(string name, object value)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (Fields == null) Fields = new Dictionary<string, JToken>(StringComparer.Ordinal);
            if (value == null) Fields.Remove(name);
            else Fields[name] = value as JToken ?? JToken.FromObject(value);
            return this;
        }

        /// <summary>A deep copy.</summary>
        public OnboardingAction Clone()
        {
            return new OnboardingAction(Type) { Fields = OnboardingJson.CloneExtra(Fields) };
        }
    }

    /// <summary>The player's cohort in the onboarding experiment: overrides on top of the steps, and steps switched off.</summary>
    [Preserve]
    public sealed class OnboardingCohort
    {
        /// <summary>The cohort a player in none is in.</summary>
        public const string ControlId = "control";

        /// <summary>The experiment (<c>"ftue"</c>).</summary>
        public string Experiment { get; set; } = "ftue";

        /// <summary>The cohort's id (<see cref="ControlId"/> when the player is in none); null when it couldn't be read (offline with nothing kept).</summary>
        public string CohortId { get; set; }

        /// <summary>The cohort's name, or null.</summary>
        public string Name { get; set; }

        /// <summary>Partial steps by step id, applied after the server rows.</summary>
        public IDictionary<string, OnboardingStep> StepOverrides { get; set; } = new Dictionary<string, OnboardingStep>(StringComparer.Ordinal);

        /// <summary>Steps this cohort switches off.</summary>
        public IList<string> DisabledSteps { get; set; } = new List<string>();

        /// <summary>When the player was assigned (as sent), or null.</summary>
        public string AssignedAt { get; set; }

        /// <summary>True for the control cohort (no overrides).</summary>
        public bool IsControl => CohortId == ControlId;

        /// <summary>The control cohort.</summary>
        public static OnboardingCohort Control()
        {
            return new OnboardingCohort { CohortId = ControlId };
        }

        /// <summary>Reads the reply's <c>cohort</c>; null or a missing id is the control cohort. Bad override rows are skipped (and named in <paramref name="problems"/>).</summary>
        public static OnboardingCohort Read(JToken json, ICollection<string> problems = null)
        {
            if (!(json is JObject o)) return Control();
            var c = new OnboardingCohort
            {
                Experiment = OnboardingJson.Text(o["experiment"]) ?? "ftue",
                CohortId = OnboardingJson.Text(o["cohort_id"]) ?? ControlId,
                Name = OnboardingJson.Text(o["name"]),
                AssignedAt = OnboardingJson.Text(o["assigned_at"]),
            };
            if (o["step_overrides"] is JObject overrides)
            {
                foreach (var p in overrides.Properties())
                {
                    if (!(p.Value is JObject row))
                    {
                        problems?.Add("cohort " + c.CohortId + ": the override for " + p.Name + " isn't an object; skipped.");
                        continue;
                    }

                    try
                    {
                        var step = OnboardingStep.FromJson(row);
                        step.StepId = p.Name;
                        c.StepOverrides[p.Name] = step;
                    }
                    catch (Exception e) when (e is JsonException || e is ArgumentException || e is FormatException || e is InvalidCastException || e is OverflowException)
                    {
                        problems?.Add("cohort " + c.CohortId + ": the override for " + p.Name + " couldn't be read (" + e.Message + "); skipped.");
                    }
                }
            }

            if (o["disabled_steps"] is JArray disabled)
            {
                foreach (var t in disabled)
                {
                    var id = OnboardingJson.Text(t);
                    if (!string.IsNullOrEmpty(id)) c.DisabledSteps.Add(id);
                }
            }

            return c;
        }

        /// <summary>The cohort as the reply's JSON.</summary>
        public JObject ToJson()
        {
            var overrides = new JObject();
            foreach (var kv in StepOverrides ?? new Dictionary<string, OnboardingStep>())
            {
                if (kv.Value != null) overrides[kv.Key] = kv.Value.ToJson();
            }

            return new JObject
            {
                ["experiment"] = Experiment,
                ["cohort_id"] = CohortId,
                ["name"] = Name,
                ["step_overrides"] = overrides,
                ["disabled_steps"] = new JArray((DisabledSteps ?? new List<string>()).Cast<object>().ToArray()),
                ["assigned_at"] = AssignedAt,
            };
        }
    }

    /// <summary>Where an <see cref="OnboardingConfig"/> came from.</summary>
    public enum OnboardingSource
    {
        /// <summary>Downloaded now.</summary>
        Network,

        /// <summary>The copy kept on the device: confirmed current by the server (<c>304</c>; <see cref="OnboardingConfig.IsCurrent"/>), or served because the server couldn't be reached.</summary>
        Cache,

        /// <summary>No server steps: the game has none yet (<c>404</c>), or they couldn't be read and none were kept. Run the built-in steps.</summary>
        BuiltInOnly,
    }

    /// <summary>
    /// The game's onboarding from its own gateway (<c>GET /game/onboarding</c>): the config version, the server's rows
    /// (overrides of built-in steps and server-only steps, unmerged) and the player's cohort. Merge it onto the build's
    /// own steps with <see cref="OnboardingMerger.Merge"/>.
    /// </summary>
    public sealed class OnboardingConfig
    {
        /// <summary>The product (as the server sent it), or null.</summary>
        public string Product { get; set; }

        /// <summary>The environment (as the server sent it), or null.</summary>
        public string Environment { get; set; }

        /// <summary>The config version (0 when built-in only).</summary>
        public long Version { get; set; }

        /// <summary>When the config was last changed (as sent), or null.</summary>
        public string UpdatedAt { get; set; }

        /// <summary>The server's rows, in the order sent.</summary>
        public IReadOnlyList<OnboardingStep> Steps { get; set; } = new List<OnboardingStep>();

        /// <summary>The player's cohort (never null).</summary>
        public OnboardingCohort Cohort { get; set; } = OnboardingCohort.Control();

        /// <summary>Where this came from.</summary>
        public OnboardingSource Source { get; set; }

        /// <summary>True when it's the server's current config (downloaded now, or a <c>304</c> confirmed the kept copy).</summary>
        public bool IsCurrent { get; set; }

        /// <summary>The <c>ETag</c> (<c>"v{version}-{cohort_id}"</c>), or null.</summary>
        public string ETag { get; set; }

        /// <summary>When it was downloaded (UTC), or null.</summary>
        public DateTime? FetchedAtUtc { get; set; }

        /// <summary>Why it isn't current: the refresh's error (offline, <c>401</c>…), or why it's built-in only. Null when current.</summary>
        public PlaifulError Error { get; set; }

        /// <summary>Rows that couldn't be read and were skipped.</summary>
        public IReadOnlyList<string> Problems { get; set; } = new List<string>();

        /// <summary>
        /// Built-in steps only. <paramref name="cohortId"/> is <see cref="OnboardingCohort.ControlId"/> when the game has
        /// no server onboarding (<c>404</c>), null when it couldn't be read.
        /// </summary>
        public static OnboardingConfig BuiltInOnly(PlaifulError why, string cohortId = null)
        {
            return new OnboardingConfig
            {
                Source = OnboardingSource.BuiltInOnly,
                Cohort = new OnboardingCohort { CohortId = cohortId },
                Error = why,
            };
        }

        /// <summary>
        /// Reads the reply's body. Null (and <paramref name="error"/>) when it isn't the expected shape: an object with
        /// a numeric <c>version</c> and a <c>steps</c> list. A row without a <c>step_id</c>, or that can't be read, is
        /// skipped and named in <see cref="Problems"/>.
        /// </summary>
        public static OnboardingConfig Parse(JToken body, out string error)
        {
            error = null;
            if (!(body is JObject raw))
            {
                error = "the reply isn't a JSON object";
                return null;
            }

            var o = OnboardingJson.Normalize(raw);
            var version = JsonRead.Long(o["version"]);
            if (version == null)
            {
                error = "the reply has no numeric version";
                return null;
            }

            if (o["steps"] != null && o["steps"].Type != JTokenType.Null && !(o["steps"] is JArray))
            {
                error = "the reply's steps isn't a list";
                return null;
            }

            var problems = new List<string>();
            var steps = new List<OnboardingStep>();
            if (o["steps"] is JArray rows)
            {
                for (var i = 0; i < rows.Count; i++)
                {
                    try
                    {
                        var step = OnboardingStep.FromJson(rows[i]);
                        if (string.IsNullOrEmpty(step.StepId))
                        {
                            problems.Add("steps[" + i + "] has no step_id; skipped.");
                            continue;
                        }

                        steps.Add(step);
                    }
                    catch (Exception e) when (e is JsonException || e is ArgumentException || e is FormatException || e is InvalidCastException || e is OverflowException)
                    {
                        problems.Add("steps[" + i + "] couldn't be read (" + e.Message + "); skipped.");
                    }
                }
            }

            return new OnboardingConfig
            {
                Product = OnboardingJson.Text(o["product"]),
                Environment = OnboardingJson.Text(o["environment"]),
                Version = version.Value,
                UpdatedAt = OnboardingJson.Text(o["updated_at"]),
                Steps = steps,
                Cohort = OnboardingCohort.Read(o["cohort"], problems),
                Problems = problems,
            };
        }
    }

    /// <summary>
    /// A build's built-in steps, as the file <c>plaiful onboarding builtin publish [file] --build &lt;v&gt;</c> reads
    /// (<c>{ "schema": "plaiful-onboarding-builtin/1", "build", "steps": [whole steps] }</c>). The CMS shows them as the
    /// read-only base the server's rows override. Write one from the game's own step assets with
    /// <see cref="Export"/>, and check it with <see cref="Validate"/> first.
    /// </summary>
    public sealed class OnboardingBuiltInManifest
    {
        /// <summary>The file's schema name.</summary>
        public const string Schema = "plaiful-onboarding-builtin/1";

        /// <summary>The build these steps ship in (the game's version, as it sends <c>?build=</c>).</summary>
        public string Build { get; set; }

        /// <summary>Every built-in step, whole (children by id).</summary>
        public IList<OnboardingStep> Steps { get; set; } = new List<OnboardingStep>();

        /// <summary>A manifest of <paramref name="steps"/> (copied) for <paramref name="build"/>.</summary>
        public static OnboardingBuiltInManifest Export(string build, IEnumerable<OnboardingStep> steps)
        {
            return new OnboardingBuiltInManifest
            {
                Build = build,
                Steps = (steps ?? Enumerable.Empty<OnboardingStep>()).Where(s => s != null).Select(s => s.Clone()).ToList(),
            };
        }

        /// <summary>
        /// What would make the publish wrong: no build, a step with no id, the same id twice, a server-only field
        /// (<c>origin</c>, <c>clear</c>, <c>reward_only</c>), a child or parent that isn't a step, a step under two parents, or a parent id
        /// that disagrees with the parent's children. Empty when it's fine.
        /// </summary>
        public IReadOnlyList<string> Validate()
        {
            var problems = new List<string>();
            if (string.IsNullOrWhiteSpace(Build)) problems.Add("build is empty: set it to the build's version (the ?build= the game sends).");
            var ids = new Dictionary<string, OnboardingStep>(StringComparer.Ordinal);
            for (var i = 0; i < (Steps?.Count ?? 0); i++)
            {
                var s = Steps[i];
                if (s == null || string.IsNullOrEmpty(s.StepId))
                {
                    problems.Add("steps[" + i + "] has no step_id.");
                    continue;
                }

                if (ids.ContainsKey(s.StepId)) problems.Add("step " + s.StepId + " appears twice.");
                else ids[s.StepId] = s;
                if (s.Origin != null || s.Clear != null) problems.Add("step " + s.StepId + ": origin and clear belong on server rows, not built-in steps.");
                if (s.IsRewardOnly) problems.Add("step " + s.StepId + ": reward_only belongs on a server step (plaiful onboarding steps push), not a step the build runs.");
            }

            var parentOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var s in ids.Values)
            {
                foreach (var child in s.Children ?? new List<string>())
                {
                    if (!ids.ContainsKey(child)) problems.Add("step " + s.StepId + ": child " + child + " isn't a step.");
                    else if (parentOf.TryGetValue(child, out var other) && other != s.StepId) problems.Add("step " + child + " is a child of both " + other + " and " + s.StepId + ".");
                    else parentOf[child] = s.StepId;
                }
            }

            foreach (var s in ids.Values)
            {
                if (string.IsNullOrEmpty(s.ParentStepId)) continue;
                if (!ids.ContainsKey(s.ParentStepId)) problems.Add("step " + s.StepId + ": parent " + s.ParentStepId + " isn't a step.");
                else if (parentOf.TryGetValue(s.StepId, out var listed) && listed != s.ParentStepId) problems.Add("step " + s.StepId + ": parent_step_id " + s.ParentStepId + " but it's listed under " + listed + ".");
            }

            return problems;
        }

        /// <summary>The file's JSON.</summary>
        public JObject ToJson()
        {
            return new JObject
            {
                ["schema"] = Schema,
                ["build"] = Build,
                ["steps"] = new JArray((Steps ?? new List<OnboardingStep>()).Where(s => s != null).Select(s => (object)s.ToJson()).ToArray()),
            };
        }

        /// <summary>The file's text (indented, UTF-8 without a BOM when written).</summary>
        public string ToFileText()
        {
            return ToJson().ToString(Formatting.Indented);
        }

        /// <summary>Reads a manifest file's JSON; throws <see cref="JsonException"/> when it isn't one.</summary>
        public static OnboardingBuiltInManifest FromJson(JToken json)
        {
            if (!(json is JObject o) || OnboardingJson.Text(o["schema"]) != Schema) throw new JsonSerializationException("Not a " + Schema + " file.");
            var m = new OnboardingBuiltInManifest { Build = OnboardingJson.Text(o["build"]) };
            if (o["steps"] is JArray steps)
            {
                foreach (var t in steps) m.Steps.Add(OnboardingStep.FromJson(t));
            }

            return m;
        }
    }

    /// <summary>The standard onboarding analytics events and user properties, the same for every game.</summary>
    public static class OnboardingEvents
    {
        /// <summary>A step fired.</summary>
        public const string StepTriggered = "onboarding_step_triggered";

        /// <summary>A step finished (with <c>duration_ms</c>).</summary>
        public const string StepCompleted = "onboarding_step_completed";

        /// <summary>A step was skipped (with <c>reason</c>).</summary>
        public const string StepSkipped = "onboarding_step_skipped";

        /// <summary>Onboarding finished (with <c>session_count</c> and <c>duration_ms</c>).</summary>
        public const string Completed = "onboarding_completed";

        /// <summary>The user property naming the player's cohort id.</summary>
        public const string CohortIdProperty = "onboarding_cohort_id";

        /// <summary>The user property naming the player's cohort.</summary>
        public const string CohortNameProperty = "onboarding_cohort_name";
    }

    /// <summary>JSON helpers for onboarding.</summary>
    internal static class OnboardingJson
    {
        internal static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            DateParseHandling = DateParseHandling.None,
            MissingMemberHandling = MissingMemberHandling.Ignore,
        });

        /// <summary>
        /// A copy whose dates are plain text: JSON read with Json.NET's defaults (the SDK's cache, the profile) turns
        /// ISO strings into dates, which the step model keeps as text.
        /// </summary>
        internal static JObject Normalize(JObject o)
        {
            if (o == null) return null;
            if (!HasDates(o)) return o;
            using (var text = new StringReader(o.ToString(Formatting.None)))
            using (var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None })
            {
                return JObject.Load(reader);
            }
        }

        internal static string Text(JToken t)
        {
            if (t == null) return null;
            switch (t.Type)
            {
                case JTokenType.String:
                    return (string)t;
                case JTokenType.Date:
                    return ((DateTime)t).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
                case JTokenType.Integer:
                case JTokenType.Float:
                case JTokenType.Boolean:
                    return Convert.ToString(((JValue)t).Value, CultureInfo.InvariantCulture);
                default:
                    return null;
            }
        }

        internal static IDictionary<string, JToken> CloneExtra(IDictionary<string, JToken> extra)
        {
            var c = new Dictionary<string, JToken>(StringComparer.Ordinal);
            if (extra == null) return c;
            foreach (var kv in extra) c[kv.Key] = kv.Value?.DeepClone();
            return c;
        }

        private static bool HasDates(JToken t)
        {
            if (t.Type == JTokenType.Date) return true;
            foreach (var child in t.Children())
            {
                if (HasDates(child)) return true;
            }

            return false;
        }
    }
}
