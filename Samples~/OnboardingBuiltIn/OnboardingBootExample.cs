using System;
using System.Linq;
using UnityEngine;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// At launch, before the first step: loads the studio's onboarding and the player's cohort, merges them onto the
    /// build's own steps (<see cref="ExampleBuiltInSteps"/>), reads the player's progress from the profile, and shows
    /// the merged tree. "Complete next step" stands in for your runtime: it sends the standard events and saves the
    /// progress. Deciding when a step fires and showing it is your game's. Add it to an empty GameObject and press Play.
    /// </summary>
    public sealed class OnboardingBootExample : MonoBehaviour
    {
        private string _status = "Starting...";
        private OnboardingManifest _manifest;
        private PlayerProfile _profile;
        private OnboardingProgress _progress;
        private bool _busy;

        private async void Start()
        {
            if (!Plaiful.IsStarted)
            {
                var started = await Plaiful.StartAsync();
                if (!started.Ok && !Plaiful.IsStarted)
                {
                    _status = started.Error.Message;
                    return;
                }
            }

            // One read at launch: the server's steps and the player's cohort (or the kept copy, or built-in only).
            var config = await Plaiful.Onboarding.LoadAsync();
            if (!config.Ok)
            {
                _status = "Onboarding load was cancelled.";
                return;
            }

            _manifest = Plaiful.Onboarding.Merge(ExampleBuiltInSteps.All(), config.Value);
            _status = "Onboarding v" + config.Value.Version + " (" + config.Value.Source + ", cohort " + (config.Value.Cohort.CohortId ?? "unknown") + "): " +
                      _manifest.Steps.Count + " steps, " + _manifest.Warnings.Count + " warnings.";

            var profile = await Plaiful.Player.LoadOrCreateAsync();
            if (profile.Ok)
            {
                _profile = profile.Value;
                _progress = Plaiful.Onboarding.Progress.Load(_profile);
                _progress.SessionCount++;
            }
            else
            {
                _status += " No profile (" + profile.Error.Code + "): progress isn't saved.";
                _progress = new OnboardingProgress();
            }
        }

        private async void CompleteNext()
        {
            // Merge already leaves reward-only steps out (they're paid by onboarding.reward, never run); a runner of
            // its own should skip one too.
            var next = _manifest.Steps.FirstOrDefault(s => !s.IsRewardOnly && _manifest.IsActive(s.StepId) && !_progress.IsCompleted(s.StepId));
            if (next == null) return;
            _busy = true;
            var now = DateTime.UtcNow;
            Plaiful.Onboarding.TrackTriggered(next);
            _progress.MarkTriggered(next.StepId, now);
            Plaiful.Onboarding.TrackCompleted(next, 1500);
            _progress.MarkCompleted(next.StepId, now);
            if (_manifest.Steps.Where(s => s.IsRequired == true && _manifest.IsActive(s.StepId)).All(s => _progress.IsCompleted(s.StepId)) && !_progress.Complete)
            {
                _progress.Complete = true;
                Plaiful.Onboarding.TrackOnboardingCompleted(_progress.SessionCount, 60000);
            }

            if (_profile != null)
            {
                // In a game, debounce this (save after a step completes, not on every frame).
                var saved = await Plaiful.Onboarding.Progress.SaveAsync(_profile, _progress);
                if (saved.Ok)
                {
                    _profile = saved.Value.Profile;
                    _progress = saved.Value.Progress;
                }
                else
                {
                    _status = "Progress wasn't saved: " + saved.Error.Message;
                }
            }

            _busy = false;
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(10, 10, Screen.width - 20, Screen.height - 20));
            GUILayout.Label(_status);
            if (_manifest != null)
            {
                foreach (var step in _manifest.Steps)
                {
                    var depth = 0;
                    for (var p = _manifest.Get(step.ParentStepId); p != null; p = _manifest.Get(p.ParentStepId)) depth++;
                    var mark = _progress != null && _progress.IsCompleted(step.StepId) ? "[x] " : _manifest.IsActive(step.StepId) ? "[ ] " : "[off] ";
                    GUILayout.Label(new string(' ', depth * 4) + mark + step.DisplayName + "  (" + _manifest.OriginOf(step.StepId) + ")");
                }

                GUI.enabled = !_busy && _progress != null;
                if (GUILayout.Button("Complete next step", GUILayout.Width(220))) CompleteNext();
                GUI.enabled = true;
            }

            GUILayout.EndArea();
        }
    }
}
