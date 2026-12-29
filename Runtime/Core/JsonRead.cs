using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Tolerant reads of the server's JSON: a field of an odd shape reads as missing, never as an exception.</summary>
    internal static class JsonRead
    {
        public static string Str(JToken o, string name)
        {
            return Str(o is JObject j ? j[name] : null);
        }

        public static string Str(JToken t)
        {
            if (t == null) return null;
            switch (t.Type)
            {
                case JTokenType.String:
                    return (string)t;
                case JTokenType.Integer:
                case JTokenType.Float:
                case JTokenType.Boolean:
                    return Convert.ToString(((JValue)t).Value, CultureInfo.InvariantCulture);
                default:
                    return null;
            }
        }

        public static double? Num(JToken o, string name)
        {
            return o is JObject j ? Num(j[name]) : null;
        }

        public static double? Num(JToken t)
        {
            if (t == null) return null;
            if (t.Type == JTokenType.Integer || t.Type == JTokenType.Float)
            {
                var d = (double)t;
                return double.IsNaN(d) || double.IsInfinity(d) ? (double?)null : d;
            }

            if (t.Type == JTokenType.String && double.TryParse((string)t, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && !double.IsNaN(p) && !double.IsInfinity(p)) return p;
            return null;
        }

        public static long? Long(JToken t)
        {
            var d = Num(t);
            if (d == null || d.Value > long.MaxValue || d.Value < long.MinValue) return null;
            return (long)Math.Round(d.Value, MidpointRounding.AwayFromZero);
        }

        public static long? Long(JToken o, string name)
        {
            return o is JObject j ? Long(j[name]) : null;
        }

        public static int Int(JToken o, string name, int fallback = 0)
        {
            var l = Long(o, name);
            return l == null || l.Value > int.MaxValue || l.Value < int.MinValue ? fallback : (int)l.Value;
        }

        public static bool Bool(JToken o, string name, bool fallback = false)
        {
            var t = o is JObject j ? j[name] : null;
            if (t == null) return fallback;
            if (t.Type == JTokenType.Boolean) return (bool)t;
            if (t.Type == JTokenType.String)
            {
                var s = ((string)t).Trim();
                if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase)) return false;
            }

            return fallback;
        }

        public static JObject Obj(JToken o, string name)
        {
            return (o as JObject)?[name] as JObject;
        }

        public static List<string> StrList(JToken o, string name)
        {
            var list = new List<string>();
            if (!((o as JObject)?[name] is JArray a)) return list;
            foreach (var t in a)
            {
                if (t != null && t.Type == JTokenType.String && !string.IsNullOrEmpty((string)t)) list.Add((string)t);
            }

            return list;
        }

        /// <summary>The object's keys whose values are numbers, as long integers.</summary>
        public static Dictionary<string, long> LongMap(JToken t)
        {
            var map = new Dictionary<string, long>(StringComparer.Ordinal);
            if (!(t is JObject o)) return map;
            foreach (var p in o.Properties())
            {
                var v = Long(p.Value);
                if (v != null) map[p.Name] = v.Value;
            }

            return map;
        }
    }
}
