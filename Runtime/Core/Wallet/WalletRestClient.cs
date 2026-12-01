using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Builds and checks the wallet's request bodies, with the server's own rules: a refused one is never sent.</summary>
    public static class WalletRequests
    {
        /// <summary>The most entries in one report.</summary>
        public const int MaxReportEntries = 100;

        /// <summary>The longest idempotency key the SDK sends (the server prefixes it, and takes 128 in all).</summary>
        public const int MaxKeyChars = 100;

        private static readonly Regex QuestId = new Regex("^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$", RegexOptions.CultureInvariant);
        private static readonly Regex InstanceId = new Regex("^[A-Za-z0-9_.:-]{1,64}$", RegexOptions.CultureInvariant);
        private static readonly Regex Kind = new Regex("^[a-z][a-z0-9_]{0,31}$", RegexOptions.CultureInvariant);
        private static readonly Regex Key = new Regex("^[A-Za-z0-9:_.#-]{1,100}$", RegexOptions.CultureInvariant);
        private static readonly Regex Reason = new Regex("^(grant|spend|refund|purchase|accrual)\\.[a-z0-9_.]{1,60}$", RegexOptions.CultureInvariant);
        private static readonly Regex SpendReason = new Regex("^[a-z0-9_.]{1,60}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// <c>{ quest_id, instance_id, bonus? }</c>, or why it can't be sent. With no <paramref name="instanceId"/> a new
        /// one is made: one per completion, so a retry of this body (the SDK's own, or the outbox's after a restart) never
        /// pays a repeatable quest twice, even in a later cooldown window. Pass your own (the run's id) to make a claim
        /// you build again later the same completion.
        /// </summary>
        public static PlaifulResult<JObject> Claim(string questId, string instanceId = null, IEnumerable<string> bonus = null)
        {
            if (questId == null || !QuestId.IsMatch(questId.Trim())) return Fail("quest_id is the quest's id (up to 128 letters, digits and _ . : -).");
            if (instanceId != null && !InstanceId.IsMatch(instanceId)) return Fail("instance_id: up to 64 letters, digits and _ . : -.");
            var o = new JObject { ["quest_id"] = questId.Trim() };
            o["instance_id"] = instanceId ?? WalletKeys.New("c_");
            var b = (bonus ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToArray();
            if (b.Length > 0) o["bonus"] = new JArray(b.Cast<object>().ToArray());
            return PlaifulResult<JObject>.Success(o, 0);
        }

        /// <summary><c>{ kind, amount, reason?, idempotency_key, item_id? }</c>, or why it can't be sent.</summary>
        public static PlaifulResult<JObject> Spend(WalletSpendRequest spend)
        {
            if (spend == null) throw new ArgumentNullException(nameof(spend));
            if (spend.Kind == null || !Kind.IsMatch(spend.Kind)) return Fail("kind is one of the game's kinds (lower-case letters, digits and _).");
            if (spend.Amount <= 0) return Fail("amount is a whole number above 0.");
            if (spend.IdempotencyKey == null || !Key.IsMatch(spend.IdempotencyKey)) return Fail("idempotency_key: up to " + MaxKeyChars + " letters, digits and : _ . # - (one per purchase).");
            string reason = null;
            if (!string.IsNullOrEmpty(spend.Reason))
            {
                reason = spend.Reason.StartsWith("spend.", StringComparison.Ordinal) ? spend.Reason.Substring(6) : spend.Reason;
                if (!SpendReason.IsMatch(reason)) return Fail("reason: lower-case letters, digits, _ and . (shop, craft.tools).");
            }

            var o = new JObject { ["kind"] = spend.Kind, ["amount"] = spend.Amount, ["idempotency_key"] = spend.IdempotencyKey };
            if (reason != null) o["reason"] = reason;
            if (!string.IsNullOrEmpty(spend.ItemId)) o["item_id"] = spend.ItemId.Length > 128 ? spend.ItemId.Substring(0, 128) : spend.ItemId;
            return PlaifulResult<JObject>.Success(o, 0);
        }

        /// <summary>Why the server would refuse <paramref name="entry"/>, or null when it's fine (the kind is checked on the server).</summary>
        public static string Problem(WalletReportEntry entry)
        {
            if (entry == null) return "an entry is null";
            if (entry.Kind == null || !Kind.IsMatch(entry.Kind)) return "kind \"" + entry.Kind + "\" isn't a kind id";
            if (double.IsNaN(entry.Delta) || double.IsInfinity(entry.Delta) || entry.Delta == 0) return "delta is a number, positive to earn, negative to spend";
            if (entry.Reason == null || !Reason.IsMatch(entry.Reason)) return "reason \"" + entry.Reason + "\" isn't dot-namespaced (grant.quest, spend.shop)";
            if (entry.IdempotencyKey == null || !Key.IsMatch(entry.IdempotencyKey)) return "idempotency_key: up to " + MaxKeyChars + " letters, digits and : _ . # -";
            return null;
        }

        /// <summary><c>{ entries: [...] }</c> (1 to 100), or why it can't be sent.</summary>
        public static PlaifulResult<JObject> Report(IEnumerable<WalletReportEntry> entries)
        {
            var list = (entries ?? Enumerable.Empty<WalletReportEntry>()).ToList();
            if (list.Count == 0 || list.Count > MaxReportEntries) return Fail("A report has 1 to " + MaxReportEntries + " entries.");
            for (var i = 0; i < list.Count; i++)
            {
                var p = Problem(list[i]);
                if (p != null) return Fail("entries[" + i + "]: " + p + ".");
            }

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in list)
            {
                if (!keys.Add(e.IdempotencyKey)) return Fail("Two entries share the idempotency key " + e.IdempotencyKey + ": the second would be dropped as a duplicate.");
            }

            return PlaifulResult<JObject>.Success(new JObject { ["entries"] = new JArray(list.Select(e => (object)e.ToJson()).ToArray()) }, 0);
        }

        private static PlaifulResult<JObject> Fail(string message)
        {
            return PlaifulResult<JObject>.Failure(WalletErrors.Invalid(message));
        }
    }

    /// <summary>
    /// The product wallet on the product's own gateway (provision v15 and later), with the player's Firebase ID token;
    /// the player is the token's, never sent. Which routes answer depends on the MIDAS declaration's <c>wallet</c>:
    /// <c>"platform"</c> opens <see cref="GetAsync"/>, <see cref="GetHistoryAsync"/>, <see cref="ClaimAsync"/> and
    /// <see cref="SpendAsync"/>; <c>"game"</c> opens <see cref="ReportAsync"/>. The others answer <c>409</c>
    /// (<see cref="WalletErrors.IsWrongWalletOption"/>) until the declaration picks their option. A claim, a spend and
    /// a report are safe to send twice (the server pays a quest once, and records each key once), so they're retried on
    /// <c>429</c> and <c>5xx</c> like reads. <c>402 insufficient</c> is <see cref="PlaifulErrorCode.Insufficient"/>.
    /// </summary>
    public sealed class WalletRestClient
    {
        private static readonly RetryPolicy WriteRetry = new RetryPolicy { RetryWrites = true };
        private readonly ApiClient _api;
        private readonly string _root;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="apiBaseUrl">The product's gateway; null leaves every call not configured.</param>
        public WalletRestClient(ApiClient api, string apiBaseUrl)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            var b = ConfigValues.CleanUrl(apiBaseUrl);
            _root = b == null ? null : b + "/game/wallet";
        }

        /// <summary>The wallet's base route (<c>{apiBaseUrl}/game/wallet</c>), or null when not configured.</summary>
        public string Endpoint => _root;

        /// <summary><c>GET /game/wallet</c>: the game's kinds and the player's balance in each (wallet "platform").</summary>
        public async Task<PlaifulResult<WalletBalances>> GetAsync(CancellationToken cancellationToken = default)
        {
            var r = await Send("GET", string.Empty, null, cancellationToken);
            return r.Ok ? PlaifulResult<WalletBalances>.Success(WalletBalances.Read(r.Value), r.Status) : r.AsFailure<WalletBalances>();
        }

        /// <summary><c>GET /game/wallet/history?limit=</c>: the player's recent earning and spending, newest first (1 to 200; default 50).</summary>
        public async Task<PlaifulResult<IReadOnlyList<WalletEntry>>> GetHistoryAsync(int? limit = null, CancellationToken cancellationToken = default)
        {
            var query = limit.HasValue ? "/history?limit=" + Math.Max(1, Math.Min(200, limit.Value)) : "/history";
            var r = await Send("GET", query, null, cancellationToken);
            if (!r.Ok) return r.AsFailure<IReadOnlyList<WalletEntry>>();
            var list = new List<WalletEntry>();
            if ((r.Value as JObject)?["entries"] is JArray a)
            {
                foreach (var t in a)
                {
                    if (t is JObject o) list.Add(new WalletEntry(o));
                }
            }

            return PlaifulResult<IReadOnlyList<WalletEntry>>.Success(list, r.Status);
        }

        /// <summary>
        /// <c>POST /game/wallet/claim</c>: pays a completed quest what its <c>rewards</c> says (priced on the server), and
        /// each completed bonus objective in <paramref name="bonus"/>, once per player. A second claim answers
        /// <see cref="WalletClaim.AlreadyClaimed"/> and pays nothing; a repeatable quest pays at its own pace
        /// (<see cref="WalletClaim.NextAfter"/>). <c>409 not_live</c>: the quest pays nothing.
        /// </summary>
        public async Task<PlaifulResult<WalletClaim>> ClaimAsync(string questId, string instanceId = null, IEnumerable<string> bonus = null, CancellationToken cancellationToken = default)
        {
            var body = WalletRequests.Claim(questId, instanceId, bonus);
            if (!body.Ok) return body.AsFailure<WalletClaim>();
            var r = await Send("POST", "/claim", body.Value, cancellationToken);
            return r.Ok ? PlaifulResult<WalletClaim>.Success(new WalletClaim((string)body.Value["quest_id"], r.Value as JObject), r.Status) : r.AsFailure<WalletClaim>();
        }

        /// <summary>
        /// <c>POST /game/wallet/spend</c> with the request's idempotency key: a retry never charges twice
        /// (<see cref="WalletSpend.AlreadyRecorded"/>). <see cref="PlaifulErrorCode.Insufficient"/> (<c>402</c>) when the
        /// balance is short: nothing was spent.
        /// </summary>
        public async Task<PlaifulResult<WalletSpend>> SpendAsync(WalletSpendRequest spend, CancellationToken cancellationToken = default)
        {
            var body = WalletRequests.Spend(spend);
            if (!body.Ok) return body.AsFailure<WalletSpend>();
            var r = await Send("POST", "/spend", body.Value, cancellationToken);
            return r.Ok ? PlaifulResult<WalletSpend>.Success(new WalletSpend(spend.IdempotencyKey, r.Value as JObject), r.Status) : r.AsFailure<WalletSpend>();
        }

        /// <summary>
        /// <c>POST /game/wallet/report</c> (wallet "game"): records the player's own earning and spending for MIDAS, 1 to
        /// 100 entries, each once by its key. <c>400 bad_entries</c> lists the problems (<see cref="WalletErrors.Problems"/>).
        /// </summary>
        public async Task<PlaifulResult<WalletReport>> ReportAsync(IEnumerable<WalletReportEntry> entries, CancellationToken cancellationToken = default)
        {
            var body = WalletRequests.Report(entries);
            if (!body.Ok) return body.AsFailure<WalletReport>();
            var r = await Send("POST", "/report", body.Value, cancellationToken);
            var o = r.Value as JObject;
            return r.Ok ? PlaifulResult<WalletReport>.Success(new WalletReport(JsonRead.Int(o, "recorded"), JsonRead.Int(o, "duplicates")), r.Status) : r.AsFailure<WalletReport>();
        }

        private Task<PlaifulResult<JToken>> Send(string method, string path, JToken body, CancellationToken cancellationToken)
        {
            if (_root == null)
            {
                return Task.FromResult(PlaifulResult<JToken>.Failure(PlaifulError.NotConfigured("No apiBaseUrl is configured for this environment: open Window > Plaiful and write the config.")));
            }

            return _api.SendJsonAsync(method, _root + path, body, AuthMode.Required, method == "GET" ? null : WriteRetry, cancellationToken);
        }
    }
}
