using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The asset URL rule. A record's files live on the product's CDN under its uuid:
    /// <c>{assetCdnUrl}/{uuid}/{uuid}.{ext}</c> for the image and <c>{assetCdnUrl}/{uuid}/{uuid}_{variant}.{ext}</c>
    /// for a variant (<c>depth</c>, a PBR map, a style step's output). The extension follows the art style, so an
    /// unknown one is tried as <c>png</c>, then <c>jpg</c>, then <c>webp</c>. A record's own <c>img_url</c> and other
    /// storage addresses are private and never used.
    /// </summary>
    public static class AssetUrls
    {
        /// <summary>The order extensions are tried in when the style's format isn't known.</summary>
        public static readonly IReadOnlyList<string> DefaultExtensions = new[] { "png", "jpg", "webp" };

        /// <summary>The PBR maps a style can ask for; these are always <c>.png</c>.</summary>
        public static readonly IReadOnlyList<string> PbrMaps = new[] { "normal", "height", "roughness", "metalness", "basecolor" };

        private static readonly Regex SafeUuid = new Regex("^[A-Za-z0-9._~-]+$", RegexOptions.CultureInvariant);
        private static readonly Regex SafeExtension = new Regex("^[a-z0-9]+$", RegexOptions.CultureInvariant);
        private static readonly Regex SafeVariant = new Regex("^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant);

        /// <summary>
        /// Builds <c>{cdn}/{uuid}/{uuid}[_{variant}].{ext}</c>. Null when the CDN or uuid is missing, or when the uuid,
        /// extension or variant isn't a single safe path segment (so the URL can only point at the configured CDN).
        /// </summary>
        /// <param name="cdnBase">The product's <c>assetCdnUrl</c> for the current environment.</param>
        /// <param name="uuid">The record's uuid.</param>
        /// <param name="extension">The file extension, with or without a dot.</param>
        /// <param name="variant">Null or <c>image</c> for the image; otherwise the variant's name (<c>depth</c>, <c>normal</c>, ...).</param>
        public static string Build(string cdnBase, string uuid, string extension = "png", string variant = null)
        {
            var cdn = ConfigValues.CleanUrl(cdnBase);
            if (cdn == null || !IsSafeUuid(uuid)) return null;
            var ext = (extension ?? string.Empty).TrimStart('.').ToLowerInvariant();
            if (!SafeExtension.IsMatch(ext)) return null;
            var suffix = string.Empty;
            if (!IsImageVariant(variant))
            {
                if (!SafeVariant.IsMatch(variant)) return null;
                suffix = "_" + variant;
            }

            return cdn + "/" + uuid + "/" + uuid + suffix + "." + ext;
        }

        /// <summary>
        /// The URLs to try for a file, in order: <paramref name="knownExtension"/> first when given, then the rest of
        /// <see cref="DefaultExtensions"/> (PBR maps: <c>png</c> only). With a <paramref name="version"/> (the file's
        /// content hash) each URL carries <c>?v={version}</c>, so a changed file gets a new URL.
        /// </summary>
        public static IReadOnlyList<string> Candidates(string cdnBase, string uuid, string variant = null, string knownExtension = null, string version = null)
        {
            var order = new List<string>();
            if (!string.IsNullOrEmpty(knownExtension)) order.Add(knownExtension.TrimStart('.').ToLowerInvariant());
            var defaults = IsPbrMap(variant) ? new[] { "png" } : (IEnumerable<string>)DefaultExtensions;
            foreach (var e in defaults)
            {
                if (!order.Contains(e)) order.Add(e);
            }

            var query = string.IsNullOrEmpty(version) ? string.Empty : "?v=" + Uri.EscapeDataString(version);
            var urls = new List<string>(order.Count);
            foreach (var ext in order)
            {
                var url = Build(cdnBase, uuid, ext, variant);
                if (url != null) urls.Add(url + query);
            }

            return urls;
        }

        /// <summary>The candidate URLs for one of a record's files, versioned by its content hash when the record has one.</summary>
        public static IReadOnlyList<string> Candidates(string cdnBase, JObject record, string variant = null, string knownExtension = null)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            return Candidates(cdnBase, UuidOf(record), variant, knownExtension, HashOf(record, variant));
        }

        /// <summary>
        /// True when the record says the file exists. The image: <c>image_hash</c> is set (records rendered before
        /// 2026-10-17 carry no hash: then <c>render_status == "success"</c>). A variant: <c>{variant}_hash</c> is set,
        /// or its presence flag <c>{variant}_url</c>.
        /// </summary>
        public static bool HasFile(JObject record, string variant = null)
        {
            if (record == null) return false;
            if (IsImageVariant(variant))
            {
                if (HashOf(record, null) != null) return true;
                return string.Equals(Str(Field(record, "render_status")), "success", StringComparison.OrdinalIgnoreCase);
            }

            return HashOf(record, variant) != null || Str(Field(record, variant + "_url")) != null;
        }

        /// <summary>The content hash of one of a record's files (<c>image_hash</c>, <c>{variant}_hash</c>), or null.</summary>
        public static string HashOf(JObject record, string variant = null)
        {
            if (record == null) return null;
            return Str(Field(record, IsImageVariant(variant) ? "image_hash" : variant + "_hash"));
        }

        /// <summary>The record's uuid, or null.</summary>
        public static string UuidOf(JObject record)
        {
            return record == null ? null : Str(Field(record, "uuid"));
        }

        /// <summary>True for a uuid that is one safe path segment.</summary>
        public static bool IsSafeUuid(string uuid)
        {
            return !string.IsNullOrEmpty(uuid) && uuid != "." && uuid != ".." && SafeUuid.IsMatch(uuid);
        }

        private static bool IsImageVariant(string variant)
        {
            return string.IsNullOrEmpty(variant) || string.Equals(variant, "image", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPbrMap(string variant)
        {
            if (string.IsNullOrEmpty(variant)) return false;
            foreach (var m in PbrMaps)
            {
                if (string.Equals(m, variant, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        // The exact name first, then any case, so a record serialised from a game's own class ("Uuid") is read too.
        private static JToken Field(JObject record, string name)
        {
            return record.GetValue(name, StringComparison.OrdinalIgnoreCase);
        }

        private static string Str(JToken token)
        {
            if (token == null || token.Type != JTokenType.String) return null;
            var s = ((string)token).Trim();
            return s.Length == 0 ? null : s;
        }
    }
}
