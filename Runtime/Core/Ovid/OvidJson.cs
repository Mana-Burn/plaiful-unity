using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// Reads OVID's JSON tolerantly: unknown fields are kept or ignored, and a field of an unexpected shape is skipped
    /// (logged) instead of failing the whole quest. OVID's records evolve; a client must not drop a quest because one
    /// optional field changed shape.
    /// </summary>
    public static class OvidJson
    {
        /// <summary>Converts <paramref name="token"/> to <typeparamref name="T"/>, skipping fields it can't read. Null when the token is null.</summary>
        public static T ToObject<T>(JToken token)
            where T : class
        {
            return ToObject<T>(token, null);
        }

        /// <summary>
        /// Like <see cref="ToObject{T}(JToken)"/>, and adds a line to <paramref name="problems"/> for each field it
        /// skipped.
        /// </summary>
        public static T ToObject<T>(JToken token, IList<string> problems)
            where T : class
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined) return null;
            var serializer = Serializer(problems);
            try
            {
                return token.ToObject<T>(serializer);
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidCastException || e is FormatException)
            {
                problems?.Add(e.Message);
                return null;
            }
        }

        /// <summary>
        /// The SDK's tolerant serializer: unknown members ignored, and a member it can't read skipped (a line added to
        /// <paramref name="problems"/>) instead of failing the object.
        /// </summary>
        public static JsonSerializer Serializer(IList<string> problems)
        {
            return JsonSerializer.Create(new JsonSerializerSettings
            {
                MissingMemberHandling = MissingMemberHandling.Ignore,
                NullValueHandling = NullValueHandling.Include,
                Error = (sender, args) =>
                {
                    // Skip the one member; keep the rest of the object.
                    problems?.Add(args.ErrorContext.Path + ": " + args.ErrorContext.Error.Message);
                    args.ErrorContext.Handled = true;
                },
            });
        }

        /// <summary>
        /// Every quest of a JSON array (a quest list, the pool), read one by one with <see cref="OvidQuest.FromJson"/>:
        /// one bad quest never costs the others. A member that isn't an object comes back as a quest whose
        /// <see cref="OvidQuest.ReadProblems"/> says so (validate the list to drop it by name); JSON nulls are dropped.
        /// </summary>
        public static List<OvidQuest> ToQuests(JToken array, IList<string> problems = null)
        {
            var list = new List<OvidQuest>();
            if (!(array is JArray a)) return list;
            var serializer = Serializer(problems);
            foreach (var item in a)
            {
                var q = OvidQuest.FromJson(item, serializer);
                if (q != null) list.Add(q);
            }

            return list;
        }

        /// <summary>A list of <typeparamref name="T"/> from a JSON array (nulls and unreadable entries dropped). Empty when not an array.</summary>
        public static List<T> ToList<T>(JToken token, IList<string> problems = null)
            where T : class
        {
            var list = new List<T>();
            if (!(token is JArray a)) return list;
            foreach (var item in a)
            {
                var v = ToObject<T>(item, problems);
                if (v != null) list.Add(v);
            }

            return list;
        }
    }

    /// <summary>
    /// Reads a quest's <c>nodes</c>: an object of node id to node. Anything else (an array from an old record, null)
    /// becomes an empty map; non-object entries are dropped.
    /// </summary>
    public sealed class OvidNodeMapConverter : JsonConverter<Dictionary<string, JObject>>
    {
        /// <inheritdoc />
        public override Dictionary<string, JObject> ReadJson(JsonReader reader, Type objectType, Dictionary<string, JObject> existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            var map = new Dictionary<string, JObject>(StringComparer.Ordinal);
            var token = JToken.Load(reader);
            if (token is JObject o)
            {
                foreach (var p in o.Properties())
                {
                    if (p.Value is JObject node) map[p.Name] = node;
                }
            }
            else if (token is JArray a)
            {
                // Some old records carry nodes as an array of { id, ... }.
                foreach (var item in a)
                {
                    if (item is JObject node && node["id"]?.Type == JTokenType.String) map[(string)node["id"]] = node;
                }
            }

            return map;
        }

        /// <inheritdoc />
        public override void WriteJson(JsonWriter writer, Dictionary<string, JObject> value, JsonSerializer serializer)
        {
            var o = new JObject();
            if (value != null)
            {
                foreach (var kv in value) o[kv.Key] = kv.Value;
            }

            o.WriteTo(writer);
        }
    }

    /// <summary>
    /// Reads an <see cref="OvidQuest"/> wherever one appears (a narrative's quests, an NPC's offers, a push, the pool):
    /// <see cref="OvidQuest.FromJson"/>, so <see cref="OvidQuest.Raw"/> is set, the id resolved and a legacy
    /// <c>quest_context</c> normalized. Writing uses the default serialization.
    /// </summary>
    [Preserve]
    public sealed class OvidQuestConverter : JsonConverter
    {
        /// <summary>Creates the converter (Json.NET does, from the attribute).</summary>
        [Preserve]
        public OvidQuestConverter()
        {
        }

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override bool CanConvert(Type objectType)
        {
            return objectType == typeof(OvidQuest);
        }

        /// <inheritdoc />
        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            return OvidQuest.FromJson(JToken.Load(reader), serializer);
        }

        /// <inheritdoc />
        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            throw new NotSupportedException("OvidQuestConverter only reads.");
        }
    }

    /// <summary>
    /// Reads an <see cref="ArchetypeRef"/>: an object, or a bare uuid string (the server has sent both on
    /// <c>quest_giver</c>, <c>destination</c> and <c>objective.target</c>) as <c>{ archetype_uuid }</c>. Anything else
    /// is null. Writing uses the default serialization.
    /// </summary>
    [Preserve]
    public sealed class ArchetypeRefConverter : JsonConverter
    {
        /// <summary>Creates the converter (Json.NET does, from the attribute).</summary>
        [Preserve]
        public ArchetypeRefConverter()
        {
        }

        /// <inheritdoc />
        public override bool CanWrite => false;

        /// <inheritdoc />
        public override bool CanConvert(Type objectType)
        {
            return objectType == typeof(ArchetypeRef);
        }

        /// <inheritdoc />
        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            var token = JToken.Load(reader);
            if (token.Type == JTokenType.String)
            {
                var uuid = (string)token;
                return string.IsNullOrEmpty(uuid) ? null : new ArchetypeRef { ArchetypeUuid = uuid };
            }

            if (!(token is JObject o)) return null;
            var value = new ArchetypeRef();
            using (var r = o.CreateReader())
            {
                serializer.Populate(r, value);
            }

            return value;
        }

        /// <inheritdoc />
        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
        {
            throw new NotSupportedException("ArchetypeRefConverter only reads.");
        }
    }

    /// <summary>Reads a dialogue tree's <c>nodes</c> tolerantly (an object; an array or null is an empty map).</summary>
    public sealed class OvidDialogueNodeMapConverter : JsonConverter<Dictionary<string, DialogueNode>>
    {
        /// <inheritdoc />
        public override Dictionary<string, DialogueNode> ReadJson(JsonReader reader, Type objectType, Dictionary<string, DialogueNode> existingValue, bool hasExistingValue, JsonSerializer serializer)
        {
            var map = new Dictionary<string, DialogueNode>(StringComparer.Ordinal);
            if (!(JToken.Load(reader) is JObject o)) return map;
            foreach (var p in o.Properties())
            {
                var node = OvidJson.ToObject<DialogueNode>(p.Value);
                if (node != null) map[p.Name] = node;
            }

            return map;
        }

        /// <inheritdoc />
        public override void WriteJson(JsonWriter writer, Dictionary<string, DialogueNode> value, JsonSerializer serializer)
        {
            var o = new JObject();
            if (value != null)
            {
                foreach (var kv in value) o[kv.Key] = JObject.FromObject(kv.Value);
            }

            o.WriteTo(writer);
        }
    }
}
