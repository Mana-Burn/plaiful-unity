using System;
using System.Collections.Generic;

namespace PlaifulSdk
{
    /// <summary>
    /// Sends the standard onboarding events, the same for every game, so the CMS's funnel reads them: each step event
    /// carries <c>step_id</c>, <c>intent</c>, <c>step_number</c>, <c>cohort_id</c> and <c>config_version</c>, and every
    /// event sets the user properties <c>onboarding_cohort_id</c> and <c>onboarding_cohort_name</c>. The cohort and
    /// version come from the last config loaded (<see cref="Use"/>). A game may send only some of the events.
    /// </summary>
    public sealed class OnboardingTracker
    {
        private readonly Func<string, IDictionary<string, object>, IDictionary<string, object>, bool> _track;

        /// <summary>Creates a tracker that sends through <paramref name="track"/> (event, properties, user properties; false when dropped).</summary>
        public OnboardingTracker(Func<string, IDictionary<string, object>, IDictionary<string, object>, bool> track)
        {
            _track = track ?? throw new ArgumentNullException(nameof(track));
        }

        /// <summary>The cohort id sent (null when it couldn't be read).</summary>
        public string CohortId { get; private set; }

        /// <summary>The cohort's name sent, or null.</summary>
        public string CohortName { get; private set; }

        /// <summary>The config version sent (0 for built-in only).</summary>
        public long ConfigVersion { get; private set; }

        /// <summary>Takes the cohort and version from <paramref name="config"/> (the SDK calls it after each load).</summary>
        public void Use(OnboardingConfig config)
        {
            CohortId = config?.Cohort?.CohortId;
            CohortName = config?.Cohort?.Name;
            ConfigVersion = config?.Version ?? 0;
        }

        /// <summary><c>onboarding_step_triggered</c> for a step.</summary>
        public bool Triggered(OnboardingStep step)
        {
            if (step == null) throw new ArgumentNullException(nameof(step));
            return Triggered(step.StepId, step.Intent, step.AnalyticsStepNumber);
        }

        /// <summary><c>onboarding_step_triggered</c>.</summary>
        public bool Triggered(string stepId, string intent = null, int? stepNumber = null)
        {
            return Send(OnboardingEvents.StepTriggered, StepProperties(stepId, intent, stepNumber));
        }

        /// <summary><c>onboarding_step_completed</c> for a step, with how long it took.</summary>
        public bool Completed(OnboardingStep step, long durationMs)
        {
            if (step == null) throw new ArgumentNullException(nameof(step));
            return Completed(step.StepId, durationMs, step.Intent, step.AnalyticsStepNumber);
        }

        /// <summary><c>onboarding_step_completed</c>, with <c>duration_ms</c>.</summary>
        public bool Completed(string stepId, long durationMs, string intent = null, int? stepNumber = null)
        {
            var p = StepProperties(stepId, intent, stepNumber);
            p["duration_ms"] = Math.Max(0, durationMs);
            return Send(OnboardingEvents.StepCompleted, p);
        }

        /// <summary><c>onboarding_step_skipped</c> for a step, with why.</summary>
        public bool Skipped(OnboardingStep step, string reason)
        {
            if (step == null) throw new ArgumentNullException(nameof(step));
            return Skipped(step.StepId, reason, step.Intent, step.AnalyticsStepNumber);
        }

        /// <summary><c>onboarding_step_skipped</c>, with <c>reason</c> (the game's own words: <c>player_closed</c>, <c>already_known</c>…).</summary>
        public bool Skipped(string stepId, string reason, string intent = null, int? stepNumber = null)
        {
            var p = StepProperties(stepId, intent, stepNumber);
            if (!string.IsNullOrEmpty(reason)) p["reason"] = reason;
            return Send(OnboardingEvents.StepSkipped, p);
        }

        /// <summary><c>onboarding_completed</c>, with the player's session count and how long onboarding took.</summary>
        public bool OnboardingCompleted(int sessionCount, long durationMs)
        {
            var p = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["config_version"] = ConfigVersion,
                ["session_count"] = Math.Max(0, sessionCount),
                ["duration_ms"] = Math.Max(0, durationMs),
            };
            if (CohortId != null) p["cohort_id"] = CohortId;
            return Send(OnboardingEvents.Completed, p);
        }

        private Dictionary<string, object> StepProperties(string stepId, string intent, int? stepNumber)
        {
            if (string.IsNullOrEmpty(stepId)) throw new ArgumentException("A step event needs the step's id.", nameof(stepId));
            var p = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["step_id"] = stepId,
                ["config_version"] = ConfigVersion,
            };
            if (!string.IsNullOrEmpty(intent)) p["intent"] = intent;
            if (stepNumber.HasValue) p["step_number"] = stepNumber.Value;
            if (CohortId != null) p["cohort_id"] = CohortId;
            return p;
        }

        private bool Send(string eventType, Dictionary<string, object> properties)
        {
            Dictionary<string, object> user = null;
            if (CohortId != null)
            {
                user = new Dictionary<string, object>(StringComparer.Ordinal) { [OnboardingEvents.CohortIdProperty] = CohortId };
                if (CohortName != null) user[OnboardingEvents.CohortNameProperty] = CohortName;
            }

            try
            {
                return _track(eventType, properties, user);
            }
            catch (Exception e)
            {
                PlaifulLog.Error("An onboarding event couldn't be queued: " + e.Message);
                return false;
            }
        }
    }
}
