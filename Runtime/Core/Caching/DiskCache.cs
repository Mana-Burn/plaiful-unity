using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace PlaifulSdk
{
    /// <summary>One file held by a <see cref="DiskCache"/>.</summary>
    [Preserve]
    public sealed class DiskCacheEntry
    {
        /// <summary>Creates an empty entry (used by the index reader).</summary>
        [Preserve]
        public DiskCacheEntry()
        {
        }

        /// <summary>The URL the bytes came from (the cache key).</summary>
        [JsonProperty("url")] public string Url { get; set; }

        /// <summary>The file's name inside the cache folder.</summary>
        [JsonProperty("file")] public string FileName { get; set; }

        /// <summary>The size in bytes.</summary>
        [JsonProperty("size")] public long Size { get; set; }

        /// <summary>The server's <c>ETag</c> for these bytes, or null.</summary>
        [JsonProperty("etag")] public string ETag { get; set; }

        /// <summary>When the entry was last read or written (UTC); the least recent goes first when the cache is full.</summary>
        [JsonProperty("last_access")] public DateTime LastAccessUtc { get; set; }
    }

    /// <summary>
    /// A size-capped cache of downloaded files on disk, keyed by URL, remembering each file's <c>ETag</c> so it can
    /// be revalidated with <c>If-None-Match</c>. When it's full the least recently used files are removed.
    /// Safe to use from several threads.
    /// </summary>
    public sealed class DiskCache
    {
        /// <summary>The default size cap: 512 MB.</summary>
        public const long DefaultMaxBytes = 512L * 1024 * 1024;

        /// <summary>The default cap on the number of files.</summary>
        public const int DefaultMaxEntries = 4000;

        private const string IndexFileName = "index.json";
        private readonly object _gate = new object();
        private readonly Dictionary<string, DiskCacheEntry> _entries = new Dictionary<string, DiskCacheEntry>(StringComparer.Ordinal);
        private readonly Func<DateTime> _clock;
        private bool _dirty;
        private long _totalBytes;

        /// <summary>Opens (or creates) a cache in <paramref name="directory"/>.</summary>
        /// <param name="directory">The folder for the files and the index.</param>
        /// <param name="maxBytes">The most bytes kept.</param>
        /// <param name="maxEntries">The most files kept.</param>
        /// <param name="clock">The UTC clock (for tests).</param>
        public DiskCache(string directory, long maxBytes = DefaultMaxBytes, int maxEntries = DefaultMaxEntries, Func<DateTime> clock = null)
        {
            if (string.IsNullOrEmpty(directory)) throw new ArgumentNullException(nameof(directory));
            Directory = directory;
            MaxBytes = Math.Max(1, maxBytes);
            MaxEntries = Math.Max(1, maxEntries);
            _clock = clock ?? (() => DateTime.UtcNow);
            Load();
        }

        /// <summary>The cache folder.</summary>
        public string Directory { get; }

        /// <summary>The most bytes kept.</summary>
        public long MaxBytes { get; }

        /// <summary>The most files kept.</summary>
        public int MaxEntries { get; }

        /// <summary>The bytes held now.</summary>
        public long TotalBytes
        {
            get { lock (_gate) return _totalBytes; }
        }

        /// <summary>The number of files held now.</summary>
        public int Count
        {
            get { lock (_gate) return _entries.Count; }
        }

        /// <summary>The entry for <paramref name="url"/>, without reading its bytes.</summary>
        public bool TryGetEntry(string url, out DiskCacheEntry entry)
        {
            lock (_gate)
            {
                if (url != null && _entries.TryGetValue(url, out var e))
                {
                    entry = Copy(e);
                    return true;
                }
            }

            entry = null;
            return false;
        }

        /// <summary>The cached bytes for <paramref name="url"/>, or null. A missing or unreadable file drops its entry.</summary>
        public byte[] Read(string url)
        {
            if (url == null) return null;
            string path;
            lock (_gate)
            {
                if (!_entries.TryGetValue(url, out var e)) return null;
                path = Path.Combine(Directory, e.FileName);
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Remove(url);
                return null;
            }

            Touch(url);
            return bytes;
        }

        /// <summary>Stores <paramref name="bytes"/> for <paramref name="url"/>, removing older files to stay under the caps.</summary>
        /// <returns>False when the file is larger than the whole cache, or couldn't be written.</returns>
        public bool Write(string url, byte[] bytes, string etag = null)
        {
            if (url == null) throw new ArgumentNullException(nameof(url));
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            if (bytes.LongLength > MaxBytes) return false;

            var fileName = FileNameFor(url);
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                var temp = Path.Combine(Directory, fileName + ".tmp");
                File.WriteAllBytes(temp, bytes);
                var target = Path.Combine(Directory, fileName);
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                PlaifulLog.Warning("Couldn't write the asset cache (" + e.Message + ").");
                return false;
            }

            lock (_gate)
            {
                if (_entries.TryGetValue(url, out var old)) _totalBytes -= old.Size;
                _entries[url] = new DiskCacheEntry
                {
                    Url = url,
                    FileName = fileName,
                    Size = bytes.LongLength,
                    ETag = string.IsNullOrEmpty(etag) ? null : etag,
                    LastAccessUtc = _clock(),
                };
                _totalBytes += bytes.LongLength;
                EvictLocked(url);
                SaveLocked();
            }

            return true;
        }

        /// <summary>Marks <paramref name="url"/> as just used, and updates its ETag when one is given.</summary>
        public void Touch(string url, string etag = null)
        {
            lock (_gate)
            {
                if (url == null || !_entries.TryGetValue(url, out var e)) return;
                e.LastAccessUtc = _clock();
                if (!string.IsNullOrEmpty(etag)) e.ETag = etag;
                _dirty = true;
            }
        }

        /// <summary>Removes one URL's file.</summary>
        public bool Remove(string url)
        {
            lock (_gate)
            {
                if (url == null || !_entries.TryGetValue(url, out var e)) return false;
                RemoveLocked(e);
                SaveLocked();
                return true;
            }
        }

        /// <summary>Removes every file.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                foreach (var e in _entries.Values.ToList()) RemoveLocked(e);
                SaveLocked();
            }
        }

        /// <summary>Writes pending changes (recent reads) to the index.</summary>
        public void Flush()
        {
            lock (_gate)
            {
                if (_dirty) SaveLocked();
            }
        }

        private void EvictLocked(string keep)
        {
            while (_totalBytes > MaxBytes || _entries.Count > MaxEntries)
            {
                DiskCacheEntry oldest = null;
                foreach (var e in _entries.Values)
                {
                    if (e.Url == keep) continue;
                    if (oldest == null || e.LastAccessUtc < oldest.LastAccessUtc) oldest = e;
                }

                if (oldest == null) break;
                RemoveLocked(oldest);
            }
        }

        private void RemoveLocked(DiskCacheEntry e)
        {
            _entries.Remove(e.Url);
            _totalBytes -= e.Size;
            _dirty = true;
            try
            {
                var path = Path.Combine(Directory, e.FileName);
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // The index no longer points at it; an orphan file is harmless.
            }
        }

        private void Load()
        {
            var indexPath = Path.Combine(Directory, IndexFileName);
            try
            {
                if (!File.Exists(indexPath)) return;
                var list = JsonConvert.DeserializeObject<List<DiskCacheEntry>>(File.ReadAllText(indexPath, Encoding.UTF8));
                if (list == null) return;
                foreach (var e in list)
                {
                    if (e == null || e.Url == null || e.FileName == null) continue;
                    if (!File.Exists(Path.Combine(Directory, e.FileName))) continue;
                    _entries[e.Url] = e;
                    _totalBytes += e.Size;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException)
            {
                PlaifulLog.Warning("The asset cache index couldn't be read; starting empty (" + e.Message + ").");
                _entries.Clear();
                _totalBytes = 0;
            }
        }

        private void SaveLocked()
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                var json = JsonConvert.SerializeObject(_entries.Values.ToList(), Formatting.None);
                var indexPath = Path.Combine(Directory, IndexFileName);
                var temp = indexPath + ".tmp";
                File.WriteAllText(temp, json, Encoding.UTF8);
                if (File.Exists(indexPath)) File.Delete(indexPath);
                File.Move(temp, indexPath);
                _dirty = false;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                PlaifulLog.Warning("Couldn't save the asset cache index (" + e.Message + ").");
            }
        }

        private static string FileNameFor(string url)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(url));
                var sb = new StringBuilder(hash.Length * 2 + 4);
                foreach (var b in hash) sb.Append(b.ToString("x2"));
                return sb.Append(".bin").ToString();
            }
        }

        private static DiskCacheEntry Copy(DiskCacheEntry e)
        {
            return new DiskCacheEntry { Url = e.Url, FileName = e.FileName, Size = e.Size, ETag = e.ETag, LastAccessUtc = e.LastAccessUtc };
        }
    }
}
