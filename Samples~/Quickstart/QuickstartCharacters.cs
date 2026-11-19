using System.Linq;
using UnityEngine;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// Quickstart, part 4: characters and economy. Talks to one THESPIS character (the reply streams in; the character's
    /// mood, tension and any world change it makes are shown), resets its memory, reads the player's balance and claims
    /// a completed quest through the wallet. Set the character, situation and quest ids from your CMS, add it to an
    /// empty GameObject and press Play.
    /// </summary>
    public sealed class QuickstartCharacters : MonoBehaviour
    {
        [Tooltip("A character's id (THESPIS > Tuning Studio).")]
        [SerializeField] private string personaId = "vale";

        [Tooltip("The situation the character is in, or empty.")]
        [SerializeField] private string situationId = "";

        [Tooltip("A quest the player has finished, to claim its reward through the wallet (wallet \"platform\").")]
        [SerializeField] private string questId = "";

        private string _line = "Hello. Who are you?";
        private string _reply = string.Empty;
        private string _character = "Character: say something.";
        private string _wallet = "Wallet: not read yet.";
        private ThespisTurn _turn;
        private bool _busy;

        private async void Start()
        {
            var started = await QuickstartBoot.StartOnce();
            if (!started.Ok || !Plaiful.IsStarted)
            {
                _character = started.Error?.Message ?? "Plaiful didn't start.";
                return;
            }

            Plaiful.Wallet.BalancesChanged += b => _wallet = "Wallet: " + (b.Balances.Count == 0 ? "(nothing yet)" : b.ToString());
        }

        private async void Say()
        {
            var options = string.IsNullOrEmpty(situationId) ? new ThespisSayOptions() : new ThespisSayOptions { SituationId = situationId };
            _reply = string.Empty;
            _turn = Plaiful.Thespis.SayAsync(personaId, _line, options); // connects the live socket first if needed
            _turn.StatusChanged += s => _character = "Character: " + s;
            _turn.Chunk += piece => _reply += piece;
            _turn.TextReset += () => _reply = string.Empty;
            var r = await _turn;
            if (!r.Ok)
            {
                _character = "The line didn't go through: " + r.Error + (r.Error.ServerCode == LiveAuthErrors.AuthRequired ? " (chat needs a verified sign-in)" : string.Empty);
                return;
            }

            _reply = r.Value.Text; // the whole reply corrects what streamed
            var state = r.Value.State;
            _character = state == null
                ? "Character: replied."
                : "Character: tension " + state.Tension.ToString("0") + (state.Cornered ? " (cornered)" : string.Empty) + ", mood " +
                  state.Mood.Valence.ToString("0") + "/" + state.Mood.Arousal.ToString("0") + "/" + state.Mood.Dominance.ToString("0") + ".";
            if (!r.Value.Delta.IsEmpty)
            {
                // Apply it through your game's own rules; here it's only shown.
                _character += " Changed: " + string.Join(", ", r.Value.Delta.Conditions.Select(kv => kv.Key + "=" + kv.Value)) + " " + r.Value.Delta.Alert;
            }
        }

        private async void ResetMemory()
        {
            _busy = true;
            var r = await Plaiful.Thespis.ResetMemoryAsync(personaId);
            _busy = false;
            _character = r.Ok ? "Character: memory reset (" + r.Value.Deleted + " rows)." : "Reset: " + r.Error;
        }

        private async void ReadWallet()
        {
            _busy = true;
            var r = await Plaiful.Wallet.GetAsync();
            _busy = false;
            if (!r.Ok) _wallet = "Wallet: " + Explain(r.Error);
        }

        private async void Claim()
        {
            _busy = true;
            var r = await Plaiful.Wallet.ClaimAsync(questId);
            _busy = false;
            if (!r.Ok)
            {
                _wallet = "Claim: " + Explain(r.Error);
                return;
            }

            _wallet = r.Value.AlreadyClaimed
                ? "Claim: already paid" + (r.Value.NextAfter.HasValue ? " (again in " + r.Value.NextAfter.Value.TotalSeconds.ToString("0") + " s)" : string.Empty) + ". " + r.Value.Balances
                : "Claim paid " + string.Join(", ", r.Value.Granted.Select(kv => kv.Value + " " + kv.Key)) + ". Now: " + r.Value.Balances;
        }

        private static string Explain(PlaifulError error)
        {
            if (WalletErrors.IsWrongWalletOption(error)) return "the game's MIDAS declaration doesn't pick this wallet option yet (" + error.Message + ")";
            if (error.ServerCode == WalletErrors.NotLive) return "that quest isn't live, so it pays nothing";
            if (error.ServerCode == WalletErrors.NotPriced) return "the game prices no reward kinds yet (Economy > Rewards)";
            return error.ToString();
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(16, Screen.height / 2f + 8, Screen.width / 2f - 24, Screen.height / 2f - 24));
            GUILayout.Label(_character);
            GUILayout.Label(string.IsNullOrEmpty(_reply) ? "(no reply yet)" : personaId + ": " + _reply);
            GUI.enabled = Plaiful.IsStarted && !_busy;
            using (new GUILayout.HorizontalScope())
            {
                _line = GUILayout.TextField(_line, 500, GUILayout.MinWidth(200));
                GUI.enabled = Plaiful.IsStarted && !_busy && (_turn == null || _turn.IsDone);
                if (GUILayout.Button("Say", GUILayout.Width(60))) Say();
                GUI.enabled = Plaiful.IsStarted && !_busy;
            }

            if (GUILayout.Button("New game: reset " + personaId + "'s memory")) ResetMemory();
            GUILayout.Space(12);
            GUILayout.Label(_wallet);
            using (new GUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Read balance")) ReadWallet();
                GUI.enabled = Plaiful.IsStarted && !_busy && !string.IsNullOrEmpty(questId);
                if (GUILayout.Button("Claim " + (string.IsNullOrEmpty(questId) ? "(set a quest id)" : questId))) Claim();
            }

            GUI.enabled = true;
            GUILayout.EndArea();
        }
    }
}
