using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>
    /// <c>Plaiful.Onboarding</c>: the game's onboarding (FTUE) from its Plaiful product. It fetches the steps the studio
    /// set in the CMS and the player's cohort at launch, keeps the last good copy on the device, merges them onto the
    /// steps the build ships, sends the standard onboarding events, and keeps the player's progress in the profile.
    /// Deciding when a step fires and showing it stays the game's. Every call completes on the main thread, and none
    /// throws for the network or the server.
    /// </summary>
    /// <example>
    /// <code>
    /// var config = await Plaiful.Onboarding.LoadAsync();                    // ?build= Application.version
    /// var manifest = Plaiful.Onboarding.Merge(myBuiltInSteps, config.Value); // built-in &lt; server rows &lt; cohort
    /// var progress = Plaiful.Onboarding.Progress.Load(profile);
    /// Plaiful.Onboarding.TrackTriggered(step);
    /// Plaiful.Onboarding.TrackCompleted(step, durationMs);
    /// progress.MarkCompleted(step.StepId, DateTime.UtcNow);
    /// var saved = await Plaiful.Onboarding.Progress.SaveAsync(profile, progress);
    /// </code>
    /// </example>
    public sealed class OnboardingClient
    {
        /// <summary>Creates the client.</summary>
        /// <param name="rest">The launch read.</param>
        /// <param name="tracker">Sends the standard events.</param>
        /// <param name="profiles">The player's profile (progress lives in its <c>client_state.ftue</c>).</param>
        public OnboardingClient(OnboardingRestClient rest, OnboardingTracker tracker, IProfileStore profiles)
        {
            Rest = rest ?? throw new ArgumentNullException(nameof(rest));
            Tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
            Progress = new OnboardingProgressClient(profiles);
        }

        /// <summary>The REST client underneath (its calls complete on whatever thread the network did).</summary>
        public OnboardingRestClient Rest { get; }

        /// <summary>The event sender underneath.</summary>
        public OnboardingTracker Tracker { get; }

        /// <summary>The player's progress in the profile's <c>client_state.ftue</c>.</summary>
        public OnboardingProgressClient Progress { get; }

        /// <summary>The config from the last <see cref="LoadAsync"/>, or null before one.</summary>
        public OnboardingConfig Current { get; private set; }

        /// <summary>
        /// Reads the game's onboarding for <paramref name="build"/> (null: <c>Application.version</c>; use the build you
        /// published built-in steps for): the server's config, else the kept copy, else built-in only, as
        /// <see cref="OnboardingConfig.Source"/> says. Only a cancellation fails. Call it at launch, before the first
        /// step: the player's cohort comes with it, and later events carry it.
        /// </summary>
        public async Task<PlaifulResult<OnboardingConfig>> LoadAsync(string build = null, CancellationToken cancellationToken = default)
        {
            var r = await Rest.LoadAsync(build ?? Application.version, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            if (r.Ok)
            {
                Current = r.Value;
                Tracker.Use(r.Value);
            }

            return r;
        }

        /// <summary>The kept copy for <paramref name="build"/> (null: <c>Application.version</c>), read now with no network. False when there's none.</summary>
        public bool TryGetCached(string build, out OnboardingConfig config)
        {
            return Rest.TryGetCached(build ?? Application.version, out config);
        }

        /// <summary>
        /// Merges the build's own steps with <paramref name="config"/> (null: <see cref="Current"/>, else built-in only):
        /// built-in steps, then the server's rows, then the cohort. See <see cref="OnboardingMerger"/>.
        /// </summary>
        public OnboardingManifest Merge(IEnumerable<OnboardingStep> builtIn, OnboardingConfig config = null, OnboardingMergeOptions options = null)
        {
            return OnboardingMerger.Merge(builtIn, config ?? Current, options);
        }

        /// <summary><c>onboarding_step_triggered</c> for a step. False when the event was dropped (or analytics is off).</summary>
        public bool TrackTriggered(OnboardingStep step)
        {
            return Tracker.Triggered(step);
        }

        /// <summary><c>onboarding_step_triggered</c>, for a game that keeps its own step objects.</summary>
        public bool TrackTriggered(string stepId, string intent = null, int? stepNumber = null)
        {
            return Tracker.Triggered(stepId, intent, stepNumber);
        }

        /// <summary><c>onboarding_step_completed</c> for a step, with how long it took (ms).</summary>
        public bool TrackCompleted(OnboardingStep step, long durationMs)
        {
            return Tracker.Completed(step, durationMs);
        }

        /// <summary><c>onboarding_step_completed</c>, for a game that keeps its own step objects.</summary>
        public bool TrackCompleted(string stepId, long durationMs, string intent = null, int? stepNumber = null)
        {
            return Tracker.Completed(stepId, durationMs, intent, stepNumber);
        }

        /// <summary><c>onboarding_step_skipped</c> for a step, with why (the game's own words).</summary>
        public bool TrackSkipped(OnboardingStep step, string reason)
        {
            return Tracker.Skipped(step, reason);
        }

        /// <summary><c>onboarding_step_skipped</c>, for a game that keeps its own step objects.</summary>
        public bool TrackSkipped(string stepId, string reason, string intent = null, int? stepNumber = null)
        {
            return Tracker.Skipped(stepId, reason, intent, stepNumber);
        }

        /// <summary><c>onboarding_completed</c>, with the player's session count and how long onboarding took (ms).</summary>
        public bool TrackOnboardingCompleted(int sessionCount, long durationMs)
        {
            return Tracker.OnboardingCompleted(sessionCount, durationMs);
        }
    }

    /// <summary>
    /// <c>Plaiful.Onboarding.Progress</c>: the player's onboarding progress in the profile's <c>client_state.ftue</c>.
    /// Only that key is touched; the rest of <c>client_state</c> is carried over. See <see cref="OnboardingProgressStore"/>.
    /// </summary>
    public sealed class OnboardingProgressClient
    {
        private readonly IProfileStore _profiles;

        /// <summary>Creates the client over the player's profile.</summary>
        public OnboardingProgressClient(IProfileStore profiles)
        {
            _profiles = profiles;
        }

        /// <summary>
        /// The progress in <paramref name="profile"/> (load it at launch, before the first step), joined with the
        /// device's own copy when given. A support reset wins: a device copy older than the server's <c>reset_at</c> is
        /// dropped.
        /// </summary>
        public OnboardingProgress Load(PlayerProfile profile, OnboardingProgress local = null)
        {
            return OnboardingProgressStore.Load(profile, local);
        }

        /// <summary>
        /// Saves <paramref name="progress"/> into the profile (after a step completes; debounce it). A save that lost to
        /// another is merged with the server's copy and saved once more. Carry on with the result's <c>Profile</c> and
        /// <c>Progress</c>. Fails before sending when the request would pass 64 KiB
        /// (<see cref="OnboardingProgressStore.TooLargeCode"/>).
        /// </summary>
        public async Task<PlaifulResult<OnboardingProgressSave>> SaveAsync(PlayerProfile profile, OnboardingProgress progress, CancellationToken cancellationToken = default)
        {
            if (_profiles == null)
            {
                return PlaifulResult<OnboardingProgressSave>.Failure(PlaifulError.NotConfigured("No profile service: onboarding progress can't be saved."));
            }

            var r = await OnboardingProgressStore.SaveAsync(_profiles, profile, progress, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary><paramref name="clientState"/> with <c>ftue</c> set to <paramref name="progress"/>, for a game that saves its own <c>client_state</c> through a <see cref="ProfileSaver"/>.</summary>
        public JObject WithProgress(JObject clientState, OnboardingProgress progress)
        {
            return OnboardingProgressStore.WithProgress(clientState, progress);
        }
    }
}
