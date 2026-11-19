using System.Collections.Generic;
using UnityEngine;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// Quickstart, part 3: live and story. Connects the live socket, asks OVID what the player can take now, plays one
    /// quest's graph node by node (reporting each stage with the stage words), and shows an interstitial encounter when
    /// one is pushed: the SDK acknowledges it on arrival, the buttons close it with a quest-resolution. Add it to an
    /// empty GameObject and press Play.
    /// </summary>
    public sealed class QuickstartLive : MonoBehaviour
    {
        [Tooltip("The player's position in the game's tiers (macro, meso, week) sent to /v1/narrative.")]
        [SerializeField] private int macro = 1;
        [SerializeField] private int meso = 1;
        [SerializeField] private int week = 1;

        private readonly List<string> _active = new List<string>();
        private readonly List<string> _completed = new List<string>();
        private string _status = "Starting...";
        private string _socket = "Live socket: not connected.";
        private OvidQuest _quest;
        private QuestNode _node;
        private bool _arrived;
        private EncounterPush _encounter;
        private bool _busy;

        private async void Start()
        {
            var started = await QuickstartBoot.StartOnce();
            if (!started.Ok || !Plaiful.IsStarted)
            {
                _status = started.Error?.Message ?? "Plaiful didn't start.";
                return;
            }

            Plaiful.Live.StateChanged += s => _socket = "Live socket: " + s + (Plaiful.Live.LastError != null ? " (" + Plaiful.Live.LastError.Message + ")" : string.Empty);
            Plaiful.Live.AuthFailed += f => _socket = "Live socket refused: " + f.Error + (f.IsNotApproved ? " (show the access screen)" : string.Empty);
            Plaiful.Live.EncounterPushed += push =>
            {
                // Already acknowledged (ackPush) by the SDK. Play it when it suits its phase; close it with a resolution.
                _encounter = push;
            };

            var live = await Plaiful.Live.ConnectAsync();
            if (!live.Ok) _socket = "Live socket: " + live.Error.Message;
            await Refresh();
        }

        private async System.Threading.Tasks.Task Refresh()
        {
            _busy = true;
            var r = await Plaiful.Ovid.GetNarrativeAsync(new NarrativeRequest
            {
                RequestType = NarrativeRequestTypes.Quest,
                TemporalContext = new TemporalContext(macro, meso, week),
                PlayerContext = new PlayerContext { QuestLog = new QuestLog { Active = new List<string>(_active), Completed = new List<string>(_completed) } },
            });
            _busy = false;
            if (!r.Ok)
            {
                _status = "OVID: " + r.Error;
                return;
            }

            _quest = r.Value.Quests.Find(q => q.IsGraph && !_completed.Contains(q.QuestId));
            _node = null;
            _arrived = false;
            _status = _quest == null
                ? "OVID has no quest for this player now (" + r.Value.Quests.Count + " offered, " + r.Value.Rejected.Count + " dropped). Have OVID write some in the CMS."
                : "Offered: " + _quest.Title + " (" + _quest.QuestId + ").";
        }

        private async void Accept()
        {
            _busy = true;
            var r = await Plaiful.Ovid.StartQuestAsync(_quest.QuestId);
            _busy = false;
            if (!r.Ok)
            {
                _status = "quest-start: " + r.Error;
                return;
            }

            _active.Add(_quest.QuestId);
            _node = _quest.EntryNode;
            await Report(_node); // the offer dialogue is the "ask" stage
            Next();
            Plaiful.Live.ReportState(GameStates.Traveling, _active.ToArray()); // on the road: interstitials may come
        }

        private async void Arrive()
        {
            _arrived = true;
            Plaiful.Live.ReportState(GameStates.Idle, _active.ToArray());
            await Plaiful.Ovid.ReportStageAsync(new StageReport(_quest.QuestId, QuestStages.Arrival));
            _status = "Arrived. Next: " + Describe(_node);
        }

        private async void Play()
        {
            _busy = true;
            await Report(_node);
            if (_node.IsEpilogue)
            {
                var done = await Plaiful.Ovid.ResolveQuestAsync(_quest.QuestId, QuestResults.Success);
                _status = done.Ok ? "Quest done: " + _quest.Title + ". Grant your game's reward now." : "quest-resolution: " + done.Error;
                _active.Remove(_quest.QuestId);
                _completed.Add(_quest.QuestId);
                Plaiful.Live.ReportState(GameStates.InTown, _active.ToArray());
                _busy = false;
                await Refresh();
                return;
            }

            Next();
            _busy = false;
        }

        private void Next()
        {
            // Follow goto; a branch takes its first exit here (a real game shows the choice).
            var next = _node.Goto ?? (_node.Exits.Count > 0 ? _node.Exits[0].Goto : null);
            _node = _quest.GetNode(next);
            if (_node == null)
            {
                _status = "The graph ends without an epilogue at \"" + next + "\".";
                return;
            }

            _status = "Next: " + Describe(_node);
        }

        private System.Threading.Tasks.Task Report(QuestNode node)
        {
            var stage = node.StageType;
            if (stage == null) return System.Threading.Tasks.Task.CompletedTask; // branch: no stage
            return Plaiful.Ovid.ReportStageAsync(new StageReport(_quest.QuestId, stage, 0, true));
        }

        private async void CloseEncounter(string result)
        {
            var push = _encounter;
            _encounter = null;
            var r = await Plaiful.Ovid.ResolveInterstitialAsync(push, result);
            _status = r.Ok ? "Encounter " + push.QuestId + " closed (" + result + ")." : "Closing the encounter failed: " + r.Error;
        }

        private static string Describe(QuestNode node)
        {
            if (node == null) return "(nothing)";
            var line = node.Dialogue?.Get(node.Dialogue.RootNode)?.Text ?? node.Raw["narrative_desc"]?.ToString() ?? node.Raw["close"]?.ToString();
            return node.Type + (string.IsNullOrEmpty(line) ? string.Empty : ": " + line);
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(Screen.width / 2f + 8, 16, Screen.width / 2f - 24, Screen.height - 32));
            GUILayout.Label(_socket);
            GUILayout.Label(_status);
            GUI.enabled = !_busy && Plaiful.IsStarted;
            if (_quest != null && _node == null && GUILayout.Button("Accept quest")) Accept();
            if (_quest != null && _node != null && !_arrived && GUILayout.Button("Arrive at the destination")) Arrive();
            if (_quest != null && _node != null && _arrived && GUILayout.Button(_node.IsEpilogue ? "Turn in" : "Play " + _node.Type)) Play();
            if (GUILayout.Button("Ask OVID again")) _ = Refresh();
            if (_encounter != null)
            {
                GUILayout.Space(12);
                GUILayout.Label("Encounter pushed: " + _encounter.Encounter.Title + " (" + _encounter.Encounter.Trigger?.Phase + "), acknowledged.");
                GUILayout.Label(Describe(_encounter.Encounter.EntryNode));
                using (new GUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Won")) CloseEncounter(QuestResults.Success);
                    if (GUILayout.Button("Lost")) CloseEncounter(QuestResults.Fail);
                    if (GUILayout.Button("Can't play it"))
                    {
                        Plaiful.Live.NackPush(_encounter, "not_playable");
                        _encounter = null;
                    }
                }
            }

            GUI.enabled = true;
            GUILayout.EndArea();
        }
    }
}
