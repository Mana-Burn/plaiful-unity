using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// Quickstart, part 2: play first, account later. Plaiful signs an anonymous player in (no screen; the same player
    /// on the next launch), loads or creates their profile, saves a counter in its <c>client_state</c> and reloads it,
    /// sends an analytics event, and links a Google account to the same player from a button. Add it to an empty
    /// GameObject and press Play.
    /// </summary>
    public sealed class QuickstartPlayer : MonoBehaviour
    {
        private string _status = "Starting...";
        private string _saveStatus = string.Empty;
        private string _analyticsStatus = string.Empty;
        private PlayerProfile _profile;
        private ProfileSaver _saver;
        private bool _busy;

        private async void Start()
        {
            var started = await QuickstartBoot.StartOnce();
            if (!started.Ok)
            {
                _status = started.Error.Message;
                return;
            }

            Plaiful.Analytics.StatusChanged += s => _analyticsStatus = s.ToString();
            Plaiful.Auth.UserChanged += user => _status = user == null ? "Signed out." : "Player " + user + ".";
            if (!Plaiful.Auth.IsSignedIn)
            {
                _status = "No player signed in: " + (Plaiful.Auth.LastError?.Message ?? "the config has no firebase.webApiKey.");
                return;
            }

            _status = "Player " + Plaiful.Auth.User + ".";
            Plaiful.Analytics.Track("quickstart_started", new Dictionary<string, object> { ["anonymous"] = Plaiful.Auth.IsAnonymous });
            await LoadProfile();
        }

        private async System.Threading.Tasks.Task LoadProfile()
        {
            var profile = await Plaiful.Player.LoadOrCreateAsync();
            if (!profile.Ok)
            {
                // 403 not_approved: the product's access list doesn't admit this player (anonymous players need the
                // access mode open, or their uid listed). Show an access screen; don't retry or make a new player.
                _saveStatus = profile.Error.IsNotApproved
                    ? "This player isn't on the game's access list yet (403 not_approved)."
                    : "Couldn't load the profile: " + profile.Error;
                return;
            }

            _profile = profile.Value;
            _saver?.Stop();
            _saver = Plaiful.Player.CreateSaver(_profile);
            _saver.StatusChanged += (status, saved, error) =>
            {
                if (saved != null) _profile = saved;
                _saveStatus = status + (error != null ? ": " + error.Message : string.Empty);
            };
            _saveStatus = "Profile v" + _profile.ProfileVersion + ", clicks " + Clicks(_profile) + ".";
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(16, Screen.height / 2f, Screen.width - 32, Screen.height / 2f - 16));
            GUILayout.Label(_status);
            GUILayout.Label(_saveStatus);
            if (_analyticsStatus.Length > 0) GUILayout.Label("Analytics: " + _analyticsStatus);
            GUI.enabled = !_busy && Plaiful.IsStarted;
            using (new GUILayout.HorizontalScope())
            {
                if (_profile != null && GUILayout.Button("Click (saves)", GUILayout.Width(140)))
                {
                    var state = (JObject)_profile.ClientState.DeepClone();
                    state["clicks"] = Clicks(_profile) + 1;
                    _profile.ClientState = state;
                    _saver.Change(new ProfileFields { ClientState = state });
                    Plaiful.Analytics.Track("quickstart_clicked", new Dictionary<string, object> { ["clicks"] = (int)state["clicks"] });
                }

                if (_profile != null && GUILayout.Button("Reload from server", GUILayout.Width(160))) Reload();
                if (Plaiful.IsStarted && Plaiful.Auth.IsAnonymous && GUILayout.Button("Link Google account", GUILayout.Width(170))) LinkGoogle();
            }

            GUI.enabled = true;
            GUILayout.EndArea();
        }

        private async void Reload()
        {
            _busy = true;
            if (_saver != null) await _saver.FlushAsync();
            var r = await Plaiful.Player.LoadAsync();
            _busy = false;
            if (!r.Ok)
            {
                _saveStatus = "Reload failed: " + r.Error;
                return;
            }

            _profile = r.Value;
            _saveStatus = "Reloaded: profile v" + _profile.ProfileVersion + ", clicks " + Clicks(_profile) + ".";
        }

        private async void LinkGoogle()
        {
            _busy = true;
            _status = "Finish the Google sign-in in the browser...";
            var linked = await Plaiful.Auth.LinkGoogleAsync();
            _busy = false;
            if (linked.Ok)
            {
                _status = "Linked: player " + linked.Value + " (the same uid, so the profile stays).";
                Plaiful.Analytics.Track("quickstart_linked", new Dictionary<string, object> { ["provider"] = "google.com" });
            }
            else if (linked.Error.ServerCode == FirebaseAuthErrors.CredentialInUse)
            {
                _status = "That Google account already has a player in this game. A real game would offer to switch to it (Plaiful.Auth.SignInWithGoogleAsync).";
            }
            else
            {
                _status = "Linking failed: " + linked.Error.Message;
            }
        }

        private static int Clicks(PlayerProfile profile)
        {
            var c = profile.ClientState?["clicks"];
            return c != null && c.Type == JTokenType.Integer ? (int)c : 0;
        }

        private void OnDestroy()
        {
            if (_saver == null) return;
            _ = _saver.FlushAsync(); // sends a waiting change; the reply is no longer reported
            _saver.Stop();
        }
    }
}
