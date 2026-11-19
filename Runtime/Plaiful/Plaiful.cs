using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>What <see cref="Plaiful.StartAsync"/> starts with. Every setting is optional.</summary>
    public sealed class PlaifulStartOptions
    {
        /// <summary>The config to use. Defaults to <see cref="PlaifulConfig.Load"/> (the asset in <c>Resources</c>).</summary>
        public PlaifulConfig Config { get; set; }

        /// <summary>The environment to talk to. Defaults to the config's <see cref="PlaifulConfig.BuildEnvironment"/>.</summary>
        public PlaifulEnvironment? Environment { get; set; }

        /// <summary>
        /// Supplies the player's Firebase ID token. Can also be set later through <see cref="Plaiful.TokenProvider"/>,
        /// once the player signs in.
        /// </summary>
        public ITokenProvider TokenProvider { get; set; }

        /// <summary>The transport. Defaults to <see cref="UnityHttp"/>; tests pass a fake.</summary>
        public IHttp Http { get; set; }

        /// <summary>The asset cache folder. Defaults to <c>{persistentDataPath}/Plaiful/AssetCache</c>.</summary>
        public string CacheDirectory { get; set; }

        /// <summary>The asset cache's size cap.</summary>
        public long CacheMaxBytes { get; set; } = DiskCache.DefaultMaxBytes;

        /// <summary>Paging for <see cref="Plaiful.Content"/>.</summary>
        public ContentReaderOptions Content { get; set; }
    }

    /// <summary>
    /// The Plaiful SDK's entry point. Start it once, then use the modules:
    /// <code>
    /// await Plaiful.StartAsync();
    /// var crew = await Plaiful.Content.ListAsync("crew-portraits");
    /// if (!crew.Ok) { ShowOffline(crew.Error); return; }
    /// var portrait = await Plaiful.Assets.LoadTextureAsync(crew.Value[0]);
    /// </code>
    /// Calls never throw for network, configuration or sign-in failures: check each result's <c>Ok</c>. Using a
    /// module before <see cref="StartAsync"/> is a programming error and throws.
    /// </summary>
    public static class Plaiful
    {
        private static ApiClient _api;
        private static ContentClient _content;
        private static AssetsClient _assets;
        private static ITokenProvider _tokens;

        /// <summary>True after <see cref="StartAsync"/> has run (even when the config was incomplete).</summary>
        public static bool IsStarted { get; private set; }

        /// <summary>The environment the SDK talks to.</summary>
        public static PlaifulEnvironment Environment { get; private set; }

        /// <summary>The settings in use: the environment's values from the config, cleaned. Empty when there was no config.</summary>
        public static EnvironmentConfig Settings { get; private set; } = new EnvironmentConfig();

        /// <summary>The config asset the SDK started from, or null.</summary>
        public static PlaifulConfig Config { get; private set; }

        /// <summary>
        /// Supplies the signed-in player's Firebase ID token. Set it when the player signs in (or pass it to
        /// <see cref="StartAsync"/>); until then, calls that need a player fail with <see cref="PlaifulErrorCode.NotConfigured"/>.
        /// </summary>
        public static ITokenProvider TokenProvider
        {
            get => _tokens;
            set
            {
                _tokens = value;
                if (_api != null) _api.Tokens = value;
            }
        }

        /// <summary>The game's records, from the product's own gateway.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static ContentClient Content => Require(_content);

        /// <summary>The records' files, from the product's CDN, through a disk cache.</summary>
        /// <exception cref="InvalidOperationException">The SDK hasn't been started.</exception>
        public static AssetsClient Assets => Require(_assets);

        /// <summary>
        /// Starts the SDK: reads the config, picks the environment and builds the modules. The result fails with
        /// <see cref="PlaifulErrorCode.NotConfigured"/> (and names what's missing) when the config is absent or
        /// incomplete; the SDK still starts, and its calls report the same until the config is written.
        /// </summary>
        public static async Task<PlaifulResult<EnvironmentConfig>> StartAsync(PlaifulStartOptions options = null)
        {
            options = options ?? new PlaifulStartOptions();
            await MainThreadDispatcher.SwitchToMainThread();
            if (!MainThreadDispatcher.IsInitialized) MainThreadDispatcher.Initialize();

            var config = options.Config != null ? options.Config : PlaifulConfig.Load();
            var environment = options.Environment ?? (config != null ? config.BuildEnvironment : PlaifulEnvironment.Dev);
            var settings = config != null ? config.Get(environment).Normalized() : new EnvironmentConfig();
            var http = options.Http ?? new UnityHttp();
            var tokens = options.TokenProvider ?? _tokens;

            var api = new ApiClient(http, tokens, new ApiClientOptions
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

            _api = api;
            _tokens = tokens;
            _content = new ContentClient(new ContentReader(api, settings.apiBaseUrl, options.Content));
            _assets = new AssetsClient(http, settings.assetCdnUrl, cache);
            Config = config;
            Environment = environment;
            Settings = settings;
            IsStarted = true;

            if (config == null)
            {
                const string none = "No PlaifulConfig in a Resources folder: open Window > Plaiful, sign in and write the config.";
                PlaifulLog.Warning(none);
                return PlaifulResult<EnvironmentConfig>.Failure(PlaifulError.NotConfigured(none));
            }

            var missing = settings.Missing();
            if (missing.Count > 0)
            {
                var message = "The " + environment.ToId() + " config is missing " + string.Join(", ", missing) + ": open Window > Plaiful and write the config.";
                PlaifulLog.Warning(message);
                return PlaifulResult<EnvironmentConfig>.Failure(PlaifulError.NotConfigured(message));
            }

            PlaifulLog.Info("Started for " + settings.productId + " (" + environment.ToId() + "), gateway " + settings.apiBaseUrl + ".");
            return PlaifulResult<EnvironmentConfig>.Success(settings.Clone(), 0);
        }

        /// <summary>Stops the SDK and saves the asset cache's index. <see cref="StartAsync"/> may be called again.</summary>
        public static void Shutdown()
        {
            _assets?.Cache?.Flush();
            _api = null;
            _content = null;
            _assets = null;
            Config = null;
            Settings = new EnvironmentConfig();
            IsStarted = false;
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
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
        }

        private static void OnQuitting()
        {
            _assets?.Cache?.Flush();
        }
    }
}
