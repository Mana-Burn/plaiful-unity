using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace PlaifulSdk.Editor
{
    /// <summary>
    /// Makes a player build carry only the environment it's built for: before the build, the config's other
    /// environments (their URLs and ingest keys) are emptied; after it, the asset is restored. A backup in
    /// <c>Library/PlaifulSdk</c> restores the asset even when a build fails or the editor closes mid-build.
    /// </summary>
    internal sealed class BuildConfigStep : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        internal const string BackupFolder = "Library/PlaifulSdk";
        internal static readonly string BackupPath = BackupFolder + "/PlaifulConfig.prebuild.json";

        // After ProdBuildGuard (0), so a cancelled prod build never touches the asset.
        public int callbackOrder => 10;

        public void OnPreprocessBuild(BuildReport report)
        {
            RestoreIfBackedUp();
            var config = ConfigAssets.Find();
            if (config == null) return;
            // The environment of the target being built (its Player Settings defines), which may not be the editor's.
            var env = ProdGuard.EnvironmentFor(config, report.summary.platform);
            Strip(config, env);
            Debug.Log("[Plaiful] This build carries only the " + env.ToId() + " settings of " + (config.ProductId ?? "the config") + "; the asset is restored after the build.");
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            RestoreIfBackedUp();
        }

        /// <summary>Backs the asset up, then empties every environment but <paramref name="keep"/> and saves it.</summary>
        internal static void Strip(PlaifulConfig config, PlaifulEnvironment keep)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));
            var path = AssetDatabase.GetAssetPath(config);
            Directory.CreateDirectory(BackupFolder);
            var backup = new Backup { assetPath = path, json = EditorJsonUtility.ToJson(config) };
            File.WriteAllText(BackupPath, JsonUtility.ToJson(backup));
            foreach (var env in PlaifulEnvironments.All)
            {
                if (env != keep) config.Set(env, new EnvironmentConfig { productId = config.Get(env).productId, firebase = new FirebaseWebConfig() });
            }

            config.SelectedEnvironment = keep;
            Save(config);
        }

        /// <summary>Puts the asset back from the backup, if there is one. True when it did.</summary>
        internal static bool RestoreIfBackedUp()
        {
            if (!File.Exists(BackupPath)) return false;
            Backup backup;
            try
            {
                backup = JsonUtility.FromJson<Backup>(File.ReadAllText(BackupPath));
            }
            catch (Exception e) when (e is IOException || e is ArgumentException)
            {
                Debug.LogError("[Plaiful] Couldn't read the config backup at " + BackupPath + ": " + e.Message + ". Write the config again from Window > Plaiful.");
                return false;
            }

            var config = backup != null && !string.IsNullOrEmpty(backup.assetPath) ? AssetDatabase.LoadAssetAtPath<PlaifulConfig>(backup.assetPath) : null;
            if (config == null)
            {
                Debug.LogWarning("[Plaiful] The config the build backed up (" + backup?.assetPath + ") is gone; the backup stays at " + BackupPath + ".");
                return false;
            }

            EditorJsonUtility.FromJsonOverwrite(backup.json, config);
            Save(config);
            File.Delete(BackupPath);
            return true;
        }

        private static void Save(PlaifulConfig config)
        {
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
        }

        [InitializeOnLoadMethod]
        private static void RestoreAfterAFailedBuild()
        {
            // A failed or interrupted build skips OnPostprocessBuild; put the asset back once the editor is idle.
            EditorApplication.delayCall += () =>
            {
                if (!BuildPipeline.isBuildingPlayer && File.Exists(BackupPath) && RestoreIfBackedUp())
                {
                    Debug.Log("[Plaiful] Restored the config after a build that didn't finish.");
                }
            };
        }

        [Serializable]
        private sealed class Backup
        {
            public string assetPath;
            public string json;
        }
    }
}
