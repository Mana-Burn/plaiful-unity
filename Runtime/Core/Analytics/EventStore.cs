using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>What the analytics queue keeps between runs: the unsent events and the retry gate.</summary>
    public sealed class EventQueueSnapshot
    {
        /// <summary>The environment and URL the events belong to; a queue is never replayed into another.</summary>
        public string Scope { get; set; }

        /// <summary>The unsent events, oldest first.</summary>
        public List<JObject> Events { get; set; } = new List<JObject>();

        /// <summary>No request before this time (Unix milliseconds); 0 for none.</summary>
        public long RetryUntilMs { get; set; }

        /// <summary>The current backoff ceiling, in milliseconds.</summary>
        public long BackoffMs { get; set; }
    }

    /// <summary>Keeps the analytics queue. Called from the queue's worker, one call at a time.</summary>
    public interface IEventStore
    {
        /// <summary>The saved queue, or null when there is none (or it can't be read).</summary>
        EventQueueSnapshot Load();

        /// <summary>Replaces the saved queue.</summary>
        void Save(EventQueueSnapshot snapshot);
    }

    /// <summary>A queue that lasts only as long as the process.</summary>
    public sealed class MemoryEventStore : IEventStore
    {
        private string _json;

        /// <summary>How many times the queue was saved.</summary>
        public int Saves { get; private set; }

        /// <inheritdoc />
        public EventQueueSnapshot Load()
        {
            return _json == null ? null : FileEventStore.Parse(_json);
        }

        /// <inheritdoc />
        public void Save(EventQueueSnapshot snapshot)
        {
            _json = FileEventStore.Serialize(snapshot);
            Saves++;
        }
    }

    /// <summary>
    /// The queue as one JSON file (an atomic snapshot: written to a temporary file, then swapped in). Give each
    /// environment, product and URL its own file; only one queue may own a file.
    /// </summary>
    public sealed class FileEventStore : IEventStore
    {
        /// <summary>A file larger than this is ignored (the queue's own cap is far smaller).</summary>
        public const long MaxFileBytes = 40L * 1024 * 1024;

        /// <summary>Creates a store at <paramref name="path"/>.</summary>
        public FileEventStore(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            Path = path;
        }

        /// <summary>The queue file.</summary>
        public string Path { get; }

        /// <inheritdoc />
        public EventQueueSnapshot Load()
        {
            if (!File.Exists(Path)) return null;
            if (new FileInfo(Path).Length > MaxFileBytes)
            {
                PlaifulLog.Warning("The analytics queue file is too large and was set aside: " + Path);
                TryMoveAside();
                return null;
            }

            var parsed = Parse(File.ReadAllText(Path, Encoding.UTF8));
            if (parsed == null)
            {
                PlaifulLog.Warning("The analytics queue file couldn't be read and was set aside: " + Path);
                TryMoveAside();
            }

            return parsed;
        }

        /// <inheritdoc />
        public void Save(EventQueueSnapshot snapshot)
        {
            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, Serialize(snapshot), new UTF8Encoding(false));
            if (!File.Exists(Path))
            {
                File.Move(temp, Path);
                return;
            }

            try
            {
                File.Replace(temp, Path, null);
            }
            catch (Exception e) when (e is PlatformNotSupportedException || e is IOException || e is UnauthorizedAccessException)
            {
                File.Delete(Path);
                File.Move(temp, Path);
            }
        }

        /// <summary>The file's JSON for a snapshot.</summary>
        public static string Serialize(EventQueueSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var events = new JArray();
            foreach (var e in snapshot.Events) events.Add(e);
            return new JObject
            {
                ["v"] = 1,
                ["scope"] = snapshot.Scope,
                ["retry_until_ms"] = snapshot.RetryUntilMs,
                ["backoff_ms"] = snapshot.BackoffMs,
                ["events"] = events,
            }.ToString(Formatting.None);
        }

        /// <summary>A snapshot from the file's JSON, or null when it isn't one.</summary>
        public static EventQueueSnapshot Parse(string json)
        {
            try
            {
                if (!(JToken.Parse(json) is JObject o)) return null;
                var s = new EventQueueSnapshot
                {
                    Scope = (string)o["scope"],
                    RetryUntilMs = (long?)o["retry_until_ms"] ?? 0,
                    BackoffMs = (long?)o["backoff_ms"] ?? 0,
                };
                if (o["events"] is JArray events)
                {
                    foreach (var e in events)
                    {
                        if (e is JObject row && row["event_id"]?.Type == JTokenType.String) s.Events.Add(row);
                    }
                }

                return s;
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidCastException || e is FormatException)
            {
                return null;
            }
        }

        private void TryMoveAside()
        {
            try
            {
                var aside = Path + ".bad";
                if (File.Exists(aside)) File.Delete(aside);
                File.Move(Path, aside);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Leave it; the next save replaces it.
            }
        }
    }
}
