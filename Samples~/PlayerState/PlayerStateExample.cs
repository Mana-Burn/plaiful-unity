using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// The player's state, actions, attempts and progression, for a game that declares (in
    /// <c>declaration.player-state.json</c>, published with <c>plaiful player-state publish</c>):
    /// a client section <c>journal</c> (document), a server section <c>pack</c> (document), an action <c>craft.start</c>
    /// taking a <c>recipe</c> input, an attempt kind <c>forage</c> on the game's <c>spots</c> catalog, and a progression
    /// event <c>quest</c> with a <c>quest_id</c>. Rename them to yours. Attach to a GameObject and press Play.
    /// </summary>
    public sealed class PlayerStateExample : MonoBehaviour
    {
        [SerializeField] private string _recipeId = "recipe-rope";
        [SerializeField] private string _spotId = "spot-1";
        [SerializeField] private string _questId = "quest-1";

        private SectionSaver<Journal> _journalSaver;

        private async void Start()
        {
            await Plaiful.StartAsync();

            // 1. The bundle at launch: the server's, else the copy kept on the device.
            var load = await Plaiful.PlayerState.LoadAsync();
            if (!load.Ok)
            {
                Debug.LogWarning("No player state yet: " + load.Error);
                return;
            }

            Debug.Log("Player state from " + load.Value.Source + (load.Value.IsCurrent ? "" : " (offline copy)") + ": " + string.Join(", ", load.Value.Sections));
            Plaiful.PlayerState.Changed += change => Debug.Log("Changed (" + change + ")");
            Plaiful.Progression.LeveledUp += up => Debug.Log(up.TrackId + " is now level " + up.To);
            Plaiful.Wallet.BalancesChanged += balances => Debug.Log("Balances: " + balances);

            // 2. A client section: your own class, saved with a debounce; a conflict is yours to merge.
            var journal = Plaiful.PlayerState.Get<Journal>("journal") ?? new Journal();
            _journalSaver = Plaiful.PlayerState.CreateSaver<Journal>("journal");
            _journalSaver.Conflict += c =>
            {
                var merged = c.Server ?? new Journal();
                foreach (var note in c.Yours?.Notes ?? new List<string>())
                {
                    if (!merged.Notes.Contains(note)) merged.Notes.Add(note);
                }

                _journalSaver.Resolve(merged);
            };
            journal.Notes.Add("Started at " + DateTime.UtcNow.ToString("u"));
            _journalSaver.Set(journal);

            // 3. An action: the server checks, prices (MIDAS) and applies it; the result is already in the state and wallet.
            var craft = await Plaiful.Actions.RunAsync("craft.start", new Dictionary<string, object> { ["recipe"] = _recipeId });
            if (craft.Ok) Debug.Log("Crafting; paid " + string.Join(", ", craft.Value.Price) + "; pack is now v" + Plaiful.PlayerState.VersionOf("pack"));
            else Debug.Log("Can't craft: " + PlayerStateErrors.KindOf(craft.Error) + " " + string.Join(", ", PlayerStateErrors.FailedChecks(craft.Error)));

            // 4. A reward from play on the device: the server rolls it at start and pays it once at the finish.
            var attempt = await Plaiful.Attempts.StartAsync("forage", _spotId);
            if (attempt.Ok)
            {
                // ... play the minigame here; it takes at least attempt.Value.MinDuration ...
                var finished = await Plaiful.Attempts.FinishWhenAllowedAsync(attempt.Value, true);
                if (finished.Ok && !finished.Value.Queued) Debug.Log("Foraged: " + string.Join(", ", finished.Value.Rewards.Currencies));
                else if (finished.Ok) Debug.Log("Offline: the finish is kept and paid later.");
            }
            else if (PlayerStateErrors.IsOnCooldown(attempt.Error))
            {
                Debug.Log("That spot is resting until " + PlayerStateErrors.CooldownUntil(attempt.Error));
            }

            // 5. Progression: commit what was played (paid once per claim); offline, it's kept and sent later.
            Plaiful.Progression.QueueCommit(new ProgressionEvent("quest", new Dictionary<string, object> { ["quest_id"] = _questId }));
            var player = Plaiful.Progression.Track("player");
            if (player != null) Debug.Log("Level " + player.Level + ", " + player.Xp + " XP" + (player.NextLevelXp.HasValue ? " / " + player.NextLevelXp : ""));
        }

        private void OnDestroy()
        {
            _journalSaver?.Stop();
        }

        /// <summary>The client section's shape, as the game's declaration describes it.</summary>
        public sealed class Journal
        {
            [JsonProperty("notes")] public List<string> Notes { get; set; } = new List<string>();
        }
    }
}
