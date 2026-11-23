using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace PlaifulSdk.Editor
{
    /// <summary>
    /// <b>Window › Plaiful</b>: sign in with a Plaiful account (the same device approval as <c>plaiful login</c>),
    /// pick the game, write <see cref="PlaifulConfig"/> for every environment, choose the build's environment, and
    /// validate the setup.
    /// </summary>
    internal sealed class PlaifulWindow : EditorWindow
    {
        private PlaifulConfig _config;
        private WhoAmI _who;
        private string _accountError;
        private string _product;
        private LoginStart _login;
        private bool _signingIn;
        private string _busy;
        private List<SyncLine> _syncLines;
        private List<SetupCheck> _checks;
        private Vector2 _scroll;
        private bool _showAdvanced;

        [MenuItem("Window/Plaiful", priority = 2000)]
        public static void Open()
        {
            var window = GetWindow<PlaifulWindow>();
            window.titleContent = new GUIContent("Plaiful");
            window.minSize = new Vector2(420, 360);
            window.Show();
        }

        private void OnEnable()
        {
            _config = ConfigAssets.Find();
            _product = _config != null ? _config.ProductId : null;
            if (EditorSession.IsValid) RefreshAccount();
        }

        private void OnFocus()
        {
            if (_config == null) _config = ConfigAssets.Find();
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("Plaiful SDK " + ContractVersion.SdkVersion, EditorStyles.boldLabel);
            if (_busy != null) EditorGUILayout.HelpBox(_busy, MessageType.None);

            using (new EditorGUI.DisabledScope(_busy != null))
            {
                DrawAccount();
                Section("Game");
                DrawGame();
                Section("Environment");
                DrawEnvironment();
                Section("Player sign-in");
                DrawPlayerSignIn();
                Section("Validate setup");
                DrawValidate();
            }

            EditorGUILayout.EndScrollView();
        }

        // ── Account ─────────────────────────────────────────────────────────────────────────────────────────

        private void DrawAccount()
        {
            Section("Account");
            if (_signingIn)
            {
                var code = _login != null ? _login.UserCode : "...";
                EditorGUILayout.HelpBox("Approve this editor in the browser that opened (the Plaiful CMS). Check the code matches: " + code, MessageType.Info);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(_login == null))
                    {
                        if (GUILayout.Button("Open the page again")) Application.OpenURL(_login.VerificationUrl);
                    }

                    if (GUILayout.Button("Cancel")) _signingIn = false;
                }
            }
            else if (EditorSession.IsValid)
            {
                var until = EditorSession.ExpiresUtc.HasValue ? " until " + EditorSession.ExpiresUtc.Value.ToLocalTime().ToString("t") : string.Empty;
                var fromCli = EditorSession.Source == SessionSource.Cli ? " (from plaiful login)" : string.Empty;
                EditorGUILayout.LabelField("Signed in as " + EditorSession.Email + until + fromCli + (_who != null && _who.Staff ? " (Plaiful staff)" : string.Empty), EditorStyles.wordWrappedLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Refresh")) RefreshAccount();
                    if (GUILayout.Button("Sign out")) SignOut();
                }
            }
            else
            {
                EditorGUILayout.LabelField("Sign in with your Plaiful account. The CMS opens in your browser to approve this editor, as plaiful login does (a current plaiful login is used without asking).", EditorStyles.wordWrappedLabel);
                if (GUILayout.Button("Sign in to Plaiful")) SignIn();
            }

            if (_accountError != null) EditorGUILayout.HelpBox(_accountError, MessageType.Warning);

            _showAdvanced = EditorGUILayout.Foldout(_showAdvanced, "Advanced", true);
            if (_showAdvanced)
            {
                var url = EditorGUILayout.DelayedTextField("Partner API", EditorSession.PartnerApiUrl);
                if (url != EditorSession.PartnerApiUrl) EditorSession.PartnerApiUrl = url;
            }
        }

        private async void SignIn()
        {
            _signingIn = true;
            _accountError = null;
            Repaint();
            try
            {
                var api = new PartnerApi(EditorSession.PartnerApiUrl, null);
                var start = await api.StartLoginAsync();
                if (!start.Ok)
                {
                    _accountError = "Couldn't start the sign-in: " + start.Error.Message;
                    return;
                }

                _login = start.Value;
                Application.OpenURL(_login.VerificationUrl);
                Repaint();
                var deadline = DateTime.UtcNow.AddSeconds(Math.Max(30, _login.ExpiresInSeconds));
                var interval = Math.Max(1, _login.IntervalSeconds);
                while (_signingIn && DateTime.UtcNow < deadline)
                {
                    await MainThreadDispatcher.Delay(TimeSpan.FromSeconds(interval));
                    if (!_signingIn) return;
                    var poll = await api.PollLoginAsync(_login.DeviceCode);
                    if (!poll.Ok)
                    {
                        _accountError = "The sign-in didn't complete: " + poll.Error.Message;
                        return;
                    }

                    if (poll.Value.Approved)
                    {
                        EditorSession.Save(poll.Value.Token, poll.Value.Email, poll.Value.ExpiresAtUtc == default ? DateTime.UtcNow.AddHours(12) : poll.Value.ExpiresAtUtc);
                        _signingIn = false;
                        RefreshAccount();
                        return;
                    }

                    interval = Math.Max(1, poll.Value.IntervalSeconds);
                }

                if (_signingIn) _accountError = "The sign-in wasn't approved in time; sign in again.";
            }
            catch (Exception e)
            {
                _accountError = "The sign-in failed: " + e.Message;
                Debug.LogException(e);
            }
            finally
            {
                _signingIn = false;
                _login = null;
                Repaint();
            }
        }

        private async void RefreshAccount()
        {
            try
            {
                var r = await EditorSession.Api().WhoAmIAsync();
                if (!r.Ok)
                {
                    if (r.Error.Code == PlaifulErrorCode.Unauthorized)
                    {
                        EditorSession.Clear();
                        _accountError = "Your Plaiful sign-in has expired: sign in again.";
                    }
                    else
                    {
                        _accountError = "Couldn't read your account: " + r.Error.Message;
                    }

                    _who = null;
                    return;
                }

                _who = r.Value;
                _accountError = _who.Products.Count == 0
                    ? "Your account has no products yet: create one in the CMS (DevOps > Deployment), or ask its owner to share it."
                    : null;
                if (_product == null || _who.Products.All(p => p.ProductId != _product))
                {
                    _product = _who.Products.Count == 1 ? _who.Products[0].ProductId : (_config != null ? _config.ProductId : null);
                }
            }
            catch (Exception e)
            {
                _accountError = e.Message;
                Debug.LogException(e);
            }
            finally
            {
                Repaint();
            }
        }

        private async void SignOut()
        {
            var api = EditorSession.Api();
            var own = EditorSession.Source == SessionSource.Window;
            EditorSession.Clear();
            _who = null;
            Repaint();
            if (!own) return; // the CLI's login stays valid for the CLI: only this editor stops using it
            try
            {
                await api.LogoutAsync();
            }
            catch (Exception)
            {
                // Signing out locally is what matters.
            }
        }

        // ── Game ────────────────────────────────────────────────────────────────────────────────────────────

        private void DrawGame()
        {
            if (_who != null && _who.Products.Count > 0)
            {
                var ids = _who.Products.Select(p => p.ProductId).ToList();
                var labels = _who.Products.Select(p => p.ProductId + "  (" + (p.Role ?? "member") + ")").ToArray();
                var index = Mathf.Max(0, ids.IndexOf(_product));
                var next = EditorGUILayout.Popup("Product", index, labels);
                _product = ids[Mathf.Clamp(next, 0, ids.Count - 1)];
                if (GUILayout.Button("Write config for " + _product)) WriteConfig();
                EditorGUILayout.LabelField("Dev comes from Plaiful directly; staging and prod from each environment's CDN copy once their CDN is known.", EditorStyles.wordWrappedMiniLabel);
            }
            else
            {
                EditorGUILayout.LabelField(EditorSession.IsValid ? "Loading your products..." : "Sign in to pick a game.", EditorStyles.wordWrappedLabel);
            }

            if (GUILayout.Button("Import client configuration file..."))
            {
                var path = EditorUtility.OpenFilePanel("Import a Plaiful client configuration (CMS: DevOps > Deployment > Docs)", string.Empty, "md");
                if (!string.IsNullOrEmpty(path))
                {
                    _config = ConfigAssets.FindOrCreate();
                    _syncLines = ConfigSync.ImportFile(_config, path, _product ?? _config.ProductId);
                }
            }

            if (ConfigFileImport.FileExists)
            {
                EditorGUILayout.LabelField(ClientConfigFile.DefaultPath + " (from plaiful init) is imported whenever it changes.", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("Import " + System.IO.Path.GetFileName(ClientConfigFile.DefaultPath) + " now")) ImportCliFile();
            }

            var shown = _syncLines ?? ConfigFileImport.LastLines;
            if (shown != null)
            {
                foreach (var line in shown)
                {
                    EditorGUILayout.HelpBox(line.Environment.ToId() + ": " + line.Detail, line.Written ? MessageType.Info : MessageType.Warning);
                }
            }
        }

        private async void ImportCliFile()
        {
            var file = ClientConfigParser.ParseConfigFile(System.IO.File.ReadAllText(ClientConfigFile.DefaultPath));
            var existing = ConfigAssets.Find()?.ProductId;
            var replace = file.Ok && existing != null && file.ProductId != null && existing != file.ProductId;
            if (replace && !EditorUtility.DisplayDialog("Plaiful", "The config is for " + existing + ". Replace it with " + file.ProductId + "'s?", "Replace", "Cancel"))
            {
                return;
            }

            _busy = "Importing " + ClientConfigFile.DefaultPath + "...";
            Repaint();
            try
            {
                _syncLines = await ConfigFileImport.ImportAsync(replace);
                _config = ConfigAssets.Find();
                _product = _config != null ? _config.ProductId : _product;
                _checks = null;
            }
            catch (Exception e)
            {
                _syncLines = new List<SyncLine> { new SyncLine(PlaifulEnvironment.Dev, false, "Importing failed: " + e.Message) };
                Debug.LogException(e);
            }
            finally
            {
                _busy = null;
                Repaint();
            }
        }

        private async void WriteConfig()
        {
            var product = _product;
            var config = ConfigAssets.FindOrCreate();
            _config = config;
            var existing = config.ProductId;
            if (existing != null && existing != product &&
                !EditorUtility.DisplayDialog("Plaiful", "The config is for " + existing + ". Replace it with " + product + "'s?", "Replace", "Cancel"))
            {
                return;
            }

            if (existing != null && existing != product) ConfigAssets.Reset(config, product);

            _busy = "Writing " + product + "'s config...";
            Repaint();
            try
            {
                _syncLines = await ConfigSync.WriteFromPlaifulAsync(EditorSession.Api(), config, product);
                _checks = null;
            }
            catch (Exception e)
            {
                _syncLines = new List<SyncLine> { new SyncLine(PlaifulEnvironment.Dev, false, "Writing failed: " + e.Message) };
                Debug.LogException(e);
            }
            finally
            {
                _busy = null;
                Repaint();
            }
        }

        // ── Environment ─────────────────────────────────────────────────────────────────────────────────────

        private void DrawEnvironment()
        {
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("Config asset", _config, typeof(PlaifulConfig), false);
            }

            if (_config == null)
            {
                EditorGUILayout.LabelField("No config yet. Write it from Plaiful, import a client configuration file, or run plaiful init in the repo.", EditorStyles.wordWrappedLabel);
                return;
            }

            var current = _config.SelectedEnvironment;
            var picked = (PlaifulEnvironment)EditorGUILayout.EnumPopup("Build environment", current);
            if (picked != current)
            {
                var config = _config;
                EditorApplication.delayCall += () =>
                {
                    if (picked == PlaifulEnvironment.Prod && !ProdGuard.ConfirmProd("Every play session and build")) return;
                    ConfigAssets.SetEnvironment(config, picked);
                    Repaint();
                };
            }

            var forced = PlaifulConfig.EnvironmentFromDefines;
            if (forced.HasValue)
            {
                EditorGUILayout.HelpBox("A PLAIFUL_ENV_" + forced.Value.ToId().ToUpperInvariant() + " scripting define sets the build environment to " + forced.Value.ToId() + ".", MessageType.Info);
            }

            foreach (var env in PlaifulEnvironments.All)
            {
                var missing = _config.Get(env).Missing();
                var state = missing.Count == 0 ? "complete" : missing.Count >= 6 ? "not written" : "missing " + string.Join(", ", missing);
                EditorGUILayout.LabelField(env.ToId(), state, EditorStyles.wordWrappedLabel);
            }
        }

        // ── Player sign-in ──────────────────────────────────────────────────────────────────────────────────

        private void DrawPlayerSignIn()
        {
            EditorGUILayout.LabelField(
                "Players start as anonymous players (no screen) and can link Google later, keeping their progress. In the editor and desktop builds " +
                "Google opens the browser through a Desktop app OAuth client of the game's Google Cloud project (the one behind its Firebase project). " +
                "WebGL uses the Firebase JS SDK; mobile, the Firebase Unity SDK or a Google Sign-In plugin.",
                EditorStyles.wordWrappedMiniLabel);
            if (_config == null) return;
            var google = _config.GoogleSignIn;
            var id = EditorGUILayout.DelayedTextField(new GUIContent("Google client ID", "A Desktop app OAuth client id, ...apps.googleusercontent.com"), google.desktopClientId ?? string.Empty);
            var secret = EditorGUILayout.DelayedTextField(new GUIContent("Google client secret",
                "The Desktop client's secret. Google treats an installed app's secret as not confidential; it ships in desktop builds."), google.desktopClientSecret ?? string.Empty);
            if (id != (google.desktopClientId ?? string.Empty) || secret != (google.desktopClientSecret ?? string.Empty))
            {
                Undo.RecordObject(_config, "Change Google sign-in");
                _config.GoogleSignIn = new GoogleSignInConfig { desktopClientId = id.Trim(), desktopClientSecret = secret.Trim() };
                EditorUtility.SetDirty(_config);
                AssetDatabase.SaveAssets();
            }

            if (!google.IsConfigured)
            {
                EditorGUILayout.HelpBox("No Google client yet: linking Google in the editor and desktop builds reports \"not configured\" until one is set. Anonymous play works without it.", MessageType.None);
            }

            foreach (var env in PlaifulEnvironments.All)
            {
                var values = _config.Get(env);
                var key = ConfigValues.Clean(values.analyticsIngestKey) != null;
                var url = ConfigValues.Clean(values.analyticsIngestUrl) != null;
                EditorGUILayout.LabelField(env.ToId() + " analytics", key && url ? "on (ingest key set)" : !url ? "off (no ingest URL)" : "off (no ingest key)", EditorStyles.wordWrappedLabel);
            }
        }

        // ── Validate ────────────────────────────────────────────────────────────────────────────────────────

        private void DrawValidate()
        {
            if (GUILayout.Button("Validate setup")) Validate();
            if (_checks == null) return;
            foreach (var check in _checks)
            {
                EditorGUILayout.HelpBox(Label(check.State) + "  " + check.Title + ": " + check.Detail, Type(check.State));
            }
        }

        private async void Validate()
        {
            _busy = "Checking...";
            Repaint();
            try
            {
                _config = ConfigAssets.Find();
                _checks = await SetupValidator.RunAsync(_config, EditorSession.IsValid ? EditorSession.Api() : null);
            }
            catch (Exception e)
            {
                _checks = new List<SetupCheck> { new SetupCheck("Validate setup", CheckState.Fail, e.Message) };
                Debug.LogException(e);
            }
            finally
            {
                _busy = null;
                Repaint();
            }
        }

        private static string Label(CheckState state)
        {
            switch (state)
            {
                case CheckState.Pass: return "OK";
                case CheckState.Warn: return "Check";
                case CheckState.Fail: return "Fix";
                default: return "Skipped";
            }
        }

        private static MessageType Type(CheckState state)
        {
            switch (state)
            {
                case CheckState.Pass: return MessageType.Info;
                case CheckState.Warn: return MessageType.Warning;
                case CheckState.Fail: return MessageType.Error;
                default: return MessageType.None;
            }
        }

        private static void Section(string title)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }
    }
}
