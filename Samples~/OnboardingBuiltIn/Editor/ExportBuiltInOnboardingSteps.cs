using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace PlaifulSdk.Samples
{
    /// <summary>
    /// Tools > Plaiful > Export built-in onboarding steps: writes the steps this build ships
    /// (<see cref="ExampleBuiltInSteps"/>; yours, in your game) to <c>resources/onboarding/&lt;product&gt;/builtin.json</c>
    /// in the repo <c>plaiful init</c> set up, for the build in Player Settings (the <c>?build=</c> the game sends):
    /// <code>
    /// plaiful onboarding builtin publish            # reads resources/onboarding/&lt;product&gt;/builtin.json and its "build"
    /// </code>
    /// Run it (and publish) for each build whose steps change, for example from your build script.
    /// </summary>
    public static class ExportBuiltInOnboardingSteps
    {
        [MenuItem("Tools/Plaiful/Export built-in onboarding steps")]
        public static void ExportFromMenu()
        {
            var path = DefaultPath();
            if (path == null)
            {
                path = EditorUtility.SaveFilePanel("Export built-in onboarding steps", Directory.GetCurrentDirectory(), "builtin", "json");
                if (string.IsNullOrEmpty(path)) return;
            }

            var problems = Export(path, PlayerSettings.bundleVersion);
            if (problems == null) EditorUtility.DisplayDialog("Built-in onboarding steps", "Written to " + path + ".\n\nPublish them with:\nplaiful onboarding builtin publish", "OK");
            else EditorUtility.DisplayDialog("Built-in onboarding steps", "Not written:\n" + problems, "OK");
        }

        /// <summary>Writes the manifest for <paramref name="build"/> to <paramref name="path"/>; the problems, or null when written.</summary>
        public static string Export(string path, string build)
        {
            var manifest = OnboardingBuiltInManifest.Export(build, ExampleBuiltInSteps.All());
            var problems = manifest.Validate();
            if (problems.Count > 0) return string.Join("\n", problems);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.WriteAllText(path, manifest.ToFileText() + "\n", new UTF8Encoding(false));
            Debug.Log("Plaiful: " + manifest.Steps.Count + " built-in onboarding steps for build " + build + " written to " + path + ".");
            return null;
        }

        /// <summary><c>resources/onboarding/&lt;product&gt;/builtin.json</c> beside the nearest <c>.plaiful.json</c> above the project, or null.</summary>
        private static string DefaultPath()
        {
            var dir = new DirectoryInfo(Path.GetFullPath(Path.Combine(Application.dataPath, "..")));
            for (; dir != null; dir = dir.Parent)
            {
                var file = Path.Combine(dir.FullName, ".plaiful.json");
                if (!File.Exists(file)) continue;
                try
                {
                    var product = (string)JObject.Parse(File.ReadAllText(file))["product"];
                    if (!string.IsNullOrEmpty(product)) return Path.Combine(dir.FullName, "resources", "onboarding", product, "builtin.json");
                }
                catch (Newtonsoft.Json.JsonException)
                {
                }

                return null;
            }

            return null;
        }
    }
}
