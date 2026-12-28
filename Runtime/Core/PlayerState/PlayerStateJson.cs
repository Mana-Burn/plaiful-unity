using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// How player state is read into the game's own types and written back: Json.NET, with text that looks like a date
    /// left as text, so a section round-trips exactly. Pass your own settings (converters for <c>Vector2</c>, say)
    /// through the player state's options.
    /// </summary>
    public static class PlayerStateJson
    {
        /// <summary>The settings used when none are given: dates stay text, floats are doubles.</summary>
        public static JsonSerializerSettings DefaultSettings()
        {
            return new JsonSerializerSettings
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Double,
                MissingMemberHandling = MissingMemberHandling.Ignore,
            };
        }

        /// <summary>Reads JSON text with dates left as text. Null when it isn't JSON (or has trailing content).</summary>
        public static JToken Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double })
                {
                    var t = JToken.ReadFrom(reader);
                    return reader.Read() ? null : t;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary><paramref name="token"/> as <typeparamref name="T"/> (a copy for <c>JToken</c> types); the type's default for null.</summary>
        public static T ToObject<T>(JToken token, JsonSerializer serializer = null)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return default;
            if (typeof(JToken).IsAssignableFrom(typeof(T)))
            {
                var copy = token.DeepClone();
                return copy is T t ? t : default;
            }

            return token.ToObject<T>(serializer ?? JsonSerializer.Create(DefaultSettings()));
        }

        /// <summary><paramref name="value"/> as JSON, read back with dates left as text (so it compares equal to what the server stores).</summary>
        public static JToken FromObject(object value, JsonSerializerSettings settings = null)
        {
            if (value == null) return JValue.CreateNull();
            if (value is JToken t) return t.DeepClone();
            var text = JsonConvert.SerializeObject(value, settings ?? DefaultSettings());
            return Parse(text) ?? JValue.CreateNull();
        }

        /// <summary>
        /// A time the server sent: ISO 8601 text, or a Unix time in seconds (or milliseconds, for numbers past 10^11).
        /// Null when it's missing or unreadable.
        /// </summary>
        public static DateTimeOffset? Time(JToken t)
        {
            if (t == null) return null;
            if (t.Type == JTokenType.Date)
            {
                var v = ((JValue)t).Value;
                if (v is DateTimeOffset dto) return dto.ToUniversalTime();
                if (v is DateTime dt) return new DateTimeOffset(DateTime.SpecifyKind(dt.ToUniversalTime(), DateTimeKind.Utc));
                return null;
            }

            double? number = null;
            if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) number = (double)t;
            else if (t.Type == JTokenType.String)
            {
                var s = ((string)t).Trim();
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) number = n;
                else if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)) return parsed;
                else return null;
            }

            if (!number.HasValue || double.IsNaN(number.Value) || double.IsInfinity(number.Value) || number.Value <= 0) return null;
            try
            {
                var ms = number.Value > 1e11 ? number.Value : number.Value * 1000;
                return DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(ms));
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        /// <summary>A stable hash of a JSON value (object keys sorted), for matching a retry with its first try.</summary>
        public static string Hash(JToken value)
        {
            var text = Canonical(value ?? JValue.CreateNull()).ToString(Formatting.None);
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var sb = new StringBuilder(32);
                for (var i = 0; i < 16; i++) sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        internal static JObject ToObjectInput(object value, JsonSerializerSettings settings, out string problem)
        {
            problem = null;
            if (value == null) return new JObject();
            var token = FromObject(value, settings);
            if (token is JObject o) return o;
            problem = "inputs is an object (a Dictionary<string, object>, a JObject or a class), not " + token.Type + ".";
            return null;
        }

        private static JToken Canonical(JToken t)
        {
            if (t is JObject o)
            {
                var sorted = new JObject();
                foreach (var p in o.Properties().OrderBy(p => p.Name, StringComparer.Ordinal)) sorted[p.Name] = Canonical(p.Value);
                return sorted;
            }

            if (t is JArray a) return new JArray(a.Select(x => (object)Canonical(x)).ToArray());
            return t.DeepClone();
        }
    }

    /// <summary>
    /// The server's clock as seen from the device: the gap between the two, learnt from each answer's
    /// <c>server_time</c>, so a server time (an attempt's <c>finish_after</c>, a cooldown) can be shown and waited for
    /// on the device's clock. The gap includes the answer's trip, so a converted time is never early. Thread-safe.
    /// </summary>
    public sealed class ServerClock
    {
        private readonly object _gate = new object();
        private readonly Func<DateTimeOffset> _clock;
        private TimeSpan _offset;

        /// <summary>Creates one.</summary>
        /// <param name="clock">The device's clock; <see cref="DateTimeOffset.UtcNow"/> by default.</param>
        public ServerClock(Func<DateTimeOffset> clock = null)
        {
            _clock = clock ?? (() => DateTimeOffset.UtcNow);
        }

        /// <summary>True once an answer said the server's time.</summary>
        public bool HasObserved { get; private set; }

        /// <summary>The server's clock minus the device's (zero until observed).</summary>
        public TimeSpan Offset
        {
            get
            {
                lock (_gate) return _offset;
            }
        }

        /// <summary>The device's clock now.</summary>
        public DateTimeOffset LocalNow => _clock();

        /// <summary>The server's clock now, as best known.</summary>
        public DateTimeOffset ServerNow => _clock() + Offset;

        /// <summary>Learns the gap from an answer's <c>server_time</c>, read when the answer arrived. Null changes nothing.</summary>
        public void Observe(DateTimeOffset? serverTime)
        {
            if (!serverTime.HasValue) return;
            var local = _clock();
            lock (_gate)
            {
                _offset = serverTime.Value - local;
                HasObserved = true;
            }
        }

        /// <summary>A server time on the device's clock.</summary>
        public DateTimeOffset ToLocal(DateTimeOffset serverInstant)
        {
            return serverInstant - Offset;
        }

        /// <summary>A server time on the device's clock, from one answer's own <c>server_time</c> and the device's clock when it arrived.</summary>
        public static DateTimeOffset ToLocal(DateTimeOffset serverInstant, DateTimeOffset serverTimeAtAnswer, DateTimeOffset localAtAnswer)
        {
            return localAtAnswer + (serverInstant - serverTimeAtAnswer);
        }
    }

    /// <summary>Keeps a list of JSON items on the device between runs (the player state's drafts and request ids, the attempt and progression outboxes). Called one call at a time.</summary>
    public interface IKeptJsonStore
    {
        /// <summary>The saved items, oldest first (empty when there are none or they can't be read).</summary>
        List<JObject> Load();

        /// <summary>Replaces the saved items.</summary>
        void Save(IReadOnlyList<JObject> items);
    }

    /// <summary>A kept list that lasts only as long as the process.</summary>
    public sealed class MemoryKeptJsonStore : IKeptJsonStore
    {
        private string _json;

        /// <inheritdoc />
        public List<JObject> Load()
        {
            return _json == null ? new List<JObject>() : FileKeptJsonStore.Parse(_json);
        }

        /// <inheritdoc />
        public void Save(IReadOnlyList<JObject> items)
        {
            _json = FileKeptJsonStore.Serialize(items);
        }
    }

    /// <summary>A kept list as one JSON file, written to a temporary file and swapped in. A damaged file reads as empty.</summary>
    public sealed class FileKeptJsonStore : IKeptJsonStore
    {
        private readonly long _maxBytes;

        /// <summary>Creates a store at <paramref name="path"/>.</summary>
        /// <param name="path">The file.</param>
        /// <param name="maxBytes">A file larger than this isn't read (default 8 MB).</param>
        public FileKeptJsonStore(string path, long maxBytes = 8L * 1024 * 1024)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            Path = path;
            _maxBytes = maxBytes;
        }

        /// <summary>The file.</summary>
        public string Path { get; }

        /// <inheritdoc />
        public List<JObject> Load()
        {
            try
            {
                if (!File.Exists(Path) || new FileInfo(Path).Length > _maxBytes) return new List<JObject>();
                return Parse(File.ReadAllText(Path, Encoding.UTF8));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                PlaifulLog.Warning("A Plaiful file on the device couldn't be read (" + System.IO.Path.GetFileName(Path) + "): " + e.Message);
                return new List<JObject>();
            }
        }

        /// <inheritdoc />
        public void Save(IReadOnlyList<JObject> items)
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (items == null || items.Count == 0)
                {
                    if (File.Exists(Path)) File.Delete(Path);
                    return;
                }

                var tmp = Path + ".tmp";
                File.WriteAllText(tmp, Serialize(items), new UTF8Encoding(false));
                if (File.Exists(Path)) File.Replace(tmp, Path, null);
                else File.Move(tmp, Path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is PlatformNotSupportedException)
            {
                PlaifulLog.Warning("A Plaiful file on the device couldn't be saved (" + System.IO.Path.GetFileName(Path) + "): " + e.Message);
            }
        }

        /// <summary>The file's JSON.</summary>
        public static string Serialize(IReadOnlyList<JObject> items)
        {
            return new JObject { ["v"] = 1, ["items"] = new JArray((items ?? Array.Empty<JObject>()).Select(i => (object)i).ToArray()) }.ToString(Formatting.None);
        }

        /// <summary>Reads the file's JSON (dates left as text); anything unreadable is skipped.</summary>
        public static List<JObject> Parse(string json)
        {
            var list = new List<JObject>();
            if (PlayerStateJson.Parse(json) is JObject o && o["items"] is JArray a)
            {
                foreach (var t in a)
                {
                    if (t is JObject item) list.Add(item);
                }
            }

            return list;
        }
    }
}
