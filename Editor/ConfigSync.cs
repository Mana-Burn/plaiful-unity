using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace PlaifulSdk.Editor
{
    /// <summary>What happened to one environment when the config was written.</summary>
    internal sealed class SyncLine
    {
        public SyncLine(PlaifulEnvironment env, bool written, string detail)
        {
            Environment = env;
            Written = written;
            Detail = detail;
        }

        public PlaifulEnvironment Environment { get; }

        public bool Written { get; }

        public string Detail { get; }
    }

    /// <summary>
    /// Writes <see cref="PlaifulConfig"/> from the product's client configuration:
    /// dev from the partner API (the values <c>plaiful docs pull</c> gets, and the dev analytics ingest key for
    /// editors and owners), staging and prod from the public copy on each environment's CDN
    /// (<c>{assetCdnUrl}/config/client-config.md</c>), and any environment from the CMS's exported file.
    /// </summary>
    internal static class ConfigSync
    {
        public static async Task<List<SyncLine>> WriteFromPlaifulAsync(PartnerApi partner, PlaifulConfig config, string product)
        {
            var lines = new List<SyncLine>();
            lines.Add(await WriteDevAsync(partner, config, product));
            foreach (var env in new[] { PlaifulEnvironment.Staging, PlaifulEnvironment.Prod })
            {
                lines.Add(await RefreshFromCdnAsync(config, env, product));
            }

            return lines;
        }

        public static async Task<SyncLine> WriteDevAsync(PartnerApi partner, PlaifulConfig config, string product)
        {
            const PlaifulEnvironment env = PlaifulEnvironment.Dev;
            EnvironmentConfig values = null;
            string note = null;
            var game = await partner.GetGameClientAsync(product);
            if (game.Ok)
            {
                values = ClientConfigParser.ParseJson(game.Value.ClientConfig, env).Resolve(env);
                if (values != null)
                {
                    values.analyticsIngestKey = ConfigValues.Clean(game.Value.AnalyticsIngestKey);
                    note = game.Value.AnalyticsIngestKeyNote;
                }
            }
            else
            {
                // Older partner APIs: the markdown `plaiful docs pull` writes.
                var md = await partner.GetClientConfigMarkdownAsync(product);
                if (!md.Ok) return new SyncLine(env, false, "Couldn't read the dev client configuration: " + game.Error.Message);
                values = ClientConfigParser.ParseMarkdown(md.Value).Resolve(env);
            }

            if (values == null) return new SyncLine(env, false, "The dev client configuration had no values.");
            values.productId = values.productId ?? product;
            ConfigAssets.Write(config, env, values);
            return new SyncLine(env, true, Describe(values) + (note != null ? " " + note + "." : string.Empty));
        }

        public static async Task<SyncLine> RefreshFromCdnAsync(PlaifulConfig config, PlaifulEnvironment env, string product)
        {
            var cdn = ConfigValues.CleanUrl(config.Get(env).assetCdnUrl);
            if (cdn == null)
            {
                return new SyncLine(env, false,
                    "Its CDN isn't known yet (the partner API serves dev only). Import the CMS's Client configuration once " +
                    "(DevOps > Deployment > " + (product ?? "the product") + " > Docs > Client configuration); later writes refresh it from the CDN.");
            }

            var api = new ApiClient(new UnityHttp(), null, new ApiClientOptions { Delay = MainThreadDispatcher.Delay });
            var r = await api.SendAsync(HttpRequest.Get(cdn + "/config/client-config.md"), AuthMode.None);
            if (!r.Ok)
            {
                return new SyncLine(env, false, "Couldn't read " + cdn + "/config/client-config.md (" + r.Error.Message + ").");
            }

            var parsed = ClientConfigParser.ParseMarkdown(r.Value.Text);
            if (product != null && parsed.ProductId != null && parsed.ProductId != product)
            {
                return new SyncLine(env, false, "The " + env.ToId() + " CDN's config is for '" + parsed.ProductId + "', not '" + product + "'; not written.");
            }

            var values = parsed.Resolve(env);
            if (values == null) return new SyncLine(env, false, "The " + env.ToId() + " CDN's client-config.md has no " + env.ToId() + " values.");
            ConfigAssets.Write(config, env, values);
            return new SyncLine(env, true, Describe(values) + " (from the CDN copy, rewritten only on provision, Catch up or Set Firebase).");
        }

        /// <summary>Writes every environment in a client-config file (the CMS export, or one environment's manifest).</summary>
        public static List<SyncLine> ImportFile(PlaifulConfig config, string path, string product)
        {
            var lines = new List<SyncLine>();
            var parsed = ClientConfigParser.ParseMarkdown(File.ReadAllText(path));
            if (product != null && parsed.ProductId != null && parsed.ProductId != product)
            {
                lines.Add(new SyncLine(PlaifulEnvironment.Dev, false, "The file is for '" + parsed.ProductId + "', not '" + product + "'; nothing written."));
                return lines;
            }

            foreach (var env in PlaifulEnvironments.All)
            {
                var values = parsed.Resolve(env);
                if (values == null)
                {
                    lines.Add(new SyncLine(env, false, "Not in the file."));
                    continue;
                }

                ConfigAssets.Write(config, env, values);
                lines.Add(new SyncLine(env, true, Describe(values)));
            }

            return lines;
        }

        private static string Describe(EnvironmentConfig values)
        {
            var missing = values.Missing();
            return missing.Count == 0 ? "Written; complete." : "Written; still missing " + string.Join(", ", missing) + ".";
        }
    }
}
