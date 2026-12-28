using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>
    /// <c>Plaiful.Player</c>: the signed-in player's profile and creations on the product's own gateway. Every call
    /// completes on the main thread and reports failures in its result: <see cref="PlaifulError.IsNotApproved"/>
    /// (<c>403 not_approved</c>) means the account isn't on the product's access list (show the access screen;
    /// don't retry unchanged or make a new identity).
    /// </summary>
    public sealed class PlayerClient
    {
        private readonly ApiClient _api;
        private readonly string _apiBaseUrl;

        /// <summary>Creates the client.</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="settings">The environment's settings (gateway, product, Firebase project).</param>
        /// <param name="uid">The signed-in uid, checked against each profile reply.</param>
        public PlayerClient(ApiClient api, EnvironmentConfig settings, Func<string> uid)
            : this(api, settings, uid, null)
        {
        }

        /// <summary>Creates the client with the player's state (<c>Plaiful</c> passes the one <c>Plaiful.PlayerState</c> is).</summary>
        /// <param name="api">Sends requests with the player's token.</param>
        /// <param name="settings">The environment's settings (gateway, product, Firebase project).</param>
        /// <param name="uid">The signed-in uid, checked against each profile reply.</param>
        /// <param name="state">The player's state; null makes one with nothing kept on the device.</param>
        public PlayerClient(ApiClient api, EnvironmentConfig settings, Func<string> uid, PlayerStateClient state)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            settings = settings ?? new EnvironmentConfig();
            _apiBaseUrl = settings.apiBaseUrl;
            Profiles = new ProfileClient(api, settings.apiBaseUrl, uid, settings.productId, settings.firebase?.projectId);
            State = state ?? new PlayerStateClient(new PlayerStateStore(new PlayerStateRestClient(api, settings.apiBaseUrl), uid, settings.productId, new PlayerStateOptions
            {
                Delay = MainThreadDispatcher.Delay,
                Resume = async () => await MainThreadDispatcher.SwitchToMainThread(),
            }));
        }

        /// <summary>The profile client underneath (its calls complete on whatever thread the network did).</summary>
        public ProfileClient Profiles { get; }

        /// <summary>The player's state in the sections the game declares: the same client as <c>Plaiful.PlayerState</c>.</summary>
        public PlayerStateClient State { get; }

        /// <summary>The player's profile. A first-time player fails with <see cref="PlaifulErrorCode.NotFound"/>.</summary>
        public Task<PlaifulResult<PlayerProfile>> LoadAsync(CancellationToken cancellationToken = default)
        {
            return Main(Profiles.LoadAsync(cancellationToken));
        }

        /// <summary>Creates the profile, or returns it when it exists (never overwrites).</summary>
        public Task<PlaifulResult<PlayerProfile>> CreateAsync(ProfileFields initial = null, CancellationToken cancellationToken = default)
        {
            return Main(Profiles.CreateAsync(initial, cancellationToken));
        }

        /// <summary>Loads the profile, creating it on a first login (only for <c>404 profile_not_found</c>).</summary>
        public Task<PlaifulResult<PlayerProfile>> LoadOrCreateAsync(ProfileFields initial = null, CancellationToken cancellationToken = default)
        {
            return Main(Profiles.LoadOrCreateAsync(initial, cancellationToken));
        }

        /// <summary>
        /// Saves fields against <paramref name="expectedVersion"/>. <see cref="PlaifulErrorCode.Conflict"/>: another save
        /// won; reload, don't overwrite. Prefer <see cref="CreateSaver"/> for saves during play.
        /// </summary>
        public Task<PlaifulResult<PlayerProfile>> SaveAsync(long expectedVersion, ProfileFields fields, CancellationToken cancellationToken = default)
        {
            return Main(Profiles.SaveAsync(expectedVersion, fields, cancellationToken));
        }

        /// <summary>
        /// A debounced saver for <paramref name="profile"/>: call <see cref="ProfileSaver.Change"/> as the game changes,
        /// and it saves at most one request at a time, on the main thread's timer. Stop it when the player signs out.
        /// </summary>
        public ProfileSaver CreateSaver(PlayerProfile profile, TimeSpan? debounce = null)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var options = new ProfileSaverOptions { Delay = MainThreadDispatcher.Delay };
            if (debounce.HasValue) options.Debounce = debounce.Value;
            return new ProfileSaver(profile, Profiles, options);
        }

        /// <summary>The player's creations in <paramref name="collection"/> (the collection must be enabled for the product).</summary>
        /// <exception cref="ArgumentException"><paramref name="collection"/> isn't a valid collection name.</exception>
        public PlayerCreations Creations(string collection)
        {
            return new PlayerCreations(new CreationsClient(_api, _apiBaseUrl, collection));
        }

        internal static async Task<T> Main<T>(Task<T> task)
        {
            var r = await task;
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }
    }

    /// <summary>A player's creations in one collection, completing on the main thread. See <see cref="CreationsClient"/>.</summary>
    public sealed class PlayerCreations
    {
        /// <summary>Wraps a client.</summary>
        public PlayerCreations(CreationsClient client)
        {
            Client = client ?? throw new ArgumentNullException(nameof(client));
        }

        /// <summary>The client underneath.</summary>
        public CreationsClient Client { get; }

        /// <summary>The collection's name.</summary>
        public string Collection => Client.Collection;

        /// <summary>A new creation id.</summary>
        public static string NewId(string prefix = "c_")
        {
            return CreationsClient.NewId(prefix);
        }

        /// <summary>Every summary, newest first.</summary>
        public Task<PlaifulResult<IReadOnlyList<CreationSummary>>> ListAsync(CancellationToken cancellationToken = default)
        {
            return PlayerClient.Main(Client.ListAsync(cancellationToken));
        }

        /// <summary>One creation with its data.</summary>
        public Task<PlaifulResult<Creation>> GetAsync(string creationId, CancellationToken cancellationToken = default)
        {
            return PlayerClient.Main(Client.GetAsync(creationId, cancellationToken));
        }

        /// <summary>Creates a creation.</summary>
        public Task<PlaifulResult<Creation>> CreateAsync(string creationId, CreationBody body, CancellationToken cancellationToken = default)
        {
            return PlayerClient.Main(Client.CreateAsync(creationId, body, cancellationToken));
        }

        /// <summary>Replaces a creation at <paramref name="expectedVersion"/>.</summary>
        public Task<PlaifulResult<Creation>> ReplaceAsync(string creationId, long expectedVersion, CreationBody body, CancellationToken cancellationToken = default)
        {
            return PlayerClient.Main(Client.ReplaceAsync(creationId, expectedVersion, body, cancellationToken));
        }

        /// <summary>Deletes a creation at <paramref name="expectedVersion"/>.</summary>
        public Task<PlaifulResult<bool>> DeleteAsync(string creationId, long expectedVersion, CancellationToken cancellationToken = default)
        {
            return PlayerClient.Main(Client.DeleteAsync(creationId, expectedVersion, cancellationToken));
        }
    }
}
