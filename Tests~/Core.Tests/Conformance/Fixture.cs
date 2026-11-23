using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk.Tests.Conformance
{
    /// <summary>
    /// One conformance fixture (<c>Tests~/Conformance/v0.1/*.json</c>): engine-neutral JSON that names a scenario
    /// (<c>drive</c> and its <c>args</c>), the wire exchanges a client must make (<c>http</c>, <c>socket</c>) with the
    /// server's recorded answers, and what the client must end up with (<c>expect</c>). Every SDK runs the same files
    /// with its own driver; this one is the Unity SDK's (<see cref="Drivers"/>).
    /// </summary>
    internal sealed class Fixture
    {
        private static readonly Regex Var = new Regex(@"\{([A-Za-z][A-Za-z0-9_.]*)\}");

        private Fixture(string path, JObject root)
        {
            Path = path;
            Root = root;
            Name = (string)root["fixture"] ?? System.IO.Path.GetFileNameWithoutExtension(path);
            foreach (var p in ((JObject)root["vars"] ?? new JObject()).Properties()) Vars[p.Name] = (string)p.Value;
            var config = (JObject)root["config"];
            if (config != null)
            {
                foreach (var p in config.Properties())
                {
                    if (p.Value.Type == JTokenType.String) Vars[p.Name] = (string)p.Value;
                }
            }
        }

        public string Path { get; }

        public string Name { get; }

        public JObject Root { get; }

        public Dictionary<string, string> Vars { get; } = new Dictionary<string, string>();

        public string Drive => (string)Root["drive"];

        public JObject Args => (JObject)Sub(Root["args"] ?? new JObject());

        public JObject Expect => (JObject)Sub(Root["expect"] ?? new JObject());

        public List<JObject> Http => ((JArray)Root["http"] ?? new JArray()).Select(x => (JObject)Sub(x)).ToList();

        public List<JObject> Socket => ((JArray)Root["socket"] ?? new JArray()).Select(x => (JObject)Sub(x)).ToList();

        /// <summary>The environment the client is configured with.</summary>
        public EnvironmentConfig Config => Root["config"] == null ? null : Root["config"].ToObject<EnvironmentConfig>();

        /// <summary>The folder every fixture is in.</summary>
        public static string Folder
        {
            get
            {
                var dir = new DirectoryInfo(AppContext.BaseDirectory);
                while (dir != null && !Directory.Exists(System.IO.Path.Combine(dir.FullName, "Conformance", "v0.1"))) dir = dir.Parent;
                if (dir == null) throw new DirectoryNotFoundException("Tests~/Conformance/v0.1 not found above " + AppContext.BaseDirectory);
                return System.IO.Path.Combine(dir.FullName, "Conformance", "v0.1");
            }
        }

        public static IEnumerable<string> All()
        {
            return Directory.GetFiles(Folder, "*.json", SearchOption.TopDirectoryOnly).Select(System.IO.Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.Ordinal);
        }

        public static Fixture Load(string name)
        {
            var path = System.IO.Path.Combine(Folder, name + ".json");
            return new Fixture(path, JObject.Parse(File.ReadAllText(path)));
        }

        /// <summary>The text of a file next to the fixtures (<c>recorded/…</c>).</summary>
        public static string ReadFile(string relative)
        {
            return File.ReadAllText(System.IO.Path.Combine(Folder, relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        }

        /// <summary>
        /// A copy with every <c>{name}</c> in a string replaced by its var (config values, <c>vars</c>), and every
        /// <c>{"$file": "recorded/x.json", "$path": "body"}</c> replaced by that file's JSON (or a part of it).
        /// </summary>
        public JToken Sub(JToken token)
        {
            switch (token)
            {
                case null:
                    return null;
                case JObject o when o["$file"] != null:
                    var text = ReadFile((string)o["$file"]);
                    JToken loaded = ((string)o["$file"]).EndsWith(".json", StringComparison.Ordinal) ? JToken.Parse(text) : new JValue(text);
                    var part = (string)o["$path"];
                    return part == null ? loaded : loaded.SelectToken(part).DeepClone();
                case JObject o:
                    var copy = new JObject();
                    foreach (var p in o.Properties()) copy[p.Name] = Sub(p.Value);
                    return copy;
                case JArray a:
                    return new JArray(a.Select(Sub));
                case JValue v when v.Type == JTokenType.String:
                    var s = (string)v;
                    var whole = Var.Match(s);
                    if (whole.Success && whole.Length == s.Length && Vars.TryGetValue(whole.Groups[1].Value, out var only)) return new JValue(only);
                    return new JValue(Var.Replace(s, m => Vars.TryGetValue(m.Groups[1].Value, out var val) ? val : m.Value));
                default:
                    return token.DeepClone();
            }
        }
    }

    /// <summary>How a fixture's expectation matches what was sent or observed.</summary>
    internal static class Match
    {
        /// <summary>
        /// Problems with <paramref name="actual"/> against <paramref name="expected"/>: an object matches when each of its
        /// fields does (other fields are allowed); <c>"$absent"</c> means the field isn't there (or is null); <c>"$any"</c>
        /// means it is there; an array matches item by item and must be as long; anything else must be equal.
        /// </summary>
        public static List<string> Subset(JToken expected, JToken actual, string at = "$")
        {
            var problems = new List<string>();
            Walk(expected, actual, at, problems);
            return problems;
        }

        private static void Walk(JToken expected, JToken actual, string at, List<string> problems)
        {
            if (expected is JValue ev && ev.Type == JTokenType.String)
            {
                var s = (string)ev;
                if (s == "$any")
                {
                    if (actual == null || actual.Type == JTokenType.Null) problems.Add(at + ": missing");
                    return;
                }

                if (s == "$absent")
                {
                    if (actual != null && actual.Type != JTokenType.Null) problems.Add(at + ": should be absent, is " + Show(actual));
                    return;
                }
            }

            if (expected is JObject eo)
            {
                if (!(actual is JObject ao))
                {
                    problems.Add(at + ": expected an object, got " + Show(actual));
                    return;
                }

                foreach (var p in eo.Properties()) Walk(p.Value, ao[p.Name], at + "." + p.Name, problems);
                return;
            }

            if (expected is JArray ea)
            {
                if (!(actual is JArray aa))
                {
                    problems.Add(at + ": expected an array, got " + Show(actual));
                    return;
                }

                if (aa.Count != ea.Count) problems.Add(at + ": expected " + ea.Count + " items, got " + aa.Count + " " + Show(aa));
                for (var i = 0; i < Math.Min(ea.Count, aa.Count); i++) Walk(ea[i], aa[i], at + "[" + i + "]", problems);
                return;
            }

            if (actual == null && expected.Type == JTokenType.Null) return;
            if (actual is JValue av && expected is JValue xv && Same(xv, av)) return;
            problems.Add(at + ": expected " + Show(expected) + ", got " + Show(actual));
        }

        private static bool Same(JValue expected, JValue actual)
        {
            if (JToken.DeepEquals(expected, actual)) return true;
            var numbers = new[] { JTokenType.Integer, JTokenType.Float };
            if (numbers.Contains(expected.Type) && numbers.Contains(actual.Type)) return Convert.ToDouble(expected.Value) == Convert.ToDouble(actual.Value);
            return false;
        }

        public static string Show(JToken t)
        {
            if (t == null) return "(nothing)";
            var s = t.ToString(Formatting.None);
            return s.Length > 300 ? s.Substring(0, 300) + "…" : s;
        }

        /// <summary>A request as the fixture compares it: method, url without its query, the query as an object, headers, body.</summary>
        public static JObject Describe(HttpRequest r)
        {
            var url = r.Url;
            var q = url.IndexOf('?');
            var query = new JObject();
            if (q >= 0)
            {
                foreach (var pair in url.Substring(q + 1).Split('&').Where(x => x.Length > 0))
                {
                    var eq = pair.IndexOf('=');
                    var k = Uri.UnescapeDataString(eq < 0 ? pair : pair.Substring(0, eq));
                    query[k] = eq < 0 ? string.Empty : Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
                }
            }

            var headers = new JObject();
            foreach (var h in r.Headers) headers[h.Key.ToLowerInvariant()] = h.Value;
            var o = new JObject
            {
                ["method"] = r.Method,
                ["url"] = q >= 0 ? url.Substring(0, q) : url,
                ["query"] = query,
                ["headers"] = headers,
            };
            if (r.Body != null && r.Body.Length > 0)
            {
                var bytes = r.Body;
                if (r.Headers.TryGetValue("Content-Encoding", out var enc) && enc == "gzip")
                {
                    using (var input = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress))
                    using (var output = new MemoryStream())
                    {
                        input.CopyTo(output);
                        bytes = output.ToArray();
                    }
                }

                var text = Encoding.UTF8.GetString(bytes);
                try
                {
                    o["body"] = JToken.Parse(text);
                }
                catch (JsonException)
                {
                    o["body"] = text;
                }
            }

            return o;
        }

        /// <summary>The expected request with its header names lower-cased, as <see cref="Describe"/> writes them.</summary>
        public static JObject Normalize(JObject expectedRequest)
        {
            var copy = (JObject)expectedRequest.DeepClone();
            if (copy["headers"] is JObject h)
            {
                var lower = new JObject();
                foreach (var p in h.Properties()) lower[p.Name.ToLowerInvariant()] = p.Value;
                copy["headers"] = lower;
            }

            return copy;
        }
    }
}
