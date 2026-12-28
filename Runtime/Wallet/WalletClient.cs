using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.Wallet</c>. Every one is optional.</summary>
    public sealed class WalletClientOptions
    {
        /// <summary>Where kept claims and reports live. Defaults to a file in <c>{persistentDataPath}/Plaiful/Wallet</c>.</summary>
        public IWalletOutboxStore OutboxStore { get; set; }

        /// <summary>The most items the outbox keeps. Default 500.</summary>
        public int MaxOutboxItems { get; set; } = 500;

        /// <summary>Send kept items after sign-in, when the player changes, when one is queued, and when the app regains focus. Default true.</summary>
        public bool AutoFlush { get; set; } = true;
    }

    /// <summary>
    /// <c>Plaiful.Wallet</c>: the game's wallet on the product's own gateway, per its MIDAS declaration's <c>wallet</c>.
    /// With <c>"platform"</c> Plaiful keeps balances: <see cref="GetAsync"/>, <see cref="GetHistoryAsync"/>,
    /// <see cref="ClaimAsync"/> (pay a completed quest, once) and <see cref="SpendAsync(string, long, string, string, string, CancellationToken)"/>
    /// (402 when short). With <c>"game"</c> the game keeps them and reports: <see cref="ReportAsync"/>. The other routes
    /// answer <c>409</c> (<see cref="WalletErrors.IsWrongWalletOption"/>) until the declaration picks their option.
    /// Played offline? <see cref="QueueClaim"/> and <see cref="QueueReport"/> keep the call on disk and send it when they
    /// can. Every call completes, and every event is raised, on the main thread.
    /// </summary>
    /// <example>
    /// <code>
    /// var paid = await Plaiful.Wallet.ClaimAsync(quest.QuestId);              // after quest-resolution
    /// if (paid.Ok) ShowGrant(paid.Value.Granted, paid.Value.Balances);
    /// var bought = await Plaiful.Wallet.SpendAsync("scrap", 30, "shop");      // a new idempotency key per purchase
    /// if (!bought.Ok &amp;&amp; WalletErrors.IsInsufficient(bought.Error)) ShowNotEnough();
    /// </code>
    /// </example>
    public sealed class WalletClient : IDisposable
    {
        private readonly WalletClientOptions _options;
        private readonly Func<string> _uid;
        private bool _disposed;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="settings">The environment's settings (<c>apiBaseUrl</c>).</param>
        /// <param name="uid">The signed-in uid (the outbox keeps items per player).</param>
        /// <param name="options">Optional settings.</param>
        public WalletClient(ApiClient api, EnvironmentConfig settings, Func<string> uid, WalletClientOptions options = null)
        {
            settings = settings ?? new EnvironmentConfig();
            _options = options ?? new WalletClientOptions();
            _uid = uid ?? (() => null);
            Rest = new WalletRestClient(api, settings.apiBaseUrl);
            Outbox = new WalletOutbox(Rest, _options.OutboxStore ?? new MemoryWalletOutboxStore(), _uid, new WalletOutboxOptions
            {
                MaxItems = _options.MaxOutboxItems,
                Resume = async () => await MainThreadDispatcher.SwitchToMainThread(),
            });
            Outbox.Claimed += (item, claim) =>
            {
                Raise(BalancesChanged, claim.Balances);
                Raise(QueuedClaimPaid, claim);
            };
            Outbox.Dropped += (item, error) => Raise(QueuedItemDropped, item, error);
            Application.focusChanged += OnFocusChanged;
        }

        /// <summary>The balances changed (after a read, a claim, a spend, or a kept claim paid).</summary>
        public event Action<WalletBalances> BalancesChanged;

        /// <summary>A kept claim was paid (or had been already).</summary>
        public event Action<WalletClaim> QueuedClaimPaid;

        /// <summary>The server refused a kept claim or report for good; it's removed.</summary>
        public event Action<WalletOutboxItem, PlaifulError> QueuedItemDropped;

        /// <summary>The REST client underneath (its calls complete on whatever thread the network did).</summary>
        public WalletRestClient Rest { get; }

        /// <summary>The kept claims and reports.</summary>
        public WalletOutbox Outbox { get; }

        /// <summary><c>GET /game/wallet</c>: the game's kinds and the player's balances (wallet "platform").</summary>
        public async Task<PlaifulResult<WalletBalances>> GetAsync(CancellationToken cancellationToken = default)
        {
            var r = await Main(Rest.GetAsync(cancellationToken));
            if (r.Ok) Raise(BalancesChanged, r.Value);
            return r;
        }

        /// <summary><c>GET /game/wallet/history</c>: recent earning and spending, newest first.</summary>
        public Task<PlaifulResult<IReadOnlyList<WalletEntry>>> GetHistoryAsync(int? limit = null, CancellationToken cancellationToken = default)
        {
            return Main(Rest.GetHistoryAsync(limit, cancellationToken));
        }

        /// <summary>
        /// <c>POST /game/wallet/claim</c>: pay a completed quest (and its completed bonus objectives), once per player. A
        /// second claim pays nothing (<c>AlreadyClaimed</c>). Call it after <c>quest-resolution</c>.
        /// </summary>
        public async Task<PlaifulResult<WalletClaim>> ClaimAsync(string questId, string instanceId = null, IEnumerable<string> bonus = null, CancellationToken cancellationToken = default)
        {
            var r = await Main(Rest.ClaimAsync(questId, instanceId, bonus, cancellationToken));
            if (r.Ok) Raise(BalancesChanged, r.Value.Balances);
            return r;
        }

        /// <summary>
        /// <c>POST /game/wallet/spend</c>. Leave <paramref name="idempotencyKey"/> null for a new one, or pass the key kept
        /// with the purchase to retry it (never charged twice). <see cref="WalletErrors.IsInsufficient"/>: not enough.
        /// </summary>
        public Task<PlaifulResult<WalletSpend>> SpendAsync(string kind, long amount, string reason = null, string idempotencyKey = null, string itemId = null, CancellationToken cancellationToken = default)
        {
            return SpendAsync(new WalletSpendRequest(kind, amount, reason, idempotencyKey, itemId), cancellationToken);
        }

        /// <summary><c>POST /game/wallet/spend</c> for a prepared request (keep it to retry with the same key).</summary>
        public async Task<PlaifulResult<WalletSpend>> SpendAsync(WalletSpendRequest spend, CancellationToken cancellationToken = default)
        {
            var r = await Main(Rest.SpendAsync(spend, cancellationToken));
            if (r.Ok) Raise(BalancesChanged, r.Value.Balances);
            return r;
        }

        /// <summary><c>POST /game/wallet/report</c> (wallet "game"): the player's own earning and spending, for MIDAS.</summary>
        public Task<PlaifulResult<WalletReport>> ReportAsync(IEnumerable<WalletReportEntry> entries, CancellationToken cancellationToken = default)
        {
            return Main(Rest.ReportAsync(entries, cancellationToken));
        }

        /// <summary>
        /// Keeps a quest claim on disk and sends it when it can (now, if online): for a quest finished offline, or a
        /// claim that got no answer. <see cref="QueuedClaimPaid"/> says when it's paid. Call it from the main thread.
        /// </summary>
        /// <exception cref="InvalidOperationException">Called off the main thread.</exception>
        public PlaifulResult<string> QueueClaim(string questId, string instanceId = null, IEnumerable<string> bonus = null)
        {
            RequireMain();
            var r = Outbox.QueueClaim(questId, instanceId, bonus);
            if (r.Ok) FlushSoon();
            return r;
        }

        /// <summary>Keeps earning and spending (wallet "game") on disk and sends it when it can. Call it from the main thread.</summary>
        /// <exception cref="InvalidOperationException">Called off the main thread.</exception>
        public PlaifulResult<string> QueueReport(IEnumerable<WalletReportEntry> entries)
        {
            RequireMain();
            var r = Outbox.QueueReport(entries);
            if (r.Ok) FlushSoon();
            return r;
        }

        /// <summary>Sends the signed-in player's kept claims and reports now.</summary>
        public async Task<WalletFlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var r = await Outbox.FlushAsync(cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>The signed-in player changed: send the new player's kept items. <c>Plaiful</c> calls it.</summary>
        public void OnUserChanged(string uid)
        {
            if (!string.IsNullOrEmpty(uid)) FlushSoon();
        }

        /// <summary>Sends kept items in the background when there are some for the signed-in player.</summary>
        public void FlushSoon()
        {
            if (_disposed || !_options.AutoFlush) return;
            if (!MainThreadDispatcher.IsMainThread)
            {
                MainThreadDispatcher.Post(FlushSoon);
                return;
            }

            var uid = _uid();
            if (string.IsNullOrEmpty(uid) || Outbox.Count == 0) return;
            foreach (var item in Outbox.Items)
            {
                if (item.Uid != uid) continue;
                _ = Background();
                return;
            }
        }

        /// <summary>
        /// Balances the server sent with another answer (an action's price, an attempt's or a commit's grant): raises
        /// <see cref="BalancesChanged"/> on the main thread. <c>Plaiful</c> wires it to the player state.
        /// </summary>
        internal void ApplyBalances(IReadOnlyDictionary<string, long> balances)
        {
            if (_disposed || balances == null || balances.Count == 0) return;
            var copy = new WalletBalances(null, new Dictionary<string, long>(balances.ToDictionary(kv => kv.Key, kv => kv.Value), StringComparer.Ordinal));
            if (MainThreadDispatcher.IsMainThread) Raise(BalancesChanged, copy);
            else MainThreadDispatcher.Post(() => Raise(BalancesChanged, copy));
        }

        /// <summary>Stops listening to the app's focus. Kept items stay on disk.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Application.focusChanged -= OnFocusChanged;
        }

        private async Task Background()
        {
            try
            {
                var r = await FlushAsync();
                if (r.StoppedBy != null && !r.StoppedBy.IsTransient) PlaifulLog.Info("Wallet outbox: " + r.Remaining + " kept (" + r.StoppedBy + ").");
            }
            catch (Exception e)
            {
                PlaifulLog.Error("Wallet outbox flush failed: " + e);
            }
        }

        private void OnFocusChanged(bool focused)
        {
            if (focused) FlushSoon();
        }

        private static void RequireMain()
        {
            if (!MainThreadDispatcher.IsMainThread) throw new InvalidOperationException("Call Plaiful.Wallet's queue methods from the main thread.");
        }

        private static async Task<T> Main<T>(Task<T> task)
        {
            var r = await task;
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        private static void Raise<T>(Action<T> handler, T arg)
        {
            if (handler == null) return;
            foreach (Action<T> h in handler.GetInvocationList())
            {
                try
                {
                    h(arg);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("A wallet handler threw: " + e);
                }
            }
        }

        private static void Raise<TA, TB>(Action<TA, TB> handler, TA a, TB b)
        {
            if (handler == null) return;
            foreach (Action<TA, TB> h in handler.GetInvocationList())
            {
                try
                {
                    h(a, b);
                }
                catch (Exception e)
                {
                    PlaifulLog.Error("A wallet handler threw: " + e);
                }
            }
        }
    }
}
