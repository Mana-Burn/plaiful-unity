using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>How <see cref="Plaiful.StartAsync"/> signs the player in.</summary>
    public enum PlaifulSignIn
    {
        /// <summary>
        /// Play first: restore the player saved on this device, or sign a new anonymous player in (no screen). Link
        /// Google or Apple later with <see cref="Plaiful.Auth"/>; the uid stays the same. The default.
        /// </summary>
        Anonymous,

        /// <summary>Restore the player saved on this device; sign nobody in when there is none (the game shows its sign-in).</summary>
        RestoreOnly,

        /// <summary>Don't sign anyone in at start.</summary>
        None,
    }

    /// <summary>What <see cref="Plaiful.StartAsync"/> starts with. Every setting is optional.</summary>
    public sealed class PlaifulStartOptions
    {
        /// <summary>The config to use. Defaults to <see cref="PlaifulConfig.Load"/> (the asset in <c>Resources</c>).</summary>
        public PlaifulConfig Config { get; set; }

        /// <summary>The environment to talk to. Defaults to the config's <see cref="PlaifulConfig.BuildEnvironment"/>.</summary>
        public PlaifulEnvironment? Environment { get; set; }

        /// <summary>
        /// The game's own token provider (its own sign-in). When set, the SDK's sign-in isn't used:
        /// <see cref="Plaiful.Auth"/> has no provider. Can also be set later through <see cref="Plaiful.TokenProvider"/>.
        /// </summary>
        public ITokenProvider TokenProvider { get; set; }

        /// <summary>How the SDK's own sign-in starts. Default <see cref="PlaifulSignIn.Anonymous"/> (play first).</summary>
        public PlaifulSignIn SignIn { get; set; } = PlaifulSignIn.Anonymous;

        /// <summary>Where the player's session is kept. Defaults to <see cref="PlayerPrefsSessionStore"/>.</summary>
        public ISessionStore SessionStore { get; set; }

        /// <summary>The SDK's sign-in provider, replacing the platform's default (tests, custom Firebase setups).</summary>
        public IPlaifulAuth AuthProvider { get; set; }

        /// <summary>Analytics settings. Analytics runs when the environment has an ingest URL and key.</summary>
        public AnalyticsClientOptions Analytics { get; set; }

        /// <summary>The transport. Defaults to <see cref="UnityHttp"/>; tests pass a fake.</summary>
        public IHttp Http { get; set; }

        /// <summary>
        /// The disk cache folder: asset files, and the kept records and OVID map. Defaults to
        /// <c>{persistentDataPath}/Plaiful/AssetCache</c>.
        /// </summary>
        public string CacheDirectory { get; set; }

        /// <summary>The disk cache's size cap (assets, records and the map together; least recently used goes first).</summary>
        public long CacheMaxBytes { get; set; } = DiskCache.DefaultMaxBytes;

        /// <summary>Paging and caching for <see cref="Plaiful.Content"/> (page size, the age a copy with no ETag is used for).</summary>
        public ContentReaderOptions Content { get; set; }

        /// <summary>The live socket's settings (<see cref="Plaiful.Live"/>); <c>ConnectOnStart</c> connects it at start.</summary>
        public LiveClientOptions Live { get; set; }

        /// <summary>OVID's settings (<see cref="Plaiful.Ovid"/>): timeouts, the atoms the game plays, telemetry.</summary>
        public OvidClientOptions Ovid { get; set; }

        /// <summary>THESPIS's settings (<see cref="Plaiful.Thespis"/>): timeouts, the game's line caps, local generation.</summary>
        public ThespisClientOptions Thespis { get; set; }

        /// <summary>The wallet's settings (<see cref="Plaiful.Wallet"/>): the outbox's store and size, auto-flush.</summary>
        public WalletClientOptions Wallet { get; set; }

        /// <summary>Onboarding's settings (<see cref="Plaiful.Onboarding"/>): the launch read's timeout and retries, the kept copy.</summary>
        public OnboardingClientOptions Onboarding { get; set; }

        /// <summary>Activity reports' settings (<see cref="Plaiful.Activity"/>): the outbox's store and size, the batch delay, auto-flush.</summary>
        public ActivityClientOptions Activity { get; set; }

        /// <summary>The session lease's settings (<see cref="Plaiful.Session"/>): <c>AutoClaim</c> (default false), release on quit, the device id.</summary>
        public SessionClientOptions Session { get; set; }

        /// <summary>The player state's settings (<see cref="Plaiful.PlayerState"/>): Json.NET settings for your types, where unsaved changes are kept, the savers' debounce.</summary>
        public PlayerStateClientOptions PlayerState { get; set; }

        /// <summary>The actions' settings (<see cref="Plaiful.Actions"/>): where unanswered request ids are kept.</summary>
        public ActionsClientOptions Actions { get; set; }

        /// <summary>The attempts' settings (<see cref="Plaiful.Attempts"/>): the finish outbox's store and size, auto-flush.</summary>
        public AttemptsClientOptions Attempts { get; set; }

        /// <summary>Progression's settings (<see cref="Plaiful.Progression"/>): the commit outbox's store and size, auto-flush.</summary>
        public ProgressionClientOptions Progression { get; set; }
    }

    /// <summary>
    /// The Plaiful SDK's entry point. Start it once, then use the modules:
    /// <code>
    /// await Plaiful.StartAsync();                         // config, environment, and an anonymous player (play first)
    /// var profile = await Plaiful.Player.LoadOrCreateAsync();
    /// var crew = await Plaiful.Content.ListAsync("crew-portraits");
    /// var today = await Plaiful.Ovid.GetNarrativeAsync(request);     // quests, encounters and lore for this player
    /// Plaiful.Live.EncounterPushed += push => ShowEncounter(push);   // interstitials over the live socket
    /// await Plaiful.Live.ConnectAsync();
    /// Plaiful.Analytics.Track("level_started", new Dictionary&lt;string, object&gt; { ["level"] = 3 });
    /// var reply = await Plaiful.Thespis.SayAsync("vale", "Status?");  // a THESPIS character, streamed over the live socket
    /// var paid = await Plaiful.Wallet.ClaimAsync(questId);            // the wallet pays a completed quest, once
    /// var onboarding = await Plaiful.Onboarding.LoadAsync();          // the studio's onboarding steps and the player's cohort
    /// await Plaiful.Activity.ReportAsync("PUZZLE_SOLVED");          // what the player did, batched and kept offline
    /// var lease = await Plaiful.Session.ClaimAsync();                // one device at a time; heartbeats by itself
    /// await Plaiful.PlayerState.LoadAsync();                         // the player's sections (kept on the device)
    /// var done = await Plaiful.Actions.RunAsync("craft.start", inputs);  // a declared action: priced and applied by the server
    /// var attempt = await Plaiful.Attempts.StartAsync("harvest", nodeId); // a reward from play on the device, rolled by the server
    /// Plaiful.Progression.QueueCommit(new ProgressionEvent("quest", fields)); // XP and rewards, once per claim
    /// await Plaiful.Auth.LinkGoogleAsync();               // later, from a button: same uid, progress kept
    /// </code>
    /// Calls never throw for network, configuration or sign-in failures: check each result's <c>Ok</c>. Using a
    /// module before <see cref="StartAsync"/> is a programming error and throws.
    /// </summary>
    public static class Plaiful
    {
        private static ApiClient _api;
        private static ContentClient _content;
        private static AssetsClient _assets;
        private static PlaifulAuth _auth;
        private static PlayerClient _player;
        private static AnalyticsClient _analytics;
        private static LiveClient _live;
        private static OvidClient _ovid;
        private static ThespisClient _thespis;
        private static WalletClient _wallet;
        private static OnboardingClient _onboarding;
        private static ActivityClient _activity;
        private static SessionClient _session;
        private static PlayerStateClient _playerState;
        private static ActionsClient _actions;
        private static AttemptsClient _attempts;
        private static ProgressionClient _progression;
        private static ITokenProvider _tokens;
        private static bool _tokensAreSdk;

        /// <summary>True after <see cref="StartAsync"/> has run (even when the config was incomplete).</summary>
        public static bool IsStarted { get; private set; }

        /// <summary>The environment the SDK talks to.</summary>
        public static PlaifulEnvironment Environment { get; private set; }

        /// <summary>The settings in use: the environment's values from the config, cleaned. Empty when there was no config.</summary>
        public static EnvironmentConfig Settings { get; private set; } = new EnvironmentConfig();

        /// <summary>The config asset the SDK started from, or null.</summary>
        public static PlaifulConfig Config { get; private set; }

        /// <summary>
        /// Supplies the signed-in player's Firebase ID token. The SDK's own sign-in (<see cref="Auth"/>) sets it; a game
        /// with its own sign-in sets its provider here (or in <see cref="StartAsync"/>). Until a player is signed in,
        /// calls that need one fail with <see cref="PlaifulErrorCode.NotConfigured"/>.
        /// </summary>
        public static ITokenProvider TokenProvider
        {
            get => _tokens;
            set
            {
                _tokens = value;
                _tokensAreSdk = value != null && _auth != null && ReferenceEquals(value, _auth.Provider);
                if (_api != null) _api.Tokens = value;
                _analytics?.SetUser(value?.Uid);
            }
        }

        /// <summary>The player's sign-in: play first, link Google or Apple later.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static PlaifulAuth Auth => Require(_auth);

        /// <summary>The signed-in player's profile and creations.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static PlayerClient Player => Require(_player);

        /// <summary>Game events to the product's analytics (a no-op without an ingest URL and key).</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static AnalyticsClient Analytics => Require(_analytics);

        /// <summary>The live socket: interstitial encounters and THESPIS chat for the signed-in player.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static LiveClient Live => Require(_live);

        /// <summary>OVID's quests, encounters and lore for the signed-in player.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static OvidClient Ovid => Require(_ovid);

        /// <summary>The game's THESPIS characters, over the live socket.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static ThespisClient Thespis => Require(_thespis);

        /// <summary>The game's wallet (balances, quest claims, spends; or the game's reports), per its MIDAS declaration.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static WalletClient Wallet => Require(_wallet);

        /// <summary>The game's onboarding (FTUE): the studio's steps and the player's cohort, merged onto the build's own steps; the standard events; progress in the profile.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static OnboardingClient Onboarding => Require(_onboarding);

        /// <summary>The player's activity reports (what they did), batched, kept offline, for the Chronicle and OVID's archetype classifier.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static ActivityClient Activity => Require(_activity);

        /// <summary>One device at a time: the player's session lease, its heartbeat, and word when another device takes over.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static SessionClient Session => Require(_session);

        /// <summary>The player's state in the sections the game declares (also <c>Plaiful.Player.State</c>): the bundle at launch, kept on the device, client-section savers.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static PlayerStateClient PlayerState => Require(_playerState);

        /// <summary>The game's declared actions: checked, priced and applied by the server, exactly once; results applied to the player state and wallet.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static ActionsClient Actions => Require(_actions);

        /// <summary>Rewards from play on the device: server-issued attempts, rolled at start and paid once at the finish; finishes kept offline.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static AttemptsClient Attempts => Require(_attempts);

        /// <summary>The player's tracks, XP and levels on the server's curve, and commits of play paid once per claim (queued offline).</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static ProgressionClient Progression => Require(_progression);

        /// <summary>The game's records, from the product's own gateway.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static ContentClient Content => Require(_content);

        /// <summary>The records' files, from the product's CDN, through a disk cache.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static AssetsClient Assets => Require(_assets);

        /// <summary>
        /// Starts the SDK: reads the config, picks the environment, builds the modules, and signs the player in (by
        /// default, the player saved on this device or a new anonymous one). The result fails with
        /// <see cref="PlaifulErrorCode.NotConfigured"/> (naming what's missing) when the config is absent or
        /// incomplete; the SDK still starts, and its calls report the same until the config is written. A failed
        /// sign-in doesn't fail the start: see <see cref="PlaifulAuth.LastError"/>.
        /// </summary>
        public static async Task<PlaifulResult<EnvironmentConfig>> StartAsync(PlaifulStartOptions options = null)
        {
            options = options ?? new PlaifulStartOptions();
            await MainThreadDispatcher.SwitchToMainThread();
            if (!MainThreadDispatcher.IsInitialized) MainThreadDispatcher.Initialize();
            if (IsStarted) Shutdown();

            var config = options.Config != null ? options.Config : PlaifulConfig.Load();
            var environment = options.Environment ?? (config != null ? config.BuildEnvironment : PlaifulEnvironment.Dev);
            var settings = config != null ? config.Get(environment).Normalized() : new EnvironmentConfig();
            var http = options.Http ?? new UnityHttp();

            var api = new ApiClient(http, null, new ApiClientOptions
            {
                // WebGL: a header the gateway's CORS rules don't list would fail the browser's preflight.
                SendContractHeader = Application.platform != RuntimePlatform.WebGLPlayer,
                Delay = MainThreadDispatcher.Delay,
            });
            var cacheDir = options.CacheDirectory ?? Path.Combine(Application.persistentDataPath, "Plaiful", "AssetCache");
            DiskCache cache = null;
            try
            {
                cache = new DiskCache(cacheDir, options.CacheMaxBytes);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                PlaifulLog.Warning("The asset cache is off: " + e.Message);
            }

            // The player's sign-in: the game's own provider, or the SDK's (REST, WebGL, or the Firebase Unity SDK).
            IPlaifulAuth provider = null;
            var gameTokens = options.TokenProvider ?? (_tokensAreSdk ? null : _tokens);
            if (gameTokens == null)
            {
                provider = options.AuthProvider ?? PlaifulAuthFactory.Create(new PlaifulAuthContext
                {
                    Settings = settings,
                    Environment = environment,
                    Http = http,
                    Store = options.SessionStore,
                });
            }

            // Apple and Play Games sign-in go through the product's gateway (POST /game/auth/*), with the player's token.
            var auth = new PlaifulAuth(provider, config != null ? config.GoogleSignIn : null, http, new PlatformSignInClient(api, settings.apiBaseUrl), settings.firebase);
            _api = api;
            _auth = auth;
            _tokens = gameTokens ?? provider;
            _tokensAreSdk = gameTokens == null && provider != null;
            api.Tokens = _tokens;
            // Records and the OVID map are kept on the assets' disk cache. In WebGL, If-None-Match stays off unless the
            // game turns it on: a header the gateway's CORS rules don't allow would fail the browser's preflight.
            var webGL = Application.platform == RuntimePlatform.WebGLPlayer;
            var contentOptions = options.Content ?? new ContentReaderOptions();
            contentOptions.Cache = WithPlatformDefaults(contentOptions.Cache, webGL);
            var ovidOptions = options.Ovid ?? new OvidClientOptions();
            ovidOptions.MapCache = WithPlatformDefaults(ovidOptions.MapCache, webGL);
            _content = new ContentClient(new ContentReader(api, settings.apiBaseUrl, contentOptions, cache));
            _assets = new AssetsClient(http, settings.assetCdnUrl, cache);
            // The player's state, and the actions, attempts and commits whose answers change it (and the wallet).
            var stateOptions = options.PlayerState ?? new PlayerStateClientOptions();
            var stateStore = new PlayerStateStore(new PlayerStateRestClient(api, settings.apiBaseUrl), () => _tokens?.Uid, settings.productId, new PlayerStateOptions
            {
                TimeoutSeconds = stateOptions.TimeoutSeconds,
                Cache = WithPlatformDefaults(stateOptions.Cache ?? new ContentCacheOptions { MaxAgeWithoutETag = TimeSpan.Zero }, webGL),
                Json = stateOptions.Json,
                Drafts = stateOptions.DraftStore ?? KeptFile(environment, settings.productId, "PlayerState", "-drafts"),
                Delay = MainThreadDispatcher.Delay,
                Resume = async () => await MainThreadDispatcher.SwitchToMainThread(),
            }, cache);
            _playerState = new PlayerStateClient(stateStore, stateOptions);
            _player = new PlayerClient(api, settings, () => _tokens?.Uid, _playerState);
            var actionsOptions = options.Actions ?? new ActionsClientOptions();
            if (actionsOptions.RequestStore == null) actionsOptions.RequestStore = KeptFile(environment, settings.productId, "PlayerState", "-requests");
            _actions = new ActionsClient(stateStore, () => _tokens?.Uid, actionsOptions);
            var attemptsOptions = options.Attempts ?? new AttemptsClientOptions();
            if (attemptsOptions.OutboxStore == null) attemptsOptions.OutboxStore = KeptFile(environment, settings.productId, "Attempts", string.Empty);
            _attempts = new AttemptsClient(stateStore, () => _tokens?.Uid, attemptsOptions);
            var progressionOptions = options.Progression ?? new ProgressionClientOptions();
            if (progressionOptions.OutboxStore == null) progressionOptions.OutboxStore = KeptFile(environment, settings.productId, "Progression", string.Empty);
            _progression = new ProgressionClient(stateStore, () => _tokens?.Uid, progressionOptions);
            _analytics = new AnalyticsClient(settings, environment, http, options.Analytics);
            _live = new LiveClient(settings, () => _tokens, options.Live);
            _ovid = new OvidClient(new OvidRestClient(api, settings.ovidApiUrl, settings.productId, () => _tokens?.Uid, ovidOptions, cache), _live);
            _thespis = new ThespisClient(_live, new ThespisRestClient(api, settings.apiBaseUrl), options.Thespis);
            var walletOptions = options.Wallet ?? new WalletClientOptions();
            if (walletOptions.OutboxStore == null) walletOptions.OutboxStore = WalletOutboxFile(environment, settings.productId);
            _wallet = new WalletClient(api, settings, () => _tokens?.Uid, walletOptions);
            stateStore.BalancesReceived += balances => _wallet?.ApplyBalances(balances);
            var onboardingOptions = options.Onboarding ?? new OnboardingClientOptions();
            if (onboardingOptions.Cache == null) onboardingOptions.Cache = new ContentCacheOptions { MaxAgeWithoutETag = TimeSpan.Zero };
            onboardingOptions.Cache = WithPlatformDefaults(onboardingOptions.Cache, webGL);
            var analytics = _analytics;
            _onboarding = new OnboardingClient(
                new OnboardingRestClient(api, settings.apiBaseUrl, settings.productId, () => _tokens?.Uid, onboardingOptions, cache),
                new OnboardingTracker((name, properties, user) => analytics.Track(name, properties, user)),
                _player.Profiles);
            var activityOptions = options.Activity ?? new ActivityClientOptions();
            if (activityOptions.OutboxStore == null) activityOptions.OutboxStore = ActivityOutboxFile(environment, settings.productId);
            _activity = new ActivityClient(api, settings, () => _tokens?.Uid, activityOptions);
            _session = new SessionClient(api, settings, () => _tokens?.Uid, options.Session);
            var session = _session;
            auth.BeforeSignOut = () => session.ReleaseAsync();
            auth.UserChanged += user =>
            {
                _analytics?.SetUser(user?.Uid);
                _live?.OnUserChanged(user?.Uid);
                _thespis?.OnUserChanged(user?.Uid);
                _activity?.OnUserChanged(user?.Uid);
                _session?.OnUserChanged(user?.Uid);
                _wallet?.OnUserChanged(user?.Uid);
                _playerState?.OnUserChanged(user?.Uid);
                _attempts?.OnUserChanged(user?.Uid);
                _progression?.OnUserChanged(user?.Uid);
            };
            auth.SignedIn += user =>
            {
                _analytics?.SetUser(user?.Uid);
                _live?.OnUserChanged(user?.Uid);
                _wallet?.OnUserChanged(user?.Uid);
                _activity?.OnUserChanged(user?.Uid);
                _session?.OnSignedIn(user?.Uid);
                _playerState?.OnUserChanged(user?.Uid);
                _attempts?.OnUserChanged(user?.Uid);
                _progression?.OnUserChanged(user?.Uid);
            };
            Config = config;
            Environment = environment;
            Settings = settings;
            IsStarted = true;
            _analytics.Start();

            if (config == null)
            {
                const string none = "No PlaifulConfig in a Resources folder: open Window > Plaiful, sign in and write the config.";
                PlaifulLog.Warning(none);
                return PlaifulResult<EnvironmentConfig>.Failure(PlaifulError.NotConfigured(none));
            }

            if (provider != null && options.SignIn != PlaifulSignIn.None)
            {
                var signedIn = await auth.RestoreAsync(options.SignIn == PlaifulSignIn.Anonymous);
                if (signedIn.Ok)
                {
                    PlaifulLog.Info("Player " + signedIn.Value + " signed in.");
                }
                else if (!(options.SignIn == PlaifulSignIn.RestoreOnly && signedIn.Error.Code == PlaifulErrorCode.NotFound))
                {
                    PlaifulLog.Warning("The player isn't signed in" + (provider.IsSignedIn ? " online yet" : string.Empty) + ": " + signedIn.Error.Message);
                }

                _analytics.SetUser(provider.Uid);
            }
            else if (provider == null && gameTokens == null && settings.HasGameFirebase)
            {
                PlaifulLog.Warning("No player sign-in: the " + environment.ToId() + " config has no firebase.webApiKey.");
            }

            var missing = settings.Missing();
            if (missing.Count > 0)
            {
                var message = "The " + environment.ToId() + " config is missing " + string.Join(", ", missing) + ": open Window > Plaiful and write the config.";
                PlaifulLog.Warning(message);
                return PlaifulResult<EnvironmentConfig>.Failure(PlaifulError.NotConfigured(message));
            }

            PlaifulLog.Info("Started for " + settings.productId + " (" + environment.ToId() + "), gateway " + settings.apiBaseUrl +
                            (_analytics.Enabled ? ", analytics on" : ", analytics off (" + string.Join(", ", _analytics.Missing) + ")") +
                            (settings.ovidApiUrl != null ? ", OVID on" : ", no OVID here") +
                            (settings.prismWsUrl != null ? ", live socket available" : ", no live socket here") + ".");
            if (options.Live != null && options.Live.ConnectOnStart && _tokens?.Uid != null)
            {
                var live = await _live.ConnectAsync();
                if (!live.Ok) PlaifulLog.Warning("The live socket didn't connect at start: " + live.Error.Message);
            }

            _wallet.FlushSoon(); // claims and reports kept from an offline session
            _activity.FlushSoon(); // reports kept from an offline session
            _attempts.FlushSoon(); // finishes kept from an offline session
            _progression.FlushSoon(); // commits kept from an offline session
            if (options.Session != null && options.Session.AutoClaim && _tokens?.Uid != null && !_session.IsActive)
            {
                var claim = await _session.ClaimAsync();
                if (!claim.Ok) PlaifulLog.Warning("The session lease wasn't claimed at start: " + claim.Error);
            }

            return PlaifulResult<EnvironmentConfig>.Success(settings.Clone(), 0);
        }

        /// <summary>
        /// Stops the SDK: closes the live socket, saves the asset cache's index and writes queued analytics events to disk.
        /// <see cref="StartAsync"/> may be called again. The player stays saved on the device.
        /// </summary>
        public static void Shutdown()
        {
            _assets?.Cache?.Flush();
            _analytics?.Stop();
            _thespis?.Dispose();
            _thespis = null;
            _wallet?.Dispose();
            _wallet = null;
            _onboarding = null;
            _activity?.Dispose();
            _activity = null;
            _session?.Dispose(); // gives the lease back, in the background
            _session = null;
            _playerState?.Dispose();
            _playerState = null;
            _actions = null;
            _attempts?.Dispose();
            _attempts = null;
            _progression?.Dispose();
            _progression = null;
            _live?.Dispose();
            _live = null;
            _ovid = null;
            _api = null;
            _content = null;
            _assets = null;
            _auth = null;
            _player = null;
            _analytics = null;
            if (_tokensAreSdk)
            {
                _tokens = null;
                _tokensAreSdk = false;
            }

            Config = null;
            Settings = new EnvironmentConfig();
            IsStarted = false;
        }

        private static IWalletOutboxStore WalletOutboxFile(PlaifulEnvironment environment, string product)
        {
            var name = environment.ToId() + "-" + (string.IsNullOrEmpty(product) ? "none" : product) + ".json";
            try
            {
                return new FileWalletOutboxStore(Path.Combine(Application.persistentDataPath, "Plaiful", "Wallet", name));
            }
            catch (ArgumentException e)
            {
                PlaifulLog.Warning("The wallet outbox is kept in memory only: " + e.Message);
                return new MemoryWalletOutboxStore();
            }
        }

        private static IActivityOutboxStore ActivityOutboxFile(PlaifulEnvironment environment, string product)
        {
            var name = environment.ToId() + "-" + (string.IsNullOrEmpty(product) ? "none" : product) + ".json";
            try
            {
                return new FileActivityOutboxStore(Path.Combine(Application.persistentDataPath, "Plaiful", "Activity", name));
            }
            catch (ArgumentException e)
            {
                PlaifulLog.Warning("The activity outbox is kept in memory only: " + e.Message);
                return new MemoryActivityOutboxStore();
            }
        }

        private static IKeptJsonStore KeptFile(PlaifulEnvironment environment, string product, string folder, string suffix)
        {
            var name = environment.ToId() + "-" + (string.IsNullOrEmpty(product) ? "none" : product) + suffix + ".json";
            try
            {
                return new FileKeptJsonStore(Path.Combine(Application.persistentDataPath, "Plaiful", folder, name));
            }
            catch (ArgumentException e)
            {
                PlaifulLog.Warning("Plaiful keeps " + folder + " in memory only: " + e.Message);
                return new MemoryKeptJsonStore();
            }
        }

        private static ContentCacheOptions WithPlatformDefaults(ContentCacheOptions given, bool webGL)
        {
            var o = given ?? new ContentCacheOptions();
            if (o.SendIfNoneMatch == null && webGL) o.SendIfNoneMatch = false;
            return o;
        }

        private static T Require<T>(T module)
            where T : class
        {
            if (module == null) throw new InvalidOperationException("Plaiful isn't started: await Plaiful.StartAsync() first.");
            return module;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetForPlayMode()
        {
            // With domain reload off, statics survive between play sessions; start each one clean.
            Shutdown();
            _tokens = null;
            _tokensAreSdk = false;
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
        }

        private static void OnQuitting()
        {
            _session?.ReleaseInBackground();
            _live?.Disconnect();
            _assets?.Cache?.Flush();
        }
    }
}
