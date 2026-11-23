using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace PlaifulSdk.Editor
{
    /// <summary>
    /// Imports the client configuration <c>plaiful init</c> writes (<see cref="ClientConfigFile.DefaultPath"/>) into
    /// <see cref="PlaifulConfig"/> whenever Unity imports the file: on the first open of a project the CLI set up, and
    /// each time the CLI rewrites it. A linked repo gets its config without the window. An environment the file lacks is
    /// refreshed from its CDN copy when the asset already knows that CDN, as <b>Write config</b> does.
    /// </summary>
    internal sealed class ConfigFileImport : AssetPostprocessor
    {
        /// <summary>What the last import did (the window shows it), or null.</summary>
        public static List<SyncLine> LastLines { get; private set; }

        /// <summary>True when the project has the file.</summary>
        public static bool FileExists => File.Exists(ClientConfigFile.DefaultPath);

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (!imported.Any(IsConfigFile)) return;
            // Not from inside the import: creating the asset there is unsafe.
            EditorApplication.delayCall += () => ImportAsync(false).ContinueWith(
                t => Debug.LogException(t.Exception), TaskContinuationOptions.OnlyOnFaulted);
        }

        /// <summary>True for the file's path (either slash).</summary>
        public static bool IsConfigFile(string assetPath)
        {
            return string.Equals((assetPath ?? string.Empty).Replace('\\', '/'), ClientConfigFile.DefaultPath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Writes the file into the config. A file for another product than the config's isn't written unless
        /// <paramref name="replaceOtherProduct"/> (the window asks first).
        /// </summary>
        public static Task<List<SyncLine>> ImportAsync(bool replaceOtherProduct)
        {
            if (!FileExists)
            {
                LastLines = new List<SyncLine>();
                return Task.FromResult(LastLines);
            }

            return ImportAsync(ClientConfigFile.DefaultPath, null, replaceOtherProduct);
        }

        /// <summary>Writes the file at <paramref name="path"/> into <paramref name="target"/> (null: the project's config, made if needed).</summary>
        internal static async Task<List<SyncLine>> ImportAsync(string path, PlaifulConfig target, bool replaceOtherProduct)
        {
            var lines = new List<SyncLine>();
            LastLines = lines;
            var file = ClientConfigParser.ParseConfigFile(File.ReadAllText(path));
            if (!file.Ok)
            {
                lines.Add(new SyncLine(PlaifulEnvironment.Dev, false, path + ": " + file.Problem));
                Debug.LogWarning("[Plaiful] " + path + ": " + file.Problem);
                return lines;
            }

            var config = target != null ? target : ConfigAssets.FindOrCreate();
            var existing = config.ProductId;
            if (existing != null && file.ProductId != null && existing != file.ProductId)
            {
                if (!replaceOtherProduct)
                {
                    var why = path + " is for '" + file.ProductId + "', and the config is for '" + existing +
                              "': not imported. Use Window > Plaiful to replace it.";
                    lines.Add(new SyncLine(PlaifulEnvironment.Dev, false, why));
                    Debug.LogWarning("[Plaiful] " + why);
                    return lines;
                }

                ConfigAssets.Reset(config, file.ProductId);
            }

            foreach (var env in PlaifulEnvironments.All)
            {
                var values = file.Config.Resolve(env);
                if (values != null)
                {
                    ConfigAssets.Write(config, env, values);
                    var missing = values.Missing();
                    lines.Add(new SyncLine(env, true, "From plaiful init" + (missing.Count == 0 ? "; complete." : "; still missing " + string.Join(", ", missing) + ".")));
                    continue;
                }

                // Not in the file: refresh it from its CDN copy if the asset knows the CDN, else say what the CLI said.
                if (ConfigValues.CleanUrl(config.Get(env).assetCdnUrl) != null)
                {
                    lines.Add(await ConfigSync.RefreshFromCdnAsync(config, env, file.ProductId ?? existing));
                }
                else
                {
                    file.MissingNotes.TryGetValue(env, out var note);
                    lines.Add(new SyncLine(env, false, "Not in " + path + (note != null ? ": " + note : ".")));
                }
            }

            Debug.Log("[Plaiful] Imported " + path + " (" + (file.ProductId ?? "no product") + ", " +
                      (file.WrittenBy ?? "plaiful") + ") into " + AssetDatabase.GetAssetPath(config) + ": " +
                      string.Join("; ", lines.Select(l => l.Environment.ToId() + (l.Written ? " written" : " not written"))) + ".");
            return lines;
        }
    }
}
