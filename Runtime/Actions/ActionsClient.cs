using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.Actions</c>. Every one is optional.</summary>
    public sealed class ActionsClientOptions
    {
        /// <summary>Where unanswered request ids are kept between runs. Defaults to a file in <c>{persistentDataPath}/Plaiful/PlayerState</c>.</summary>
        public IKeptJsonStore RequestStore { get; set; }

        /// <summary>How long an unanswered run's request id is reused by a run of the same action with the same inputs. Default 24 hours.</summary>
        public TimeSpan ReuseFor { get; set; } = TimeSpan.FromHours(24);
    }

    /// <summary>
    /// <c>Plaiful.Actions</c>: the game's declared actions (craft, fuse, buy, socket…). The client says which action and
    /// its inputs; the server checks the player can, sets the price from MIDAS, applies every change at once and exactly
    /// once, and answers with what changed. The answer is already applied to <c>Plaiful.PlayerState</c> and
    /// <c>Plaiful.Wallet</c> when <see cref="RunAsync"/> completes. Each run carries a request id kept on the device
    /// until the server answers, so running it again after no answer replays the stored result instead of charging
    /// twice. An action never runs offline and never applies before the server answers. Completes on the main thread.
    /// </summary>
    /// <example>
    /// <code>
    /// var r = await Plaiful.Actions.RunAsync("craft.start", new Dictionary&lt;string, object&gt; { ["blueprint"] = id });
    /// if (r.Ok) ShowCrafting(Plaiful.PlayerState.Get&lt;Workshop&gt;("workshop"));
    /// else switch (PlayerStateErrors.KindOf(r.Error))
    /// {
    ///     case PlayerStateErrorKind.Insufficient: ShowNotEnough(PlayerStateErrors.Shortfall(r.Error)); break;
    ///     case PlayerStateErrorKind.PreconditionFailed: ShowCantYet(PlayerStateErrors.FailedChecks(r.Error)); break;
    ///     case PlayerStateErrorKind.Unavailable: ShowRetry(); break;   // running it again is safe
    /// }
    /// </code>
    /// </example>
    public sealed class ActionsClient
    {
        /// <summary>Creates the client.</summary>
        /// <param name="store">The player's state the answers are applied to.</param>
        /// <param name="uid">The signed-in uid.</param>
        /// <param name="options">Optional settings.</param>
        public ActionsClient(PlayerStateStore store, Func<string> uid, ActionsClientOptions options = null)
        {
            options = options ?? new ActionsClientOptions();
            Runner = new ActionRunner(store, options.RequestStore, uid, new ActionRunnerOptions { ReuseFor = options.ReuseFor });
        }

        /// <summary>The runner underneath.</summary>
        public ActionRunner Runner { get; }

        /// <summary>The runs whose answer hasn't come (their request ids are reused by a retry).</summary>
        public IReadOnlyList<PendingAction> Pending => Runner.Pending;

        /// <summary>
        /// <c>POST /game/actions/{action_id}</c> with <paramref name="inputs"/> (a <c>Dictionary&lt;string, object&gt;</c>, a
        /// <c>JObject</c> or a class). <paramref name="requestId"/>: one per intent, reused on retries; null reuses an
        /// unanswered run's id for the same action and inputs, else makes one. The result's sections, records,
        /// progression and balances are already applied. Refusals: <see cref="PlayerStateErrors.KindOf"/>.
        /// </summary>
        public async Task<PlaifulResult<ActionResult>> RunAsync(string actionId, object inputs = null, string requestId = null, CancellationToken cancellationToken = default)
        {
            var r = await Runner.RunAsync(actionId, inputs, requestId, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>Forgets an unanswered run's request id (the next run of that action and inputs gets a new one).</summary>
        public bool Forget(string requestId)
        {
            return Runner.Forget(requestId);
        }
    }
}
