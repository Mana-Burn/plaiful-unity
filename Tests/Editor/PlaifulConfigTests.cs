using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace PlaifulSdk.Tests
{
    public class PlaifulConfigTests
    {
        private const string Folder = "Assets/PlaifulSdkTestTemp";
        private const string ResourcesFolder = Folder + "/Resources";
        private const string ResourceName = "PlaifulConfigEditModeTest";

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void Holds_each_environment_and_picks_the_selected_one()
        {
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Dev, new EnvironmentConfig { productId = "game", apiBaseUrl = "https://dev.example.com" });
            config.Set(PlaifulEnvironment.Prod, new EnvironmentConfig { productId = "game", apiBaseUrl = "https://prod.example.com" });
            Assert.AreEqual(PlaifulEnvironment.Dev, config.SelectedEnvironment);
            Assert.AreEqual("https://dev.example.com", config.Get(config.BuildEnvironment).apiBaseUrl);
            config.SelectedEnvironment = PlaifulEnvironment.Prod;
            Assert.AreEqual(PlaifulEnvironment.Prod, config.BuildEnvironment);
            Assert.AreEqual("game", config.ProductId);
            Assert.IsNotNull(config.Get(PlaifulEnvironment.Staging));
            Object.DestroyImmediate(config);
        }

        [Test]
        public void Loads_from_a_resources_folder_with_its_values()
        {
            AssetDatabase.CreateFolder("Assets", "PlaifulSdkTestTemp");
            AssetDatabase.CreateFolder(Folder, "Resources");
            var config = ScriptableObject.CreateInstance<PlaifulConfig>();
            config.Set(PlaifulEnvironment.Staging, new EnvironmentConfig
            {
                productId = "game",
                apiBaseUrl = "https://staging.example.com",
                assetCdnUrl = "https://cdn.example.net",
                firebase = new FirebaseWebConfig { projectId = "game-fb", webApiKey = "AIza-test", authDomain = "game-fb.firebaseapp.com" },
            });
            config.SelectedEnvironment = PlaifulEnvironment.Staging;
            AssetDatabase.CreateAsset(config, ResourcesFolder + "/" + ResourceName + ".asset");
            AssetDatabase.SaveAssets();
            Resources.UnloadAsset(config);

            var loaded = PlaifulConfig.Load(ResourceName);
            Assert.IsNotNull(loaded);
            Assert.AreEqual(PlaifulEnvironment.Staging, loaded.BuildEnvironment);
            var staging = loaded.Get(PlaifulEnvironment.Staging);
            Assert.AreEqual("game-fb", staging.firebase.projectId);
            Assert.IsTrue(staging.IsComplete());
            Assert.IsNull(PlaifulConfig.Load("NoSuchPlaifulConfig"));
        }
    }
}
