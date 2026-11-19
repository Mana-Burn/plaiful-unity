using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The player's profile on the product's player service (<c>/game/player-profile</c>). The server owns the
    /// identity fields and the version; the game edits <see cref="DisplayName"/>, <see cref="Preferences"/> and
    /// <see cref="ClientState"/> (its own save data, untrusted: never currency, rewards or entitlements).
    /// </summary>
    [Preserve]
    public sealed class PlayerProfile
    {
        /// <summary>The schema version this SDK reads.</summary>
        public const int SchemaVersion = 1;

        /// <summary>The player's Firebase uid.</summary>
        [JsonProperty("player_id")] public string PlayerId { get; set; }

        /// <summary>The product the profile belongs to.</summary>
        [JsonProperty("product")] public string Product { get; set; }

        /// <summary>The Firebase project the player signed in with.</summary>
        [JsonProperty("auth_project_id")] public string AuthProjectId { get; set; }

        /// <summary>The server's schema version (1).</summary>
        [JsonProperty("schema_version")] public int Schema { get; set; }

        /// <summary>The save revision: send it as <c>expected_version</c> with the next save.</summary>
        [JsonProperty("profile_version")] public long ProfileVersion { get; set; }

        /// <summary>The player's display name (1 to 64 characters; render it as text).</summary>
        [JsonProperty("display_name")] public string DisplayName { get; set; }

        /// <summary>The player's preferences (a JSON object).</summary>
        [JsonProperty("preferences")] public JObject Preferences { get; set; }

        /// <summary>The game's save data (a JSON object of the game's own shape; version it inside).</summary>
        [JsonProperty("client_state")] public JObject ClientState { get; set; }

        /// <summary>When the profile was created (UTC, ISO 8601), or null.</summary>
        [JsonProperty("created_at")] public string CreatedAt { get; set; }

        /// <summary>When the profile was last saved (UTC, ISO 8601), or null.</summary>
        [JsonProperty("updated_at")] public string UpdatedAt { get; set; }

        /// <summary><see cref="ClientState"/> as the game's own class (its default when empty or unreadable).</summary>
        public T GetClientState<T>(JsonSerializer serializer = null)
        {
            if (ClientState == null) return default;
            try
            {
                return serializer != null ? ClientState.ToObject<T>(serializer) : ClientState.ToObject<T>();
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is FormatException || e is InvalidCastException)
            {
                PlaifulLog.Warning("The profile's client_state doesn't fit " + typeof(T).Name + ": " + e.Message);
                return default;
            }
        }

        /// <summary>A deep copy.</summary>
        public PlayerProfile Clone()
        {
            var copy = (PlayerProfile)MemberwiseClone();
            copy.Preferences = (JObject)Preferences?.DeepClone();
            copy.ClientState = (JObject)ClientState?.DeepClone();
            return copy;
        }

        /// <summary>
        /// Reads the profile from a reply (<c>{ "profile": { ... } }</c>) and checks it is this player's, for this
        /// product and Firebase project, in a schema this SDK reads. Null when it isn't.
        /// </summary>
        /// <param name="reply">The reply's JSON.</param>
        /// <param name="uid">The signed-in uid, or null to skip that check.</param>
        /// <param name="product">The product id, or null to skip.</param>
        /// <param name="authProjectId">The Firebase project id, or null to skip.</param>
        public static PlayerProfile Read(JToken reply, string uid, string product, string authProjectId)
        {
            if (!(reply is JObject root) || !(root["profile"] is JObject p)) return null;
            if (p["player_id"]?.Type != JTokenType.String || p["product"]?.Type != JTokenType.String) return null;
            if (p["schema_version"]?.Type != JTokenType.Integer || p["profile_version"]?.Type != JTokenType.Integer) return null;
            if (p["display_name"]?.Type != JTokenType.String || !(p["preferences"] is JObject) || !(p["client_state"] is JObject)) return null;
            PlayerProfile profile;
            try
            {
                profile = p.ToObject<PlayerProfile>();
            }
            catch (JsonException)
            {
                return null;
            }

            if (string.IsNullOrEmpty(profile.PlayerId)) return null;
            if (!string.IsNullOrEmpty(uid) && profile.PlayerId != uid) return null;
            if (!string.IsNullOrEmpty(product) && profile.Product != product) return null;
            if (!string.IsNullOrEmpty(authProjectId) && profile.AuthProjectId != authProjectId) return null;
            if (profile.Schema != SchemaVersion || profile.ProfileVersion < 1) return null;
            return profile;
        }
    }

    /// <summary>
    /// The editable fields of a save. A null field is left as it is; a set field replaces the server's copy whole
    /// (objects aren't merged).
    /// </summary>
    public sealed class ProfileFields
    {
        /// <summary>The new display name, or null to keep it.</summary>
        public string DisplayName { get; set; }

        /// <summary>The new preferences object, or null to keep it.</summary>
        public JObject Preferences { get; set; }

        /// <summary>The new save data, or null to keep it.</summary>
        public JObject ClientState { get; set; }

        /// <summary>True when no field is set.</summary>
        public bool IsEmpty => DisplayName == null && Preferences == null && ClientState == null;

        /// <summary>Fields that set only the save data, from a JSON object or the game's own class.</summary>
        public static ProfileFields WithClientState(object state, JsonSerializer serializer = null)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            var o = state as JObject ?? (serializer != null ? JObject.FromObject(state, serializer) : JObject.FromObject(state));
            return new ProfileFields { ClientState = o };
        }

        /// <summary>A copy (objects deep-copied, so later edits by the game don't change a queued save).</summary>
        public ProfileFields Clone()
        {
            return new ProfileFields
            {
                DisplayName = DisplayName,
                Preferences = (JObject)Preferences?.DeepClone(),
                ClientState = (JObject)ClientState?.DeepClone(),
            };
        }

        /// <summary>These fields with <paramref name="newer"/>'s set fields on top.</summary>
        public ProfileFields MergedWith(ProfileFields newer)
        {
            var m = Clone();
            if (newer == null) return m;
            if (newer.DisplayName != null) m.DisplayName = newer.DisplayName;
            if (newer.Preferences != null) m.Preferences = (JObject)newer.Preferences.DeepClone();
            if (newer.ClientState != null) m.ClientState = (JObject)newer.ClientState.DeepClone();
            return m;
        }

        /// <summary>The JSON body: the set fields, and <c>expected_version</c> when given.</summary>
        public JObject ToJson(long? expectedVersion = null)
        {
            var o = new JObject();
            if (DisplayName != null) o["display_name"] = DisplayName;
            if (Preferences != null) o["preferences"] = Preferences.DeepClone();
            if (ClientState != null) o["client_state"] = ClientState.DeepClone();
            if (expectedVersion.HasValue) o["expected_version"] = expectedVersion.Value;
            return o;
        }
    }
}
