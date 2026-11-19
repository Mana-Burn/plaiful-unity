using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace PlaifulSdk.Editor
{
    /// <summary>
    /// Asks before the editor plays, or builds, against prod. In batch mode (CI) there is nobody to ask: the build
    /// goes ahead and says so in the log.
    /// </summary>
    [InitializeOnLoad]
    internal static class ProdGuard
    {
        static ProdGuard()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        /// <summary>True when the user agrees (or there's nothing to agree to).</summary>
        public static bool ConfirmProd(string action)
        {
            if (Application.isBatchMode) return true;
            var config = ConfigAssets.Find();
            var product = config != null ? config.ProductId ?? "this product" : "this product";
            return EditorUtility.DisplayDialog(
                "Plaiful: use prod?",
                action + " will talk to " + product + "'s production environment: real players' data and live content.",
                "Use prod",
                "Cancel");
        }

        private static void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change != PlayModeStateChange.ExitingEditMode) return;
            var config = ConfigAssets.Find();
            if (config == null || config.BuildEnvironment != PlaifulEnvironment.Prod) return;
            if (!ConfirmProd("Play mode")) EditorApplication.isPlaying = false;
        }
    }

    /// <summary>The build half of <see cref="ProdGuard"/>.</summary>
    internal sealed class ProdBuildGuard : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            var config = ConfigAssets.Find();
            if (config == null || config.BuildEnvironment != PlaifulEnvironment.Prod) return;
            if (Application.isBatchMode)
            {
                Debug.Log("[Plaiful] This build talks to prod (" + (config.ProductId ?? "no product") + ").");
                return;
            }

            if (!ProdGuard.ConfirmProd("This build")) throw new BuildFailedException("Build cancelled: the Plaiful config points at prod.");
        }
    }
}
