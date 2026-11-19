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
    /// <b>Validate setup</b>: read-only checks that name what's missing in plain words. Nothing here signs a player in
    /// or changes anything on the platform.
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
            checks.Add(new SetupCheck("Sample record", CheckState.Skip,
                "Reading a record needs a player signed in to the game's Firebase project; that check comes with Plaiful.Auth (U1). The quickstart sample reads one now."));
            return checks;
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
