using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    /// <summary>Ported from plaiful-kit packages/client/src/assets.test.ts, updated to game-client-asset-contract.md.</summary>
    public class AssetUrlsTests
    {
        private const string Cdn = "https://d34xe0slqdfivj.cloudfront.net";

        [Fact]
        public void Builds_the_uuid_folder_url_and_its_variants()
        {
            Assert.Equal(Cdn + "/abc-123/abc-123.png", AssetUrls.Build(Cdn + "/", "abc-123"));
            Assert.Equal(Cdn + "/abc-123/abc-123_depth.jpg", AssetUrls.Build(Cdn, "abc-123", "jpg", "depth"));
            Assert.Equal(Cdn + "/abc-123/abc-123.webp", AssetUrls.Build(Cdn, "abc-123", ".WEBP"));
            Assert.Equal(Cdn + "/abc-123/abc-123_injured.png", AssetUrls.Build(Cdn, "abc-123", "png", "injured"));
            Assert.Equal(Cdn + "/abc-123/abc-123.png", AssetUrls.Build(Cdn, "abc-123", "png", "image"));
        }

        [Fact]
        public void Never_points_at_another_host_or_path()
        {
            Assert.Null(AssetUrls.Build(Cdn, "../evil"));
            Assert.Null(AssetUrls.Build(Cdn, "a/b"));
            Assert.Null(AssetUrls.Build(Cdn, ".."));
            Assert.Null(AssetUrls.Build(Cdn, "x", "png?v=1"));
            Assert.Null(AssetUrls.Build(Cdn, "x", "png", "../y"));
            Assert.Null(AssetUrls.Build(null, "abc"));
            Assert.Null(AssetUrls.Build("(pending)", "abc"));
        }

        [Fact]
        public void Candidates_try_png_jpg_webp_and_a_known_extension_first()
        {
            Assert.Equal(new[] { Cdn + "/u/u.png", Cdn + "/u/u.jpg", Cdn + "/u/u.webp" }, AssetUrls.Candidates(Cdn, "u"));
            Assert.Equal(new[] { Cdn + "/u/u_depth.webp", Cdn + "/u/u_depth.png", Cdn + "/u/u_depth.jpg" }, AssetUrls.Candidates(Cdn, "u", "depth", "webp"));
            Assert.Equal(new[] { Cdn + "/u/u_normal.png" }, AssetUrls.Candidates(Cdn, "u", "normal"));
        }

        [Fact]
        public void Record_candidates_carry_the_content_hash_and_ignore_img_url()
        {
            var record = JObject.Parse("{\"uuid\":\"u\",\"image_hash\":\"abc\",\"depth_hash\":\"d1\",\"img_url\":\"https://private.s3.amazonaws.com/u.png\"}");
            var urls = AssetUrls.Candidates(Cdn, record);
            Assert.Equal(Cdn + "/u/u.png?v=abc", urls[0]);
            Assert.All(urls, u => Assert.StartsWith(Cdn + "/", u));
            Assert.Equal(Cdn + "/u/u_depth.png?v=d1", AssetUrls.Candidates(Cdn, record, "depth")[0]);
        }

        [Fact]
        public void A_record_has_its_image_when_it_has_image_hash_or_a_legacy_success()
        {
            Assert.True(AssetUrls.HasFile(JObject.Parse("{\"uuid\":\"u\",\"image_hash\":\"h\",\"render_status\":\"failed\"}")));
            Assert.True(AssetUrls.HasFile(JObject.Parse("{\"uuid\":\"u\",\"render_status\":\"success\"}")));
            Assert.False(AssetUrls.HasFile(JObject.Parse("{\"uuid\":\"u\",\"render_status\":\"pending\"}")));
            Assert.False(AssetUrls.HasFile(JObject.Parse("{\"uuid\":\"u\",\"image_hash\":\"\"}")));
            Assert.False(AssetUrls.HasFile(null));
        }

        [Fact]
        public void Reads_a_record_serialised_from_a_game_class()
        {
            var record = JObject.FromObject(new { Uuid = "u", Image_Hash = "h" });
            Assert.Equal("u", AssetUrls.UuidOf(record));
            Assert.True(AssetUrls.HasFile(record));
            Assert.Equal(Cdn + "/u/u.png?v=h", AssetUrls.Candidates(Cdn, record)[0]);
        }

        [Fact]
        public void A_variant_exists_when_it_has_a_hash_or_a_presence_flag()
        {
            var r = JObject.Parse("{\"uuid\":\"u\",\"normal_url\":\"https://private/x\",\"injured_hash\":\"h\"}");
            Assert.True(AssetUrls.HasFile(r, "normal"));
            Assert.True(AssetUrls.HasFile(r, "injured"));
            Assert.False(AssetUrls.HasFile(r, "depth"));
        }
    }
}
