using System.IO;
using UnityEditor;
using UnityEngine;

namespace PlaifulSdk.Editor
{
    /// <summary>Finds, creates and writes the project's <see cref="PlaifulConfig"/> asset.</summary>
    internal static class ConfigAssets
    {
        /// <summary>The project's config: the one <c>Plaiful.StartAsync</c> will load if there is one, else any.</summary>
        public static PlaifulConfig Find()
        {
            PlaifulConfig any = null;
            foreach (var guid in AssetDatabase.FindAssets("t:" + nameof(PlaifulConfig)))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadAssetAtPath<PlaifulConfig>(path);
                if (asset == null) continue;
                if (IsLoadable(path)) return asset;
                any = any != null ? any : asset;
            }

            return any;
        }

        /// <summary>True when the asset sits where <see cref="PlaifulConfig.Load"/> finds it.</summary>
        public static bool IsLoadable(string assetPath)
        {
            return assetPath != null
                && assetPath.Replace('\\', '/').Contains("/Resources/")
                && Path.GetFileNameWithoutExtension(assetPath) == PlaifulConfig.ResourceName;
        }

        /// <summary>The project's config, creating it at <see cref="PlaifulConfig.DefaultAssetPath"/> when there is none.</summary>
        public static PlaifulConfig FindOrCreate()
        {
            var found = Find();
            if (found != null) return found;
            var dir = Path.GetDirectoryName(PlaifulConfig.DefaultAssetPath)?.Replace('\\', '/');
            EnsureFolder(dir);
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            AssetDatabase.CreateAsset(config, PlaifulConfig.DefaultAssetPath);
            AssetDatabase.SaveAssets();
            return config;
        }

        /// <summary>
        /// Writes one environment's values. An analytics ingest key the new values lack (the public client
        /// configuration never carries one) is kept from the asset.
        /// </summary>
        public static void Write(PlaifulConfig config, PlaifulEnvironment env, EnvironmentConfig values)
        {
            var current = config.Get(env);
            var next = values.Normalized();
            if (next.analyticsIngestKey == null) next.analyticsIngestKey = ConfigValues.Clean(current.analyticsIngestKey);
            Undo.RecordObject(config, "Write Plaiful config");
            config.Set(env, next);
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
        }

        /// <summary>Empties every environment (keys included) for another product.</summary>
        public static void Reset(PlaifulConfig config, string product)
        {
            Undo.RecordObject(config, "Reset Plaiful config");
            foreach (var env in PlaifulEnvironments.All) config.Set(env, new EnvironmentConfig { productId = product });
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
        }

        /// <summary>Sets the build environment.</summary>
        public static void SetEnvironment(PlaifulConfig config, PlaifulEnvironment env)
        {
            Undo.RecordObject(config, "Change Plaiful environment");
            config.SelectedEnvironment = env;
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
        }

        private static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder) || AssetDatabase.IsValidFolder(folder)) return;
            var parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
