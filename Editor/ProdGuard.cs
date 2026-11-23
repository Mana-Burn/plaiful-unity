using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace PlaifulSdk.Editor
{
    /// <summary>What the prod guard does with a play session or a build.</summary>
    internal enum ProdDecision
    {
        /// <summary>Not prod: nothing to ask.</summary>
        Allow,

        /// <summary>Prod in the editor: ask the person.</summary>
        Ask,

        /// <summary>Prod in batch mode (CI) with the flag set: go ahead, and say so in the log.</summary>
        AllowFlagged,

        /// <summary>Prod in batch mode without the flag: stop.</summary>
        Refuse,
    }

    /// <summary>
    /// Asks before the editor plays, or builds, against prod. In batch mode (CI) there is nobody to ask, so a prod build
    /// or play session needs the flag: the <c>PLAIFUL_ALLOW_PROD=1</c> environment variable or the
    /// <c>-plaifulAllowProd</c> command-line argument. Without it the build fails.
    /// </summary>
    [InitializeOnLoad]
    internal static class ProdGuard
    {
        /// <summary>The environment variable that lets a batch-mode build or play session use prod.</summary>
        public const string AllowEnvironmentVariable = "PLAIFUL_ALLOW_PROD";

        /// <summary>The command-line argument that does the same.</summary>
        public const string AllowArgument = "-plaifulAllowProd";

        static ProdGuard()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        /// <summary>The message a refused batch-mode build or play session gives.</summary>
        public static string RefusalMessage(string product)
        {
            return "The Plaiful config points at prod (" + (product ?? "no product") + "). In batch mode a prod build needs " +
                   AllowEnvironmentVariable + "=1 or " + AllowArgument + "; or build another environment.";
        }

        /// <summary>The decision for one play session or build.</summary>
        public static ProdDecision Decide(PlaifulEnvironment env, bool batchMode, bool allowFlag)
        {
            if (env != PlaifulEnvironment.Prod) return ProdDecision.Allow;
            if (!batchMode) return ProdDecision.Ask;
            return allowFlag ? ProdDecision.AllowFlagged : ProdDecision.Refuse;
        }

        /// <summary>True when this editor process was started with the flag.</summary>
        public static bool AllowFlagSet => IsAllowFlag(System.Environment.GetEnvironmentVariable(AllowEnvironmentVariable), System.Environment.GetCommandLineArgs());

        /// <summary>True when the variable's value or the arguments say prod is allowed.</summary>
        public static bool IsAllowFlag(string variable, string[] args)
        {
            var v = (variable ?? string.Empty).Trim().ToLowerInvariant();
            if (v == "1" || v == "true" || v == "yes") return true;
            return args != null && args.Any(a => string.Equals(a, AllowArgument, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The environment a build for <paramref name="target"/> talks to: a <c>PLAIFUL_ENV_*</c> define in that target's
        /// Player Settings, else the config's choice. (The editor's own defines are the active target's, which may not be
        /// the one being built.)
        /// </summary>
        public static PlaifulEnvironment EnvironmentFor(PlaifulConfig config, BuildTarget target)
        {
            var group = BuildPipeline.GetBuildTargetGroup(target);
            var defines = string.Empty;
            try
            {
                if (group != BuildTargetGroup.Unknown) defines = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.FromBuildTargetGroup(group));
            }
            catch (ArgumentException)
            {
                // A group with no named target: only the config's choice applies.
            }

            return EnvironmentFromDefines(defines) ?? (config != null ? config.SelectedEnvironment : PlaifulEnvironment.Dev);
        }

        /// <summary>The environment a <c>;</c>-separated define list names, or null. Prod wins, as in <see cref="PlaifulConfig"/>.</summary>
        public static PlaifulEnvironment? EnvironmentFromDefines(string defines)
        {
            var set = (defines ?? string.Empty).Split(';', ',').Select(d => d.Trim()).ToList();
            if (set.Contains("PLAIFUL_ENV_PROD")) return PlaifulEnvironment.Prod;
            if (set.Contains("PLAIFUL_ENV_STAGING")) return PlaifulEnvironment.Staging;
            if (set.Contains("PLAIFUL_ENV_DEV")) return PlaifulEnvironment.Dev;
            return null;
        }

        /// <summary>True when the user agrees (or there's nothing to agree to).</summary>
        public static bool ConfirmProd(string action)
        {
            if (Application.isBatchMode) return AllowFlagSet;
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
            if (config == null) return;
            switch (Decide(config.BuildEnvironment, Application.isBatchMode, AllowFlagSet))
            {
                case ProdDecision.Ask:
                    if (!ConfirmProd("Play mode")) EditorApplication.isPlaying = false;
                    break;
                case ProdDecision.AllowFlagged:
                    Debug.Log("[Plaiful] Playing against prod (" + (config.ProductId ?? "no product") + "): " + AllowEnvironmentVariable + " is set.");
                    break;
                case ProdDecision.Refuse:
                    Debug.LogError("[Plaiful] " + RefusalMessage(config.ProductId));
                    EditorApplication.isPlaying = false;
                    break;
            }
        }
    }

    /// <summary>The build half of <see cref="ProdGuard"/>.</summary>
    internal sealed class ProdBuildGuard : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            var config = ConfigAssets.Find();
            if (config == null) return;
            var env = ProdGuard.EnvironmentFor(config, report.summary.platform);
            switch (ProdGuard.Decide(env, Application.isBatchMode, ProdGuard.AllowFlagSet))
            {
                case ProdDecision.Ask:
                    if (!ProdGuard.ConfirmProd("This build")) throw new BuildFailedException("Build cancelled: the Plaiful config points at prod.");
                    break;
                case ProdDecision.AllowFlagged:
                    Debug.Log("[Plaiful] This build talks to prod (" + (config.ProductId ?? "no product") + "): " + ProdGuard.AllowEnvironmentVariable + " is set.");
                    break;
                case ProdDecision.Refuse:
                    throw new BuildFailedException(ProdGuard.RefusalMessage(config.ProductId));
            }
        }
    }
}
