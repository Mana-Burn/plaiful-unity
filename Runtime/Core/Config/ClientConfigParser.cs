using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// A product's client configuration as read from one of its published forms, per environment.
    /// </summary>
    public sealed class ParsedClientConfig
    {
        /// <summary>The product id the file names, or null.</summary>
        public string ProductId { get; set; }

        /// <summary>The environments the file has values for. An environment it doesn't mention is absent.</summary>
        public Dictionary<PlaifulEnvironment, EnvironmentConfig> Environments { get; } =
            new Dictionary<PlaifulEnvironment, EnvironmentConfig>();

        /// <summary>
        /// A Firebase configuration shared by every environment in the file (the CMS export's
        /// "Game client Firebase" block), or null.
        /// </summary>
        public FirebaseWebConfig SharedFirebase { get; set; }

        /// <summary>True when the file has values for <paramref name="environment"/>.</summary>
        public bool Has(PlaifulEnvironment environment)
        {
            return Environments.ContainsKey(environment);
        }

        /// <summary>
        /// One environment's values, completed with the file's product id and shared Firebase where the environment
        /// doesn't carry its own. Null when the file has nothing for that environment.
        /// </summary>
        public EnvironmentConfig Resolve(PlaifulEnvironment environment)
        {
            if (!Environments.TryGetValue(environment, out var env)) return null;
            var c = env.Clone();
            if (ConfigValues.Clean(c.productId) == null) c.productId = ProductId;
            if ((c.firebase == null || !c.firebase.IsComplete) && SharedFirebase != null) c.firebase = SharedFirebase.Clone();
            return c.Normalized();
        }

        internal EnvironmentConfig Get(PlaifulEnvironment environment)
        {
            if (!Environments.TryGetValue(environment, out var env))
            {
                env = new EnvironmentConfig { firebase = null };
                Environments[environment] = env;
            }

            return env;
        }
    }

    /// <summary>
    /// Reads a product's client configuration. Accepts the live per-environment manifest
    /// (<c>{assetCdnUrl}/config/client-config.md</c>, and the dev copy <c>plaiful docs pull</c> writes), the CMS's
    /// multi-environment export (one table per environment), and the JSON object the partner API returns.
    /// Unknown text is ignored; nothing here throws for a malformed file.
    /// </summary>
    public static class ClientConfigParser
    {
        private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        private static readonly Regex ProductLine =
            new Regex(@"^\s*-\s*Product(?: namespace)?:\s*\**\s*`([^`]+)`", Opts | RegexOptions.Multiline);

        private static readonly Regex ProductNamespaceBold =
            new Regex(@"^\s*-\s*\*\*Product namespace:\*\*\s*`([^`]+)`", Opts | RegexOptions.Multiline);

        private static readonly Regex Title = new Regex(
            @"^#\s+([a-z0-9-]+)\s+—\s+(?:game\s+)?client configuration(?:\s+\((dev|staging|prod)\))?",
            Opts | RegexOptions.Multiline);

        private static readonly Regex Heading = new Regex(@"^##\s+(.+?)\s*$", Opts);
        private static readonly Regex TableRow = new Regex(@"^\s*\|\s*([^|]+?)\s*\|\s*(.+?)\s*\|\s*$", Opts);
        private static readonly Regex BoldBullet = new Regex(@"^\s*-\s*\*\*(.+?):\*\*\s*(.*)$", Opts);
        private static readonly Regex PlainBullet = new Regex(@"^\s*-\s*([^:`]+):\s*(.*)$", Opts);
        private static readonly Regex Backticked = new Regex("`([^`]+)`", Opts);
        private static readonly Regex JsonBlock = new Regex(@"```json\s*\r?\n([\s\S]*?)```", Opts);
        private static readonly Regex Firebase = new Regex("firebase", Opts);

        private enum Field
        {
            None,
            ApiBase,
            Cdn,
            Ovid,
            Prism,
            Analytics,
        }

        /// <summary>Parses a <c>client-config.md</c> (either published form).</summary>
        public static ParsedClientConfig ParseMarkdown(string markdown)
        {
            var output = new ParsedClientConfig();
            if (string.IsNullOrEmpty(markdown)) return output;

            var product = ProductLine.Match(markdown);
            if (!product.Success) product = ProductNamespaceBold.Match(markdown);
            if (product.Success) output.ProductId = product.Groups[1].Value.Trim();

            var title = Title.Match(markdown);
            if (output.ProductId == null && title.Success) output.ProductId = title.Groups[1].Value;
            var titleEnv = title.Success && title.Groups[2].Success ? PlaifulEnvironments.Parse(title.Groups[2].Value) : null;

            // Tables (the CMS export) and bullets (the live manifest), filed under the nearest "## <env>" heading.
            PlaifulEnvironment? section = null;
            var firebaseSection = false;
            string fbProject = null, fbDomain = null, fbKey = null;
            foreach (var rawLine in markdown.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                var h = Heading.Match(line);
                if (h.Success)
                {
                    section = PlaifulEnvironments.Parse(h.Groups[1].Value);
                    firebaseSection = Firebase.IsMatch(h.Groups[1].Value);
                    continue;
                }

                var target = section ?? titleEnv;
                var row = TableRow.Match(line);
                if (row.Success && target.HasValue)
                {
                    var field = FieldFor(row.Groups[1].Value);
                    if (field != Field.None) Set(output.Get(target.Value), field, CellValue(row.Groups[2].Value));
                    continue;
                }

                var bullet = BoldBullet.Match(line);
                if (!bullet.Success && firebaseSection) bullet = PlainBullet.Match(line);
                if (!bullet.Success) continue;

                var label = bullet.Groups[1].Value.Trim().ToLowerInvariant();
                if (firebaseSection)
                {
                    var v = CellValue(bullet.Groups[2].Value);
                    if (v != null && label.StartsWith("project id", StringComparison.Ordinal)) fbProject = v;
                    if (v != null && label.StartsWith("auth domain", StringComparison.Ordinal)) fbDomain = v;
                    if (v != null && label.StartsWith("web api key", StringComparison.Ordinal)) fbKey = v;
                    continue;
                }

                var f = FieldFor(label);
                if (f != Field.None && target.HasValue) Set(output.Get(target.Value), f, CellValue(bullet.Groups[2].Value));
            }

            if (titleEnv.HasValue)
            {
                var fb = FirebaseFrom(fbProject, fbKey, fbDomain);
                if (fb != null) output.Get(titleEnv.Value).firebase = fb;
            }

            // JSON blocks override the prose: the manifest's copy-paste block, and the export's Firebase block.
            foreach (Match m in JsonBlock.Matches(markdown))
            {
                JObject block;
                try
                {
                    block = JToken.Parse(m.Groups[1].Value) as JObject;
                }
                catch (JsonException)
                {
                    continue;
                }

                if (block == null) continue;
                if (block.ContainsKey("apiBaseUrl") || block.ContainsKey("assetCdnUrl"))
                {
                    var env = PlaifulEnvironments.Parse(Str(block["environment"])) ?? titleEnv;
                    if (!env.HasValue) continue;
                    ApplyJson(output, env.Value, block);
                }
                else if (block.ContainsKey("projectId"))
                {
                    var fb = FirebaseFrom(block);
                    if (fb != null) output.SharedFirebase = fb;
                }
            }

            return output;
        }

        /// <summary>
        /// Reads one environment's client configuration from its JSON form (the manifest's copy-paste block, or the
        /// <c>client_config</c> object of the partner API's <c>GET /partner/{product}/game</c>).
        /// </summary>
        /// <param name="json">The JSON object.</param>
        /// <param name="fallbackEnvironment">Used when the object has no <c>environment</c> field.</param>
        public static ParsedClientConfig ParseJson(JObject json, PlaifulEnvironment? fallbackEnvironment = null)
        {
            var output = new ParsedClientConfig();
            if (json == null) return output;
            var env = PlaifulEnvironments.Parse(Str(json["environment"])) ?? fallbackEnvironment;
            if (env.HasValue) ApplyJson(output, env.Value, json);
            return output;
        }

        /// <summary>Reads one environment's JSON client configuration from text. Malformed JSON yields an empty result.</summary>
        public static ParsedClientConfig ParseJson(string json, PlaifulEnvironment? fallbackEnvironment = null)
        {
            try
            {
                return ParseJson(JToken.Parse(json ?? string.Empty) as JObject, fallbackEnvironment);
            }
            catch (JsonException)
            {
                return new ParsedClientConfig();
            }
        }

        /// <summary>
        /// Reads the file <c>plaiful init</c> writes in a Unity project (<see cref="ClientConfigFile.DefaultPath"/>):
        /// every environment it knows, with the analytics ingest key where it has one. Never throws; a file that isn't
        /// one gives a <see cref="ClientConfigFile.Problem"/>.
        /// </summary>
        public static ClientConfigFile ParseConfigFile(string json)
        {
            var file = new ClientConfigFile();
            JObject root;
            try
            {
                root = JToken.Parse(json ?? string.Empty) as JObject;
            }
            catch (JsonException e)
            {
                file.Problem = "It isn't JSON (" + e.Message + ").";
                return file;
            }

            if (root == null || Str(root["format"]) == null || !Str(root["format"]).StartsWith(ClientConfigFile.FormatFamily, StringComparison.Ordinal))
            {
                file.Problem = "It isn't a Plaiful client configuration file (no \"format\": \"" + ClientConfigFile.Format + "\").";
                return file;
            }

            file.ProductId = NonEmpty(root["product"]);
            file.WrittenAt = Str(root["written_at"]);
            file.WrittenBy = Str(root["written_by"]);
            file.Config.ProductId = file.ProductId;
            if (root["environments"] is JObject envs)
            {
                foreach (var env in PlaifulEnvironments.All)
                {
                    if (!(envs[env.ToId()] is JObject block)) continue;
                    ApplyJson(file.Config, env, block);
                    var key = NonEmpty(block["analyticsIngestKey"]);
                    if (key != null) file.Config.Get(env).analyticsIngestKey = key;
                }
            }

            // The file names one product; an environment block naming another doesn't change that.
            file.Config.ProductId = file.ProductId ?? file.Config.ProductId;
            if (root["missing"] is JObject missing)
            {
                foreach (var env in PlaifulEnvironments.All)
                {
                    var why = Str(missing[env.ToId()]);
                    if (why != null && !file.Config.Has(env)) file.MissingNotes[env] = why;
                }
            }

            return file;
        }

        private static void ApplyJson(ParsedClientConfig output, PlaifulEnvironment env, JObject block)
        {
            var v = output.Get(env);
            void SetIf(Field f, JToken token)
            {
                var s = NonEmpty(token);
                if (s != null) Set(v, f, s);
            }

            SetIf(Field.ApiBase, block["apiBaseUrl"]);
            SetIf(Field.Cdn, block["assetCdnUrl"]);
            SetIf(Field.Ovid, block["ovidApiUrl"]);
            SetIf(Field.Prism, block["prismWsUrl"]);
            SetIf(Field.Analytics, block["analyticsIngestUrl"]);
            var fb = FirebaseFrom(block["firebase"] as JObject);
            if (fb != null) v.firebase = fb;
            var p = NonEmpty(block["productId"]);
            if (p != null)
            {
                output.ProductId = p;
                v.productId = p;
            }
        }

        private static Field FieldFor(string label)
        {
            var l = label.Trim().ToLowerInvariant();
            if (l.StartsWith("api base", StringComparison.Ordinal)) return Field.ApiBase;
            if (l.StartsWith("cdn", StringComparison.Ordinal) || l.StartsWith("asset cdn", StringComparison.Ordinal)) return Field.Cdn;
            if (l.StartsWith("ovid rest", StringComparison.Ordinal)) return Field.Ovid;
            if (l.StartsWith("prism websocket", StringComparison.Ordinal)) return Field.Prism;
            if (l.StartsWith("analytics ingest", StringComparison.Ordinal)) return Field.Analytics;
            return Field.None;
        }

        private static void Set(EnvironmentConfig env, Field field, string value)
        {
            var url = ConfigValues.CleanUrl(value);
            switch (field)
            {
                case Field.ApiBase: env.apiBaseUrl = url; break;
                case Field.Cdn: env.assetCdnUrl = url; break;
                case Field.Ovid: env.ovidApiUrl = url; break;
                case Field.Prism: env.prismWsUrl = url; break;
                case Field.Analytics: env.analyticsIngestUrl = url; break;
            }
        }

        /// <summary>A table cell or bullet's value: its first backticked token, unless that's a placeholder.</summary>
        private static string CellValue(string text)
        {
            var m = Backticked.Match(text);
            return m.Success ? ConfigValues.Clean(m.Groups[1].Value) : null;
        }

        private static string Str(JToken token)
        {
            return token != null && token.Type == JTokenType.String ? (string)token : null;
        }

        private static string NonEmpty(JToken token)
        {
            return ConfigValues.Clean(Str(token));
        }

        private static FirebaseWebConfig FirebaseFrom(JObject o)
        {
            if (o == null) return null;
            var fb = FirebaseFrom(NonEmpty(o["projectId"]), NonEmpty(o["apiKey"]) ?? NonEmpty(o["webApiKey"]), NonEmpty(o["authDomain"]));
            if (fb == null) return null;
            // The game's mobile apps in its Firebase project (PLAI-246): firebase.apps.android / .ios.
            if (o["apps"] is JObject apps)
            {
                fb.android = AppFrom(apps["android"] as JObject, "packageName");
                fb.ios = AppFrom(apps["ios"] as JObject, "bundleId");
            }

            return fb;
        }

        private static FirebaseAppConfig AppFrom(JObject o, string idField)
        {
            if (o == null) return new FirebaseAppConfig();
            return new FirebaseAppConfig { appId = NonEmpty(o["appId"]), bundleId = NonEmpty(o[idField]) ?? NonEmpty(o["bundleId"]), apiKey = NonEmpty(o["apiKey"]) };
        }

        private static FirebaseWebConfig FirebaseFrom(string projectId, string apiKey, string authDomain)
        {
            projectId = ConfigValues.Clean(projectId);
            apiKey = ConfigValues.Clean(apiKey);
            authDomain = ConfigValues.Clean(authDomain) ?? (projectId != null ? projectId + ".firebaseapp.com" : null);
            if (projectId == null || apiKey == null || authDomain == null) return null;
            return new FirebaseWebConfig { projectId = projectId, webApiKey = apiKey, authDomain = authDomain };
        }
    }
}
