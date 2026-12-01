using Xunit;

namespace PlaifulSdk.Tests
{
    /// <summary>
    /// The game's Android and iOS apps in its Firebase project (PLAI-246): registered at product setup, handed to the SDK in
    /// the client config as <c>firebase.apps</c> (the plaiful-config.json <c>plaiful init</c> writes, or the CDN copy).
    /// </summary>
    public class FirebaseAppsConfigTests
    {
        private const string File = @"{
  ""format"": ""plaiful-client-config/1"",
  ""product"": ""siege"",
  ""environments"": {
    ""dev"": {
      ""productId"": ""siege"", ""environment"": ""dev"",
      ""apiBaseUrl"": ""https://abc.execute-api.us-west-1.amazonaws.com"", ""assetCdnUrl"": ""https://d1.cloudfront.net"",
      ""firebase"": {
        ""projectId"": ""siege-fb"", ""webApiKey"": ""AIzaWeb"", ""authDomain"": ""siege-fb.firebaseapp.com"",
        ""apps"": {
          ""android"": { ""appId"": ""1:9:android:a"", ""packageName"": ""com.siege.game"", ""apiKey"": ""AIzaAndroid"" },
          ""ios"": { ""appId"": ""1:9:ios:b"", ""bundleId"": ""com.siege.game"", ""apiKey"": null }
        }
      }
    }
  }
}";

        [Fact]
        public void The_config_file_carries_the_registered_apps()
        {
            var file = ClientConfigParser.ParseConfigFile(File);
            Assert.True(file.Ok, file.Problem);
            var fb = file.Config.Resolve(PlaifulEnvironment.Dev).firebase;
            Assert.True(fb.android.IsRegistered);
            Assert.Equal("1:9:android:a", fb.android.appId);
            Assert.Equal("com.siege.game", fb.android.bundleId);
            Assert.Equal("AIzaAndroid", fb.android.apiKey);
            Assert.Equal("1:9:ios:b", fb.ios.appId);
            Assert.Equal("com.siege.game", fb.ios.bundleId);
            Assert.Null(fb.ios.apiKey);
        }

        [Fact]
        public void Copies_keep_the_apps_and_a_config_without_them_has_none_registered()
        {
            var fb = ClientConfigParser.ParseConfigFile(File).Config.Resolve(PlaifulEnvironment.Dev).firebase;
            var env = new EnvironmentConfig { productId = "siege", firebase = fb };
            Assert.Equal("1:9:ios:b", env.Clone().firebase.ios.appId);
            Assert.Equal("1:9:android:a", env.Normalized().firebase.android.appId);
            fb.ios.appId = " (pending) ";
            Assert.False(env.Normalized().firebase.ios.IsRegistered);

            var plain = ClientConfigParser.ParseJson("{\"productId\":\"x\",\"apiBaseUrl\":\"https://a\",\"firebase\":{\"projectId\":\"p\",\"webApiKey\":\"k\"}}", PlaifulEnvironment.Dev)
                .Resolve(PlaifulEnvironment.Dev).firebase;
            Assert.False(plain.android.IsRegistered);
            Assert.False(plain.ios.IsRegistered);
        }
    }
}
