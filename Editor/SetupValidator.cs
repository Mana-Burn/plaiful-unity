using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace PlaifulSdk.Editor
{
    internal enum CheckState
    {
        Pass,
        Warn,
        Fail,
        Skip,
    }

    /// <summary>One line of Validate setup.</summary>
    internal sealed class SetupCheck
    {
        public SetupCheck(string title, CheckState state, string detail)
        {
            Title = title;
            State = state;
            Detail = detail;
        }

        public string Title { get; }

        public CheckState State { get; }

        public string Detail { get; }
    }

    /// <summary>
    /// <b>Validate setup</b>: checks that name what's missing in plain words. They change nothing on the platform; the
    /// sample read signs one anonymous player in to the game's Firebase project (kept in EditorPrefs and reused).
    /// </summary>
    internal static class SetupValidator
    {
        public static async Task<List<SetupCheck>> RunAsync(PlaifulConfig config, PartnerApi partner, IHttp http = null)
        {
            var checks = new List<SetupCheck>();
            http = http ?? new UnityHttp();
            var api = new ApiClient(http, null, new ApiClientOptions { Retry = RetryPolicy.None, TimeoutSeconds = 10, Delay = MainThreadDispatcher.Delay });

            if (config == null)
            {
                checks.Add(new SetupCheck("Config", CheckState.Fail, "There's no PlaifulConfig yet: sign in, pick the game and press Write config."));
                return checks;
            }

            var path = AssetDatabase.GetAssetPath(config);
            checks.Add(ConfigAssets.IsLoadable(path)
                ? new SetupCheck("Config", CheckState.Pass, path + ", build environment " + config.BuildEnvironment.ToId() + ".")
                : new SetupCheck("Config", CheckState.Fail, path + " isn't where Plaiful.StartAsync looks: move it to a Resources folder and name it " + PlaifulConfig.ResourceName + "."));

            var product = config.ProductId;
            foreach (var env in PlaifulEnvironments.All)
            {
                var values = config.Get(env).Normalized();
                var isBuild = env == config.BuildEnvironment;
                var label = env.ToId();
                if (values.apiBaseUrl == null && values.assetCdnUrl == null && !values.HasGameFirebase)
                {
                    checks.Add(new SetupCheck(label, isBuild ? CheckState.Fail : CheckState.Skip,
                        "Not written yet." + (env == PlaifulEnvironment.Dev ? " Press Write config." : " Import the CMS's Client configuration, or write it once the product is provisioned in " + label + ".")));
                    continue;
                }

                var missing = values.Missing();
                checks.Add(missing.Count == 0
                    ? new SetupCheck(label + ": config", CheckState.Pass, "Complete for " + (values.productId ?? product) + ".")
                    : new SetupCheck(label + ": config", isBuild ? CheckState.Fail : CheckState.Warn, "Missing " + string.Join(", ", missing) + "."));

                checks.Add(await CheckFirebaseAsync(api, label, values, product));
                checks.Add(await CheckGatewayAsync(api, label, values));
                checks.Add(await CheckCdnAsync(api, label, values));
            }

            checks.Add(await CheckAgentsAsync(partner, product));
            checks.AddRange(await CheckSampleReadAsync(config, partner, http));
            return checks;
        }

        /// <summary>
        /// A real read as a player: an anonymous sign-in to the game's Firebase project (one player per editor, reused),
        /// one record of the product's first agent, and the player profile route (which shows whether the access mode
        /// admits anonymous players).
        /// </summary>
        internal static async Task<List<SetupCheck>> CheckSampleReadAsync(PlaifulConfig config, PartnerApi partner, IHttp http, ISessionStore store = null)
        {
            var checks = new List<SetupCheck>();
            var env = config.BuildEnvironment;
            var label = env.ToId();
            var values = config.Get(env).Normalized();
            var signInTitle = label + ": anonymous sign-in";
            if (!values.HasGameFirebase || values.firebase.webApiKey == null || values.apiBaseUrl == null)
            {
                checks.Add(new SetupCheck(label + ": sample read", CheckState.Skip, "Needs the " + label + " gateway and the game's Firebase web config (see above)."));
                return checks;
            }

            var project = values.firebase.projectId;
            var auth = new FirebaseRestAuth(values.firebase, http, store ?? new EditorPrefsSessionStore(),
                new FirebaseRestAuthOptions { StorageKey = "validate." + project });
            var signedIn = await PlaifulAuthStartup.RestoreOrSignInAnonymouslyAsync(auth, true);
            if (!signedIn.Ok)
            {
                checks.Add(FirebaseAuthErrors.IsMethodDisabled(signedIn.Error)
                    ? new SetupCheck(signInTitle, CheckState.Warn,
                        "Anonymous sign-in is off in " + project + ", so players can't start playing before they sign in, and this check can't read as a player. " +
                        "Someone with the game's Firebase console turns it on: Authentication > Sign-in method > Anonymous > Enable.")
                    : new SetupCheck(signInTitle, CheckState.Warn, "Couldn't sign an anonymous player in to " + project + ": " + signedIn.Error.Message));
                return checks;
            }

            checks.Add(new SetupCheck(signInTitle, CheckState.Pass, "Signed in to " + project + " as an anonymous player (" + signedIn.Value.Uid + "; this editor reuses it)."));
            var api = new ApiClient(http, auth, new ApiClientOptions { Retry = RetryPolicy.None, TimeoutSeconds = 15, Delay = MainThreadDispatcher.Delay });

            var recordTitle = label + ": sample record";
            string agent = null;
            if (partner != null && partner.HasSession && config.ProductId != null)
            {
                var agents = await partner.ListAgentsAsync(config.ProductId);
                if (agents.Ok && agents.Value.Count > 0) agent = agents.Value[0].Name;
            }

            if (agent == null)
            {
                checks.Add(new SetupCheck(recordTitle, CheckState.Skip,
                    partner != null && partner.HasSession ? "The product has no agents to read yet." : "Sign in to Plaiful (or run plaiful login) so the check can pick one of the product's agents."));
            }
            else
            {
                var read = await api.GetJsonAsync(values.apiBaseUrl + "/game/" + Uri.EscapeDataString(agent) + "?limit=1");
                if (read.Ok)
                {
                    var items = ContentReader.UnwrapItems(read.Value);
                    checks.Add(new SetupCheck(recordTitle, CheckState.Pass, "Read " + (items?.Count ?? 0) + " record of " + agent + " from the gateway as that player."));
                }
                else
                {
                    checks.Add(new SetupCheck(recordTitle, CheckState.Fail, ReadFailure(read.Error, agent, project)));
                }
            }

            var profileTitle = label + ": player profile";
            var profile = await api.SendAsync(HttpRequest.Get(values.apiBaseUrl + "/game/player-profile"));
            var status = profile.Ok ? profile.Status : profile.Error.Status;
            if (profile.Ok || ProfileClient.IsMissingProfile(profile.Error))
            {
                checks.Add(new SetupCheck(profileTitle, CheckState.Pass, "The profile route admits anonymous players in " + label + ": play-first saves work."));
            }
            else if (profile.Error.IsNotApproved)
            {
                checks.Add(new SetupCheck(profileTitle, CheckState.Warn,
                    "The profile route refuses anonymous players in " + label + " (403 not_approved): the product's access mode is allowlist (verified Google emails only) or closed. " +
                    "Records still load, but play-first saves need the mode open, or the player's uid on the approved list. Plaiful sets it (the CLI and CMS can't): ask Plaiful."));
            }
            else
            {
                checks.Add(new SetupCheck(profileTitle, status >= 500 ? CheckState.Fail : CheckState.Warn, "GET /game/player-profile answered " + profile.Error + "."));
            }

            return checks;
        }

        private static string ReadFailure(PlaifulError error, string agent, string project)
        {
            if (error.ServerCode == "wrong_firebase_project" || (error.Status == 403 && !error.IsNotApproved))
            {
                return "The gateway refused a " + project + " token for " + agent + " (" + error + "): its game Firebase project isn't " + project + ". Run Set Firebase in the CMS, then Write config.";
            }

            if (error.Status == 401) return "The gateway refused the player's token for " + agent + " (401): its game Firebase isn't set (Set Firebase in the CMS).";
            return "Couldn't read " + agent + ": " + error + ".";
        }

        private static async Task<SetupCheck> CheckFirebaseAsync(ApiClient api, string label, EnvironmentConfig values, string product)
        {
            var title = label + ": game Firebase";
            if (!values.HasGameFirebase)
            {
                return new SetupCheck(title, CheckState.Fail,
                    "No game Firebase project in " + label + ", so its /game routes are closed: no player token is accepted. " +
                    "Someone with the product in the CMS runs Set Firebase (DevOps > Deployment > " + (product ?? "the product") + " > Set Firebase), then press Write config again.");
            }

            if (values.firebase.webApiKey == null)
            {
                return new SetupCheck(title, CheckState.Fail, "Project " + values.firebase.projectId + " is set but its web API key isn't: run Set Firebase again with the key.");
            }

            var r = await api.GetJsonAsync("https://identitytoolkit.googleapis.com/v1/projects?key=" + Uri.EscapeDataString(values.firebase.webApiKey), AuthMode.None);
            if (!r.Ok)
            {
                if (r.Error.Code == PlaifulErrorCode.Network || r.Error.Code == PlaifulErrorCode.Timeout)
                {
                    return new SetupCheck(title, CheckState.Warn, "Project " + values.firebase.projectId + "; couldn't reach Firebase to check the key (" + r.Error.Message + ").");
                }

                return new SetupCheck(title, CheckState.Fail, "Firebase refused the web API key for " + values.firebase.projectId + " (" + r.Error.Message + "). Check the key in the product's Set Firebase.");
            }

            // The reply names the project by number, not by id, so the key is checked for validity only.
            var domains = r.Value?["authorizedDomains"] as JArray;
            return new SetupCheck(title, CheckState.Pass, "Project " + values.firebase.projectId + "; the web API key is valid" +
                (domains != null ? " (" + domains.Count + " authorized domains)." : "."));
        }

        private static async Task<SetupCheck> CheckGatewayAsync(ApiClient api, string label, EnvironmentConfig values)
        {
            var title = label + ": gateway";
            if (values.apiBaseUrl == null) return new SetupCheck(title, CheckState.Fail, "No apiBaseUrl.");
            // A /game route without a token: a provisioned gateway answers 401 (it wants a player's sign-in).
            var r = await api.SendAsync(HttpRequest.Get(values.apiBaseUrl + "/game/player-profile"), AuthMode.None);
            var status = r.Ok ? r.Status : r.Error.Status;
            if (status == 401 || status == 403) return new SetupCheck(title, CheckState.Pass, values.apiBaseUrl + " answers and asks for a player's sign-in, as it should.");
            if (status == 0) return new SetupCheck(title, CheckState.Fail, "Couldn't reach " + values.apiBaseUrl + " (" + r.Error.Message + ").");
            if (status == 404) return new SetupCheck(title, CheckState.Warn, values.apiBaseUrl + " answers, but has no /game/player-profile route: the product may need Catch up in the CMS.");
            if (status >= 500) return new SetupCheck(title, CheckState.Fail, values.apiBaseUrl + " answered " + status + ".");
            return new SetupCheck(title, CheckState.Warn, values.apiBaseUrl + " answered " + status + " without a sign-in; expected 401.");
        }

        private static async Task<SetupCheck> CheckCdnAsync(ApiClient api, string label, EnvironmentConfig values)
        {
            var title = label + ": CDN";
            if (values.assetCdnUrl == null) return new SetupCheck(title, CheckState.Fail, "No assetCdnUrl.");
            var r = await api.SendAsync(HttpRequest.Get(values.assetCdnUrl + "/config/client-config.md"), AuthMode.None);
            if (r.Ok) return new SetupCheck(title, CheckState.Pass, values.assetCdnUrl + " serves the product's client configuration.");
            if (r.Error.Status == 403 || r.Error.Status == 404)
            {
                return new SetupCheck(title, CheckState.Warn, values.assetCdnUrl + " answers, but has no config/client-config.md: Catch up in the CMS writes it.");
            }

            return new SetupCheck(title, CheckState.Fail, "Couldn't reach " + values.assetCdnUrl + " (" + r.Error.Message + ").");
        }

        private static async Task<SetupCheck> CheckAgentsAsync(PartnerApi partner, string product)
        {
            const string title = "dev: agents";
            if (product == null) return new SetupCheck(title, CheckState.Skip, "No product in the config.");
            if (partner == null || !partner.HasSession) return new SetupCheck(title, CheckState.Skip, "Sign in to list the product's agents.");
            var r = await partner.ListAgentsAsync(product);
            if (!r.Ok) return new SetupCheck(title, CheckState.Warn, "Couldn't list " + product + "'s agents (" + r.Error.Message + ").");
            if (r.Value.Count == 0) return new SetupCheck(title, CheckState.Warn, product + " has no SmartBuilder agents yet, so there are no records to read.");
            var names = new List<string>();
            foreach (var a in r.Value) names.Add(a.Name);
            return new SetupCheck(title, CheckState.Pass, r.Value.Count + " agent(s): " + string.Join(", ", names) + ".");
        }
    }
}
