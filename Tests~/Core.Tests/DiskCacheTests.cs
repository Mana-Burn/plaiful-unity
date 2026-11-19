using System;
using System.IO;
using Xunit;

namespace PlaifulSdk.Tests
{
    public sealed class DiskCacheTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "plaiful-cache-tests-" + Guid.NewGuid().ToString("N"));
        private DateTime _now = new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc);

        public void Dispose()
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        private DiskCache Open(long maxBytes = 1000, int maxEntries = 10)
        {
            return new DiskCache(_dir, maxBytes, maxEntries, () => _now);
        }

        [Fact]
        public void Stores_bytes_and_etags_and_survives_reopening()
        {
            var cache = Open();
            Assert.True(cache.Write("https://cdn/a.png", new byte[] { 1, 2, 3 }, "\"e1\""));
            Assert.Equal(new byte[] { 1, 2, 3 }, cache.Read("https://cdn/a.png"));
            Assert.True(cache.TryGetEntry("https://cdn/a.png", out var e));
            Assert.Equal("\"e1\"", e.ETag);

            var reopened = Open();
            Assert.Equal(1, reopened.Count);
            Assert.Equal(3, reopened.TotalBytes);
            Assert.Equal(new byte[] { 1, 2, 3 }, reopened.Read("https://cdn/a.png"));
        }

        [Fact]
        public void Removes_the_least_recently_used_files_to_stay_under_the_size_cap()
        {
            var cache = Open(maxBytes: 10);
            cache.Write("a", new byte[4]);
            _now = _now.AddMinutes(1);
            cache.Write("b", new byte[4]);
            _now = _now.AddMinutes(1);
            cache.Read("a");
            _now = _now.AddMinutes(1);
            cache.Write("c", new byte[4]);
            Assert.True(cache.TryGetEntry("a", out _));
            Assert.False(cache.TryGetEntry("b", out _));
            Assert.True(cache.TryGetEntry("c", out _));
            Assert.Equal(8, cache.TotalBytes);
        }

        [Fact]
        public void Caps_the_number_of_files_and_refuses_a_file_larger_than_the_cache()
        {
            var cache = Open(maxBytes: 100, maxEntries: 2);
            cache.Write("a", new byte[1]);
            _now = _now.AddSeconds(1);
            cache.Write("b", new byte[1]);
            _now = _now.AddSeconds(1);
            cache.Write("c", new byte[1]);
            Assert.Equal(2, cache.Count);
            Assert.False(cache.TryGetEntry("a", out _));
            Assert.False(cache.Write("huge", new byte[101]));
        }

        [Fact]
        public void A_missing_file_drops_its_entry()
        {
            var cache = Open();
            cache.Write("a", new byte[] { 9 });
            foreach (var f in Directory.GetFiles(_dir, "*.bin")) File.Delete(f);
            Assert.Null(cache.Read("a"));
            Assert.Equal(0, cache.Count);
            Assert.Null(Open().Read("a"));
        }

        [Fact]
        public void Touch_updates_the_etag_and_a_corrupt_index_starts_empty()
        {
            var cache = Open();
            cache.Write("a", new byte[] { 1 }, "\"old\"");
            cache.Touch("a", "\"new\"");
            cache.Flush();
            Assert.True(Open().TryGetEntry("a", out var e));
            Assert.Equal("\"new\"", e.ETag);

            File.WriteAllText(Path.Combine(_dir, "index.json"), "{ not json");
            Assert.Equal(0, Open().Count);
        }

        [Fact]
        public void Clear_removes_everything()
        {
            var cache = Open();
            cache.Write("a", new byte[] { 1 });
            cache.Write("b", new byte[] { 2 });
            cache.Clear();
            Assert.Equal(0, cache.Count);
            Assert.Empty(Directory.GetFiles(_dir, "*.bin"));
        }
    }
}
