using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// THESPIS on the product's own gateway: <c>POST {apiBaseUrl}/game/thespis/reset-threads</c> (provision v9 and
    /// later), which makes characters forget the signed-in player (a "new game"). The player comes from the token.
    /// Answers: <c>404 thespis_not_provisioned</c> (THESPIS isn't on for the product), <c>503 thespis_not_configured</c>
    /// (no game Firebase project here yet), <c>400 invalid_persona_ids</c>, and the profile route's 401 / 403.
    /// </summary>
    public sealed class ThespisRestClient
    {
        // Deleting a thread twice deletes nothing more, so a reset that got no answer may be sent again.
        private static readonly RetryPolicy ResetRetry = new RetryPolicy { RetryWrites = true };
        private readonly ApiClient _api;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="apiBaseUrl">The product's gateway; null leaves the reset not configured.</param>
        public ThespisRestClient(ApiClient api, string apiBaseUrl)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            var b = ConfigValues.CleanUrl(apiBaseUrl);
            Endpoint = b == null ? null : b + "/game/thespis/reset-threads";
        }

        /// <summary>The reset route, or null when not configured.</summary>
        public string Endpoint { get; }

        /// <summary>
        /// Makes <paramref name="personaIds"/> (1 to 50, de-duplicated) forget the player: their messages and their
        /// mood towards the player are deleted.
        /// </summary>
        public async Task<PlaifulResult<ThespisReset>> ResetMemoryAsync(IEnumerable<string> personaIds, CancellationToken cancellationToken = default)
        {
            var ids = ThespisMessages.ResetIds(personaIds);
            if (!ids.Ok) return ids.AsFailure<ThespisReset>();
            if (Endpoint == null) return PlaifulResult<ThespisReset>.Failure(PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config."));
            var body = new JObject { ["personaIds"] = new JArray(ids.Value) };
            var r = await _api.SendJsonAsync("POST", Endpoint, body, AuthMode.Required, ResetRetry, cancellationToken);
            if (!r.Ok) return r.AsFailure<ThespisReset>();
            var o = r.Value as JObject;
            return PlaifulResult<ThespisReset>.Success(new ThespisReset(JsonRead.Int(o, "personas", ids.Value.Count), JsonRead.Int(o, "deleted", 0)), r.Status);
        }
    }
}
