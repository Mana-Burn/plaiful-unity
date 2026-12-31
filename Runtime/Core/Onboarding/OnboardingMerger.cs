using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Where a merged step came from.</summary>
    public enum OnboardingStepOrigin
    {
        /// <summary>A built-in step no server row or cohort changed.</summary>
        BuiltIn,

        /// <summary>A built-in step a server row or the cohort changed.</summary>
        Changed,

        /// <summary>A server-only step.</summary>
        Added,
    }

    /// <summary>
    /// The game's vocabulary, for <see cref="OnboardingMerger.Merge"/> to name kinds the build doesn't know. Each set is
    /// optional (null skips that check). A step with an unknown kind is kept and logged: the game decides what to do
    /// with it.
    /// </summary>
    public sealed class OnboardingMergeOptions
    {
        /// <summary>The action types the build runs.</summary>
        public ICollection<string> ActionTypes { get; set; }

        /// <summary>The condition types the build checks.</summary>
        public ICollection<string> ConditionTypes { get; set; }

        /// <summary>The trigger modes the build runs.</summary>
        public ICollection<string> TriggerModes { get; set; }

        /// <summary>The comparisons the build reads.</summary>
        public ICollection<string> Comparisons { get; set; }

        /// <summary>The intents the build knows.</summary>
        public ICollection<string> Intents { get; set; }

        /// <summary>Write each warning to the SDK's log as well. Default true.</summary>
        public bool LogWarnings { get; set; } = true;

        /// <summary>
        /// Options from the game's onboarding vocabulary (<c>declaration.onboarding.json</c>,
        /// <c>plaiful-onboarding-vocab/1</c>): its <c>actions</c>, <c>conditions</c> and <c>trigger_modes</c> ids, its
        /// <c>comparisons</c> and <c>intents</c>.
        /// </summary>
        public static OnboardingMergeOptions FromVocabulary(JObject vocabulary)
        {
            if (vocabulary == null) throw new ArgumentNullException(nameof(vocabulary));
            return new OnboardingMergeOptions
            {
                ActionTypes = Ids(vocabulary["actions"]),
                ConditionTypes = Ids(vocabulary["conditions"]),
                TriggerModes = Ids(vocabulary["trigger_modes"]),
                Comparisons = Ids(vocabulary["comparisons"]),
                Intents = Ids(vocabulary["intents"]),
            };
        }

        private static ICollection<string> Ids(JToken list)
        {
            if (!(list is JArray a)) return null;
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in a)
            {
                var id = t is JObject o ? OnboardingJson.Text(o["id"]) : OnboardingJson.Text(t);
                if (!string.IsNullOrEmpty(id)) set.Add(id);
            }

            return set;
        }
    }

    /// <summary>
    /// The merged onboarding the game runs: every step (built-in, changed and added) with its resolved parent and
    /// children, the roots in order, and what the merge skipped or didn't recognise. A step switched off
    /// (<see cref="OnboardingStep.IsEnabled"/> false: by a row, or by the cohort's <c>disabled_steps</c>) stays in the
    /// manifest; <see cref="IsActive"/> says whether it and its ancestors are on.
    /// </summary>
    public sealed class OnboardingManifest
    {
        private readonly Dictionary<string, OnboardingStep> _byId;
        private readonly Dictionary<string, OnboardingStepOrigin> _origins;

        internal OnboardingManifest(List<OnboardingStep> steps, List<OnboardingStep> roots, List<OnboardingStep> detached,
            Dictionary<string, OnboardingStepOrigin> origins, List<string> warnings, OnboardingConfig config)
        {
            Steps = steps;
            Roots = roots;
            Detached = detached;
            Warnings = warnings;
            _origins = origins;
            _byId = new Dictionary<string, OnboardingStep>(StringComparer.Ordinal);
            foreach (var s in steps) _byId[s.StepId] = s;
            Version = config?.Version ?? 0;
            Cohort = config?.Cohort ?? OnboardingCohort.Control();
            Source = config?.Source ?? OnboardingSource.BuiltInOnly;
        }

        /// <summary>Every step in the tree, depth first from the roots (each step's children in order).</summary>
        public IReadOnlyList<OnboardingStep> Steps { get; }

        /// <summary>The roots, in order.</summary>
        public IReadOnlyList<OnboardingStep> Roots { get; }

        /// <summary>
        /// Built-in steps a server row took out of their parent's children without giving them a new parent: kept
        /// out of the tree (they'd otherwise fire out of context) and named in <see cref="Warnings"/>.
        /// </summary>
        public IReadOnlyList<OnboardingStep> Detached { get; }

        /// <summary>What the merge skipped or didn't recognise (each also logged unless turned off).</summary>
        public IReadOnlyList<string> Warnings { get; }

        /// <summary>The config version merged (0 for built-in only).</summary>
        public long Version { get; }

        /// <summary>The cohort merged.</summary>
        public OnboardingCohort Cohort { get; }

        /// <summary>Where the config came from.</summary>
        public OnboardingSource Source { get; }

        /// <summary>The step with <paramref name="stepId"/>, or null.</summary>
        public OnboardingStep Get(string stepId)
        {
            return stepId != null && _byId.TryGetValue(stepId, out var s) ? s : null;
        }

        /// <summary>The children of <paramref name="stepId"/>, in order (empty for an unknown id).</summary>
        public IReadOnlyList<OnboardingStep> ChildrenOf(string stepId)
        {
            var s = Get(stepId);
            if (s?.Children == null) return new List<OnboardingStep>();
            return s.Children.Select(Get).Where(c => c != null).ToList();
        }

        /// <summary>Where the step came from (<see cref="OnboardingStepOrigin.BuiltIn"/> for an unknown id).</summary>
        public OnboardingStepOrigin OriginOf(string stepId)
        {
            return stepId != null && _origins.TryGetValue(stepId, out var o) ? o : OnboardingStepOrigin.BuiltIn;
        }

        /// <summary>True when the step is on and so is every ancestor.</summary>
        public bool IsActive(string stepId)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var s = Get(stepId);
            if (s == null) return false;
            while (s != null && seen.Add(s.StepId))
            {
                if (!s.IsEnabled) return false;
                s = Get(s.ParentStepId);
            }

            return true;
        }
    }

    /// <summary>
    /// Merges the build's own steps with the server's onboarding: built-in steps, then the server's rows, then the
    /// player's cohort, so nothing applies twice.
    /// <list type="bullet">
    /// <item>A row changes only the fields it has. Empty text and empty lists never clear; <c>clear</c> does
    /// (<c>"children"</c>, <c>"actions"</c>, <c>"trigger.conditions"</c>, a field name, <c>"trigger.&lt;field&gt;"</c>),
    /// before the row's own fields. Actions, conditions and children are replaced whole when a row has some.</item>
    /// <item>A row with <c>origin: "override"</c> whose step this build doesn't have is skipped (no half steps). An
    /// <c>"added"</c> row is a whole server-only step; if the build has that id after all, it applies as an
    /// override.</item>
    /// <item>The cohort's <c>step_overrides</c> apply the same way, last; its <c>disabled_steps</c> are switched off.</item>
    /// <item>Parents: a row's <c>parent_step_id</c> (or <c>clear: ["parent_step_id"]</c>, a root) wins, then a row's
    /// <c>children</c>, then the built-in tree. A row's <c>children</c> orders and adopts the steps it lists; a built-in
    /// child it doesn't list stays (after the listed ones), so a new build's new step isn't lost to an older row. Only
    /// <c>clear: ["children"]</c> takes built-in children out (they leave the tree: <see cref="OnboardingManifest.Detached"/>).
    /// Children are ordered by their list, then by <c>sort_order</c>.</item>
    /// <item>Kinds the build doesn't know (<see cref="OnboardingMergeOptions"/>) are kept and logged.</item>
    /// <item>A reward-only step (<see cref="OnboardingStep.IsRewardOnly"/>: rewards a tutorial the game runs in its own
    /// code pays through <c>onboarding.reward</c>) is never run, so it's left out: a built-in step or server row with it
    /// isn't in the manifest, a row with it never changes a built-in step of the same id, and the cohort's override or
    /// switch-off of one is ignored. The server never sends one; this is the defence if it does.</item>
    /// </list>
    /// Built-in steps are copied, never changed.
    /// </summary>
    public static class OnboardingMerger
    {
        /// <summary>Merges <paramref name="builtIn"/> with <paramref name="config"/> (null: built-in only).</summary>
        public static OnboardingManifest Merge(IEnumerable<OnboardingStep> builtIn, OnboardingConfig config, OnboardingMergeOptions options = null)
        {
            options = options ?? new OnboardingMergeOptions();
            var warnings = new List<string>();
            var order = new List<string>();
            var all = new Dictionary<string, OnboardingStep>(StringComparer.Ordinal);
            var origins = new Dictionary<string, OnboardingStepOrigin>(StringComparer.Ordinal);
            var builtInIds = new HashSet<string>(StringComparer.Ordinal);
            var builtInChildren = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var builtInParentIds = new Dictionary<string, string>(StringComparer.Ordinal);
            // Reward-only steps: never run, so never in the manifest (and nothing the cohort says about one applies).
            var rewardOnly = new HashSet<string>(StringComparer.Ordinal);

            foreach (var source in builtIn ?? Enumerable.Empty<OnboardingStep>())
            {
                if (source == null || string.IsNullOrEmpty(source.StepId))
                {
                    warnings.Add("A built-in step has no step_id; skipped.");
                    continue;
                }

                if (source.IsRewardOnly)
                {
                    if (!all.ContainsKey(source.StepId)) rewardOnly.Add(source.StepId);
                    continue;
                }

                if (all.ContainsKey(source.StepId))
                {
                    warnings.Add("Built-in step " + source.StepId + " appears twice; the first is used.");
                    continue;
                }

                var copy = source.Clone();
                copy.Origin = null;
                copy.Clear = null;
                all[copy.StepId] = copy;
                order.Add(copy.StepId);
                origins[copy.StepId] = OnboardingStepOrigin.BuiltIn;
                builtInIds.Add(copy.StepId);
                builtInChildren[copy.StepId] = copy.Children != null ? new List<string>(copy.Children) : new List<string>();
                if (!string.IsNullOrEmpty(copy.ParentStepId)) builtInParentIds[copy.StepId] = copy.ParentStepId;
            }

            // The rows' own tree edits: a parent named (or cleared), a children list given (or cleared).
            var rowParent = new Dictionary<string, string>(StringComparer.Ordinal);
            var rowChildren = new HashSet<string>(StringComparer.Ordinal);
            var clearedChildren = new HashSet<string>(StringComparer.Ordinal);

            foreach (var row in config?.Steps ?? new List<OnboardingStep>())
            {
                if (row == null || string.IsNullOrEmpty(row.StepId)) continue;
                var id = row.StepId;
                if (row.IsRewardOnly)
                {
                    if (!all.ContainsKey(id)) rewardOnly.Add(id);
                    continue;
                }

                var origin = row.Origin;
                if (origin != null && origin != "override" && origin != "added")
                {
                    warnings.Add("Server row " + id + " has an unknown origin \"" + origin + "\"; judged by this build's steps.");
                    origin = null;
                }

                if (builtInIds.Contains(id))
                {
                    if (origin == "added") warnings.Add("Server row " + id + " is marked added, but this build has that step; applied as an override.");
                    Apply(all[id], row, rowParent, rowChildren, clearedChildren, warnings);
                    origins[id] = OnboardingStepOrigin.Changed;
                }
                else if (origin == "override")
                {
                    warnings.Add("Server row " + id + " overrides a built-in step this build doesn't have; skipped.");
                }
                else if (all.TryGetValue(id, out var added))
                {
                    Apply(added, row, rowParent, rowChildren, clearedChildren, warnings); // the same added step twice: the later row on top
                }
                else
                {
                    var step = new OnboardingStep { StepId = id };
                    Apply(step, row, rowParent, rowChildren, clearedChildren, warnings);
                    all[id] = step;
                    order.Add(id);
                    origins[id] = OnboardingStepOrigin.Added;
                }
            }

            var cohort = config?.Cohort;
            if (cohort?.StepOverrides != null)
            {
                foreach (var kv in cohort.StepOverrides)
                {
                    if (kv.Value == null || rewardOnly.Contains(kv.Key)) continue;
                    if (!all.TryGetValue(kv.Key, out var target))
                    {
                        warnings.Add("Cohort " + cohort.CohortId + " overrides step " + kv.Key + ", which isn't in this build or the server's steps; skipped.");
                        continue;
                    }

                    var row = kv.Value.Clone();
                    row.StepId = kv.Key;
                    Apply(target, row, rowParent, rowChildren, clearedChildren, warnings);
                    if (origins[kv.Key] == OnboardingStepOrigin.BuiltIn) origins[kv.Key] = OnboardingStepOrigin.Changed;
                }
            }

            if (cohort?.DisabledSteps != null)
            {
                foreach (var id in cohort.DisabledSteps)
                {
                    if (id == null || rewardOnly.Contains(id)) continue;
                    if (!all.TryGetValue(id, out var target))
                    {
                        warnings.Add("Cohort " + cohort.CohortId + " switches off step " + id + ", which isn't here; ignored.");
                        continue;
                    }

                    target.Enabled = false;
                    if (origins[id] == OnboardingStepOrigin.BuiltIn) origins[id] = OnboardingStepOrigin.Changed;
                }
            }

            // Each step's parent.
            var builtInParent = BuiltInParents(order, builtInIds, builtInChildren, builtInParentIds, all);
            var listedBy = new Dictionary<string, string>(StringComparer.Ordinal); // child -> the first row-set list it's in
            foreach (var id in order)
            {
                if (!rowChildren.Contains(id)) continue;
                foreach (var child in all[id].Children ?? new List<string>())
                {
                    if (!all.ContainsKey(child))
                    {
                        warnings.Add("Step " + id + " lists child " + child + ", which isn't a step; ignored.");
                        continue;
                    }

                    if (child == id) continue;
                    if (listedBy.TryGetValue(child, out var other))
                    {
                        if (other != id) warnings.Add("Step " + child + " is listed under both " + other + " and " + id + "; " + other + " is used.");
                        continue;
                    }

                    listedBy[child] = id;
                }
            }

            var parent = new Dictionary<string, string>(StringComparer.Ordinal);
            var detachedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in order)
            {
                string p = null;
                var decided = false;
                if (rowParent.TryGetValue(id, out var named))
                {
                    if (named == null)
                    {
                        decided = true; // cleared: a root
                    }
                    else if (named != id && all.ContainsKey(named))
                    {
                        p = named;
                        decided = true;
                    }
                    else
                    {
                        warnings.Add("Step " + id + " names parent " + named + ", which isn't a step; ignored.");
                    }
                }

                if (!decided && listedBy.TryGetValue(id, out var lister))
                {
                    p = lister;
                    decided = true;
                }

                if (!decided && builtInParent.TryGetValue(id, out var bp))
                {
                    if (clearedChildren.Contains(bp))
                    {
                        detachedIds.Add(id); // a row cleared its built-in parent's children and didn't list it again
                        warnings.Add("Built-in step " + id + " was cleared from " + bp + "'s children and given no new parent; it's left out of the tree.");
                        continue;
                    }

                    p = bp;
                    decided = true;
                }

                if (!decided && !builtInIds.Contains(id) && !string.IsNullOrEmpty(all[id].ParentStepId))
                {
                    warnings.Add("Step " + id + " names parent " + all[id].ParentStepId + ", which isn't a step; it's a root.");
                }

                if (p != null) parent[id] = p;
            }

            // Break cycles: a step whose ancestors lead back to it becomes a root.
            foreach (var id in order)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal) { id };
                var at = id;
                while (parent.TryGetValue(at, out var up))
                {
                    if (!seen.Add(up))
                    {
                        warnings.Add("Step " + at + "'s parents make a loop; it's made a root.");
                        parent.Remove(at);
                        break;
                    }

                    at = up;
                }
            }

            // Children in order: the parent's list (the row's, else the build's), then the rest, then sort_order.
            var position = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < order.Count; i++) position[order[i]] = i;
            var kids = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var id in order)
            {
                if (parent.TryGetValue(id, out var p))
                {
                    if (!kids.TryGetValue(p, out var list)) kids[p] = list = new List<string>();
                    list.Add(id);
                }
            }

            foreach (var id in order)
            {
                var step = all[id];
                var mine = kids.TryGetValue(id, out var k) ? k : new List<string>();
                var listed = rowChildren.Contains(id) ? step.Children ?? new List<string>() : builtInChildren.TryGetValue(id, out var b) ? b : new List<string>();
                var rank = new Dictionary<string, int>(StringComparer.Ordinal);
                for (var i = 0; i < listed.Count; i++)
                {
                    if (!rank.ContainsKey(listed[i])) rank[listed[i]] = i;
                }

                step.Children = mine
                    .OrderBy(c => rank.TryGetValue(c, out var r) ? r : listed.Count + position[c])
                    .ToList()
                    .OrderBy(c => all[c].SortOrder ?? 0)
                    .ToList();
                step.ParentStepId = parent.TryGetValue(id, out var pp) ? pp : null;
                step.Origin = null;
                step.Clear = null;
            }

            var roots = order.Where(id => !parent.ContainsKey(id) && !detachedIds.Contains(id)).Select(id => all[id]).OrderBy(s => s.SortOrder ?? 0).ToList();
            var steps = new List<OnboardingStep>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in roots) Walk(r, all, steps, visited);

            // A step under a detached one is out of the tree too.
            var detached = order.Where(id => !visited.Contains(id)).Select(id => all[id]).ToList();
            foreach (var d in detached)
            {
                if (!detachedIds.Contains(d.StepId)) warnings.Add("Step " + d.StepId + " is under a step that's left out of the tree; it's left out too.");
            }

            CheckKinds(steps, options, warnings);
            if (options.LogWarnings)
            {
                foreach (var w in warnings) PlaifulLog.Warning("Onboarding: " + w);
            }

            return new OnboardingManifest(steps, roots, detached, origins, warnings, config);
        }

        /// <summary>
        /// Applies one partial step (a server row or a cohort override) onto <paramref name="target"/>: its
        /// <c>clear</c> first, then every field it has. Empty text and empty lists change nothing.
        /// </summary>
        public static void ApplyPartial(OnboardingStep target, OnboardingStep row)
        {
            Apply(target, row, null, null, null, null);
        }

        private static void Apply(OnboardingStep target, OnboardingStep row, Dictionary<string, string> rowParent, HashSet<string> rowChildren, HashSet<string> clearedChildren, List<string> warnings)
        {
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (row == null) return;
            var id = target.StepId;
            foreach (var name in row.Clear ?? new List<string>())
            {
                if (string.IsNullOrEmpty(name)) continue;
                if (!ClearField(target, name.Trim()))
                {
                    warnings?.Add("Step " + id + ": can't clear \"" + name + "\"; ignored.");
                    continue;
                }

                if (name == "parent_step_id" && rowParent != null) rowParent[id] = null;
                if (name == "children") clearedChildren?.Add(id);
            }

            if (!string.IsNullOrEmpty(row.DisplayName)) target.DisplayName = row.DisplayName;
            if (!string.IsNullOrEmpty(row.Intent)) target.Intent = row.Intent;
            if (!string.IsNullOrEmpty(row.ParentStepId))
            {
                target.ParentStepId = row.ParentStepId;
                if (rowParent != null) rowParent[id] = row.ParentStepId;
            }

            if (row.SortOrder.HasValue) target.SortOrder = row.SortOrder;
            if (row.SerialChildren.HasValue) target.SerialChildren = row.SerialChildren;
            if (row.IndependentRoot.HasValue) target.IndependentRoot = row.IndependentRoot;
            if (row.IsRequired.HasValue) target.IsRequired = row.IsRequired;
            if (row.Enabled.HasValue) target.Enabled = row.Enabled;
            if (!string.IsNullOrEmpty(row.AnalyticsEvent)) target.AnalyticsEvent = row.AnalyticsEvent;
            if (row.AnalyticsStepNumber.HasValue) target.AnalyticsStepNumber = row.AnalyticsStepNumber;
            if (row.Trigger != null)
            {
                if (target.Trigger == null) target.Trigger = new OnboardingTrigger();
                ApplyTrigger(target.Trigger, row.Trigger);
            }

            if (row.Actions != null && row.Actions.Count > 0) target.Actions = row.Actions.Where(a => a != null).Select(a => a.Clone()).ToList();
            if (row.Children != null && row.Children.Count > 0)
            {
                target.Children = row.Children.Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                rowChildren?.Add(id);
            }

            MergeExtra(target.Extra ?? (target.Extra = new Dictionary<string, JToken>(StringComparer.Ordinal)), row.Extra);
        }

        private static void ApplyTrigger(OnboardingTrigger target, OnboardingTrigger row)
        {
            if (!string.IsNullOrEmpty(row.Mode)) target.Mode = row.Mode;
            if (!string.IsNullOrEmpty(row.EventClassName)) target.EventClassName = row.EventClassName;
            if (row.PollingInterval.HasValue) target.PollingInterval = row.PollingInterval;
            if (row.MaxTriggerCount.HasValue) target.MaxTriggerCount = row.MaxTriggerCount;
            if (row.CooldownSeconds.HasValue) target.CooldownSeconds = row.CooldownSeconds;
            if (row.ConfusionThreshold.HasValue) target.ConfusionThreshold = row.ConfusionThreshold;
            if (row.Conditions != null && row.Conditions.Count > 0) target.Conditions = row.Conditions.Where(c => c != null).Select(c => c.Clone()).ToList();
            MergeExtra(target.Extra ?? (target.Extra = new Dictionary<string, JToken>(StringComparer.Ordinal)), row.Extra);
        }

        private static void MergeExtra(IDictionary<string, JToken> target, IDictionary<string, JToken> row)
        {
            if (row == null) return;
            foreach (var kv in row)
            {
                if (kv.Value == null || kv.Value.Type == JTokenType.Null) continue;
                if (kv.Value.Type == JTokenType.String && ((string)kv.Value).Length == 0) continue;
                if (kv.Value is JArray a && a.Count == 0) continue;
                target[kv.Key] = kv.Value.DeepClone();
            }
        }

        private static bool ClearField(OnboardingStep s, string name)
        {
            switch (name)
            {
                case "step_id":
                case "origin":
                case "clear":
                    return false;
                case "display_name": s.DisplayName = null; return true;
                case "intent": s.Intent = null; return true;
                case "parent_step_id": s.ParentStepId = null; return true;
                case "sort_order": s.SortOrder = null; return true;
                case "serial_children": s.SerialChildren = null; return true;
                case "independent_root": s.IndependentRoot = null; return true;
                case "is_required": s.IsRequired = null; return true;
                case "enabled": s.Enabled = null; return true;
                case "trigger": s.Trigger = null; return true;
                case "actions": s.Actions = new List<OnboardingAction>(); return true;
                case "children": s.Children = new List<string>(); return true;
                case "analytics_event": s.AnalyticsEvent = null; return true;
                case "analytics_step_number": s.AnalyticsStepNumber = null; return true;
            }

            if (name.StartsWith("trigger.", StringComparison.Ordinal))
            {
                var t = s.Trigger;
                var field = name.Substring("trigger.".Length);
                if (field.Length == 0) return false;
                if (t == null) return true;
                switch (field)
                {
                    case "mode": t.Mode = null; return true;
                    case "event_class_name": t.EventClassName = null; return true;
                    case "polling_interval": t.PollingInterval = null; return true;
                    case "conditions": t.Conditions = new List<OnboardingCondition>(); return true;
                    case "max_trigger_count": t.MaxTriggerCount = null; return true;
                    case "cooldown_seconds": t.CooldownSeconds = null; return true;
                    case "confusion_threshold": t.ConfusionThreshold = null; return true;
                    default: t.Extra?.Remove(field); return true;
                }
            }

            s.Extra?.Remove(name);
            return true;
        }

        private static Dictionary<string, string> BuiltInParents(List<string> order, HashSet<string> builtInIds, Dictionary<string, List<string>> children,
            Dictionary<string, string> parentIds, Dictionary<string, OnboardingStep> all)
        {
            var parent = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var id in order)
            {
                if (!builtInIds.Contains(id)) continue;
                foreach (var child in children[id])
                {
                    if (child != id && builtInIds.Contains(child) && !parent.ContainsKey(child)) parent[child] = id;
                }
            }

            foreach (var kv in parentIds)
            {
                if (!parent.ContainsKey(kv.Key) && kv.Value != kv.Key && builtInIds.Contains(kv.Value)) parent[kv.Key] = kv.Value;
            }

            return parent;
        }

        private static void Walk(OnboardingStep step, Dictionary<string, OnboardingStep> all, List<OnboardingStep> into, HashSet<string> visited)
        {
            if (!visited.Add(step.StepId)) return;
            into.Add(step);
            foreach (var c in step.Children)
            {
                if (all.TryGetValue(c, out var child)) Walk(child, all, into, visited);
            }
        }

        private static void CheckKinds(List<OnboardingStep> steps, OnboardingMergeOptions o, List<string> warnings)
        {
            foreach (var s in steps)
            {
                if (o.Intents != null && !string.IsNullOrEmpty(s.Intent) && !o.Intents.Contains(s.Intent)) warnings.Add("Step " + s.StepId + ": unknown intent \"" + s.Intent + "\" (kept).");
                if (s.Trigger != null)
                {
                    if (o.TriggerModes != null && !string.IsNullOrEmpty(s.Trigger.Mode) && !o.TriggerModes.Contains(s.Trigger.Mode)) warnings.Add("Step " + s.StepId + ": unknown trigger mode \"" + s.Trigger.Mode + "\" (kept).");
                    foreach (var c in s.Trigger.Conditions ?? new List<OnboardingCondition>())
                    {
                        if (c == null) continue;
                        if (o.ConditionTypes != null && !string.IsNullOrEmpty(c.Type) && !o.ConditionTypes.Contains(c.Type)) warnings.Add("Step " + s.StepId + ": unknown condition type \"" + c.Type + "\" (kept).");
                        if (o.Comparisons != null && !string.IsNullOrEmpty(c.Comparison) && !o.Comparisons.Contains(c.Comparison)) warnings.Add("Step " + s.StepId + ": unknown comparison \"" + c.Comparison + "\" (kept).");
                    }
                }

                foreach (var a in s.Actions ?? new List<OnboardingAction>())
                {
                    if (a == null) continue;
                    if (o.ActionTypes != null && (string.IsNullOrEmpty(a.Type) || !o.ActionTypes.Contains(a.Type))) warnings.Add("Step " + s.StepId + ": unknown action type \"" + a.Type + "\" (kept).");
                }
            }
        }
    }
}
