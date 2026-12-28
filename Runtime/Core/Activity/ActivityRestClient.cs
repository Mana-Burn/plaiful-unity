using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The player's activity reports on the product's own gateway (provision v24 and later), with the player's
    /// Firebase ID token; the player is the token's, never sent. <see cref="SendAsync"/> posts entries already built by
    /// <see cref="ActivityRequests"/> (1 to 25, under 64 KiB) and isn't retried here: each report is a new row, so the
    /// outbox decides when to try again. <see cref="RecentAsync"/> reads the player's rows, newest first.
    /// </summary>
    public sealed class ActivityRestClient
    {
        private readonly ApiClient _api;
        private readonly string _root;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="apiBaseUrl">The product's gateway; null leaves every call not configured.</param>
        public ActivityRestClient(ApiClient api, string apiBaseUrl)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            var b = ConfigValues.CleanUrl(apiBaseUrl);
            _root = b == null ? null : b + "/game/activity";
        }

        /// <summary>The route (<c>{apiBaseUrl}/game/activity</c>), or null when not configured.</summary>
        public string Endpoint => _root;

        /// <summary>
        /// <c>POST /game/activity</c> with <c>{activities: [...]}</c>. <c>400 invalid_activity</c>: nothing was stored
        /// (<see cref="ActivityErrors.Problems"/> says which); <c>404 activity_not_provisioned</c>: the game isn't caught up.
        /// </summary>
        public async Task<PlaifulResult<ActivityBatchResult>> SendAsync(IReadOnlyList<JObject> entries, CancellationToken cancellationToken = default)
        {
            if (entries == null || entries.Count == 0 || entries.Count > ActivityRequests.MaxBatch)
            {
                return PlaifulResult<ActivityBatchResult>.Failure(ActivityErrors.Invalid(new[] { new ActivityProblem(null, "activities", "1 to " + ActivityRequests.MaxBatch + " activities") }));
            }

            if (_root == null) return PlaifulResult<ActivityBatchResult>.Failure(Missing());
            var r = await _api.SendJsonAsync("POST", _root, ActivityRequests.Body(entries), AuthMode.Required, RetryPolicy.None, cancellationToken);
            if (!r.Ok) return r.AsFailure<ActivityBatchResult>();
            if (!(r.Value is JObject)) return PlaifulResult<ActivityBatchResult>.Failure(PlaifulError.InvalidResponse(r.Status, "The activity reply isn't a JSON object."));
            return PlaifulResult<ActivityBatchResult>.Success(ActivityBatchResult.Read(r.Value), r.Status);
        }

        /// <summary>
        /// <c>GET /game/activity?since=&amp;limit=</c>: the player's rows, newest first, whoever wrote them (OVID's too).
        /// <paramref name="since"/>: only rows at or after it (poll with the newest <c>occurred_at</c> you have).
        /// <paramref name="limit"/>: 1 to 100 (default 20, the server's).
        /// </summary>
        public async Task<PlaifulResult<ActivityPage>> RecentAsync(DateTimeOffset? since = null, int? limit = null, CancellationToken cancellationToken = default)
        {
            if (_root == null) return PlaifulResult<ActivityPage>.Failure(Missing());
            var query = new List<string>();
            if (since.HasValue) query.Add("since=" + Uri.EscapeDataString(ActivityRequests.FormatTime(since.Value)));
            if (limit.HasValue) query.Add("limit=" + Math.Max(1, Math.Min(100, limit.Value)));
            var url = _root + (query.Count > 0 ? "?" + string.Join("&", query) : string.Empty);
            var r = await _api.SendJsonAsync("GET", url, null, AuthMode.Required, null, cancellationToken);
            if (!r.Ok) return r.AsFailure<ActivityPage>();
            if (!(r.Value is JObject o)) return PlaifulResult<ActivityPage>.Failure(PlaifulError.InvalidResponse(r.Status, "The activity reply isn't a JSON object."));
            var rows = (o["activities"] as JArray ?? new JArray()).OfType<JObject>().Select(x => new ActivityRecord(x)).ToList();
            return PlaifulResult<ActivityPage>.Success(new ActivityPage(rows, JsonRead.Bool(o, "more")), r.Status);
        }

        private static PlaifulError Missing()
        {
            return PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config.");
        }
    }
}
