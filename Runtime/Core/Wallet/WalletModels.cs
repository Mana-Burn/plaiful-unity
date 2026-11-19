using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Where a game's balances live: its MIDAS declaration's <c>wallet</c>.</summary>
    public static class WalletOptions
    {
        /// <summary>Plaiful keeps the balances: read them, claim quests, spend (<c>/game/wallet</c>, <c>claim</c>, <c>spend</c>, <c>history</c>).</summary>
        public const string Platform = "platform";

        /// <summary>The game keeps the balances and reports each change (<c>/game/wallet/report</c>).</summary>
        public const string Game = "game";

        /// <summary>The game keeps them alone: no wallet routes.</summary>
        public const string None = "none";
    }

    /// <summary>The wallet's server error codes (<see cref="PlaifulError.ServerCode"/>), and helpers to read them.</summary>
    public static class WalletErrors
    {
        /// <summary><c>409</c>: the declaration doesn't say wallet "platform" (balances, claim, spend, history aren't open).</summary>
        public const string WalletNotPlatform = "wallet_not_platform";

        /// <summary><c>409</c>: the declaration doesn't say wallet "game" (report isn't open).</summary>
        public const string WalletNotGame = "wallet_not_game";

        /// <summary><c>409</c>: the quest is switched off, rejected or retired: it pays nothing.</summary>
        public const string NotLive = "not_live";

        /// <summary><c>409</c>: the game prices no kinds yet (MIDAS quest pricing).</summary>
        public const string NotPriced = "not_priced";

        /// <summary><c>409</c>: the product has no economy tables (add the Economy &amp; progression package).</summary>
        public const string NoEconomyTables = "no_economy_tables";

        /// <summary><c>402</c>: not enough to spend; nothing was spent.</summary>
        public const string Insufficient = "insufficient";

        /// <summary><c>404</c>: the product has no such quest.</summary>
        public const string NoQuest = "no_quest";

        /// <summary><c>404</c>: the product isn't in the registry.</summary>
        public const string NoProduct = "no_product";

        /// <summary><c>503</c>: the product's gateway isn't set up for the wallet in this environment (no game Firebase project).</summary>
        public const string Unconfigured = "wallet_unconfigured";

        /// <summary><c>400</c>: not one of the game's kinds.</summary>
        public const string BadKind = "bad_kind";

        /// <summary><c>400</c>: that kind only builds up.</summary>
        public const string NotSpendable = "not_spendable";

        /// <summary><c>400</c>: an amount that isn't a whole number above 0.</summary>
        public const string BadAmount = "bad_amount";

        /// <summary><c>400</c>: a report's entries were refused; <see cref="Problems"/> says which.</summary>
        public const string BadEntries = "bad_entries";

        /// <summary>The SDK refused to send a request as built (nothing was sent).</summary>
        public const string InvalidRequest = "invalid_request";

        /// <summary>True for a <c>409</c> that means the declaration's wallet option isn't the one this call needs.</summary>
        public static bool IsWrongWalletOption(PlaifulError error)
        {
            return error != null && error.Code == PlaifulErrorCode.Conflict && (error.ServerCode == WalletNotPlatform || error.ServerCode == WalletNotGame);
        }

        /// <summary>True for <c>402 insufficient</c>.</summary>
        public static bool IsInsufficient(PlaifulError error)
        {
            return error != null && (error.Code == PlaifulErrorCode.Insufficient || error.ServerCode == Insufficient);
        }

        /// <summary>The problems listed with <c>400 bad_entries</c> (one line per bad entry), or an empty list.</summary>
        public static IReadOnlyList<string> Problems(PlaifulError error)
        {
            return JsonRead.StrList(error?.Details, "problems");
        }

        internal static PlaifulError Invalid(string message)
        {
            return new PlaifulError(PlaifulErrorCode.BadRequest, 0, InvalidRequest, message);
        }
    }

    /// <summary>One of the game's kinds of value (scrap, ore, reputation...).</summary>
    public sealed class WalletKind
    {
        /// <summary>Creates one.</summary>
        public WalletKind(string id, string label, bool spendable)
        {
            Id = id;
            Label = label ?? id;
            Spendable = spendable;
        }

        /// <summary>The kind's id.</summary>
        public string Id { get; }

        /// <summary>Its name for players.</summary>
        public string Label { get; }

        /// <summary>False for a kind that only builds up (it can't be spent).</summary>
        public bool Spendable { get; }

        internal static List<WalletKind> ReadList(JToken token)
        {
            var list = new List<WalletKind>();
            if (!(token is JArray a)) return list;
            foreach (var t in a)
            {
                var id = JsonRead.Str(t, "id");
                if (!string.IsNullOrEmpty(id)) list.Add(new WalletKind(id, JsonRead.Str(t, "label"), JsonRead.Bool(t, "spendable", true)));
            }

            return list;
        }
    }

    /// <summary>A player's balances, as the server keeps them. Show these; never keep your own copy as the truth.</summary>
    public sealed class WalletBalances
    {
        /// <summary>Creates one.</summary>
        public WalletBalances(IReadOnlyList<WalletKind> kinds, IReadOnlyDictionary<string, long> balances)
        {
            Kinds = kinds ?? Array.Empty<WalletKind>();
            Balances = balances ?? new Dictionary<string, long>();
        }

        /// <summary>The game's kinds (only on <c>GET /game/wallet</c>; empty on the balances a claim or spend returns).</summary>
        public IReadOnlyList<WalletKind> Kinds { get; }

        /// <summary>The balance in each kind.</summary>
        public IReadOnlyDictionary<string, long> Balances { get; }

        /// <summary>The balance in <paramref name="kind"/> (0 when there's none).</summary>
        public long this[string kind] => kind != null && Balances.TryGetValue(kind, out var v) ? v : 0;

        /// <inheritdoc />
        public override string ToString()
        {
            return string.Join(", ", Balances.Select(kv => kv.Key + " " + kv.Value));
        }

        internal static WalletBalances Read(JToken body)
        {
            return new WalletBalances(WalletKind.ReadList((body as JObject)?["kinds"]), JsonRead.LongMap((body as JObject)?["balances"]));
        }
    }

    /// <summary>One change in the player's ledger (<c>/game/wallet/history</c>), newest first.</summary>
    public sealed class WalletEntry
    {
        internal WalletEntry(JObject o)
        {
            Kind = JsonRead.Str(o, "kind");
            Delta = JsonRead.Long(o, "delta") ?? 0;
            Reason = JsonRead.Str(o, "reason");
            Timestamp = JsonRead.Str(o, "ts");
            SourceType = JsonRead.Str(o, "source_type");
            SourceId = JsonRead.Str(o, "source_id");
        }

        /// <summary>The kind.</summary>
        public string Kind { get; }

        /// <summary>Positive for earning, negative for spending.</summary>
        public long Delta { get; }

        /// <summary>What it was for (<c>grant.quest</c>, <c>spend.shop</c>).</summary>
        public string Reason { get; }

        /// <summary>When (ISO 8601).</summary>
        public string Timestamp { get; }

        /// <summary>What paid it (<c>quest</c>, <c>item</c>), or null.</summary>
        public string SourceType { get; }

        /// <summary>The quest or item id, or null.</summary>
        public string SourceId { get; }
    }

    /// <summary>What a quest claim paid (<c>POST /game/wallet/claim</c>).</summary>
    public sealed class WalletClaim
    {
        internal WalletClaim(string questId, JObject o)
        {
            QuestId = questId;
            Granted = JsonRead.LongMap(o?["granted"]);
            AlreadyClaimed = JsonRead.Bool(o, "already_claimed");
            var next = JsonRead.Num(o, "next_after_s");
            NextAfter = next.HasValue ? TimeSpan.FromSeconds(next.Value) : (TimeSpan?)null;
            Balances = new WalletBalances(null, JsonRead.LongMap(o?["balances"]));
        }

        /// <summary>The quest claimed.</summary>
        public string QuestId { get; }

        /// <summary>What this claim paid, per kind (empty when it was already claimed).</summary>
        public IReadOnlyDictionary<string, long> Granted { get; }

        /// <summary>True when the quest was paid before (or a repeatable quest's cooldown isn't over): nothing paid now.</summary>
        public bool AlreadyClaimed { get; }

        /// <summary>For a repeatable quest past its pace: how long until it pays again, or null.</summary>
        public TimeSpan? NextAfter { get; }

        /// <summary>The balances after the claim.</summary>
        public WalletBalances Balances { get; }
    }

    /// <summary>What a spend took (<c>POST /game/wallet/spend</c>).</summary>
    public sealed class WalletSpend
    {
        internal WalletSpend(string idempotencyKey, JObject o)
        {
            IdempotencyKey = idempotencyKey;
            Spent = JsonRead.LongMap(o?["spent"]);
            AlreadyRecorded = JsonRead.Bool(o, "already_recorded");
            Balances = new WalletBalances(null, JsonRead.LongMap(o?["balances"]));
        }

        /// <summary>The key the spend was sent with (keep it with the purchase).</summary>
        public string IdempotencyKey { get; }

        /// <summary>What this call took, per kind (empty when the key was spent before).</summary>
        public IReadOnlyDictionary<string, long> Spent { get; }

        /// <summary>True when a spend with this key was recorded before: the purchase is done; nothing was taken now.</summary>
        public bool AlreadyRecorded { get; }

        /// <summary>The balances after the spend.</summary>
        public WalletBalances Balances { get; }
    }

    /// <summary>A spend: what, how much, and the key that keeps a retry from charging twice.</summary>
    public sealed class WalletSpendRequest
    {
        /// <summary>Creates one. Leave <paramref name="idempotencyKey"/> null for a new key (keep it with the purchase to retry).</summary>
        public WalletSpendRequest(string kind, long amount, string reason = null, string idempotencyKey = null, string itemId = null)
        {
            Kind = kind;
            Amount = amount;
            Reason = reason;
            IdempotencyKey = idempotencyKey ?? WalletKeys.New("sp_");
            ItemId = itemId;
        }

        /// <summary>A spendable kind.</summary>
        public string Kind { get; }

        /// <summary>A whole number above 0.</summary>
        public long Amount { get; }

        /// <summary>What it was for (<c>shop</c>, <c>craft</c>): recorded as <c>spend.{reason}</c>. Null: <c>spend.item</c>.</summary>
        public string Reason { get; }

        /// <summary>One per purchase (up to 100 letters, digits and <c>: _ . # -</c>): a retry with it never charges twice.</summary>
        public string IdempotencyKey { get; }

        /// <summary>The item bought, or null.</summary>
        public string ItemId { get; }
    }

    /// <summary>One earn or spend the game reports (wallet "game").</summary>
    public sealed class WalletReportEntry
    {
        /// <summary>Creates one. Leave <paramref name="idempotencyKey"/> null for a new key.</summary>
        public WalletReportEntry(string kind, double delta, string reason, string idempotencyKey = null, string sourceId = null)
        {
            Kind = kind;
            Delta = delta;
            Reason = reason;
            IdempotencyKey = idempotencyKey ?? WalletKeys.New("rp_");
            SourceId = sourceId;
        }

        /// <summary>One of the game's kinds.</summary>
        public string Kind { get; }

        /// <summary>Positive to earn, negative to spend; not 0.</summary>
        public double Delta { get; }

        /// <summary>Dot-namespaced: <c>grant.quest</c>, <c>spend.shop</c> (<c>grant</c>, <c>spend</c>, <c>refund</c>, <c>purchase</c>, <c>accrual</c>).</summary>
        public string Reason { get; }

        /// <summary>One per change: sending a batch again records nothing twice.</summary>
        public string IdempotencyKey { get; }

        /// <summary>What it came from (a quest, a shop), or null.</summary>
        public string SourceId { get; }

        internal JObject ToJson()
        {
            var o = new JObject { ["kind"] = Kind, ["delta"] = Delta, ["reason"] = Reason, ["idempotency_key"] = IdempotencyKey };
            if (!string.IsNullOrEmpty(SourceId)) o["source_id"] = SourceId;
            return o;
        }

        internal static WalletReportEntry FromJson(JObject o)
        {
            return new WalletReportEntry(JsonRead.Str(o, "kind"), JsonRead.Num(o, "delta") ?? 0, JsonRead.Str(o, "reason"), JsonRead.Str(o, "idempotency_key") ?? string.Empty, JsonRead.Str(o, "source_id"));
        }
    }

    /// <summary>What a report recorded (<c>POST /game/wallet/report</c>).</summary>
    public sealed class WalletReport
    {
        /// <summary>Creates one.</summary>
        public WalletReport(int recorded, int duplicates)
        {
            Recorded = recorded;
            Duplicates = duplicates;
        }

        /// <summary>Entries recorded now.</summary>
        public int Recorded { get; }

        /// <summary>Entries whose key was recorded before (nothing recorded twice).</summary>
        public int Duplicates { get; }
    }

    /// <summary>Idempotency keys.</summary>
    public static class WalletKeys
    {
        /// <summary>A new key: <paramref name="prefix"/>, the time and 80 random bits (letters, digits, <c>_</c> and <c>-</c>).</summary>
        public static string New(string prefix = "k_")
        {
            return CreationsClient.NewId(prefix);
        }
    }
}
