using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Settings for an <see cref="AnalyticsClient"/>. Every one is optional.</summary>
    public sealed class AnalyticsClientOptions
    {
        /// <summary>The queue folder. Defaults to <c>{persistentDataPath}/Plaiful/Analytics</c>.</summary>
        public string QueueDirectory { get; set; }

        /// <summary>The queue store (tests). Defaults to a file in <see cref="QueueDirectory"/>.</summary>
        public IEventStore Store { get; set; }

        /// <summary>How often the queue does its work. Default once a second.</summary>
        public TimeSpan PumpInterval { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>The device id. Defaults to one made once and kept in <c>PlayerPrefs</c>.</summary>
        public string DeviceId { get; set; }

        /// <summary>The game's version. Defaults to <c>Application.version</c>.</summary>
        public string AppVersion { get; set; }

        /// <summary>Changes to the queue's limits and timing (applied over the defaults).</summary>
        public Action<AnalyticsSettings> Configure { get; set; }

        /// <summary>The clock, randomness and threading (tests).</summary>
        public AnalyticsRuntime Runtime { get; set; }
    }

    /// <summary>
    /// <c>Plaiful.Analytics</c>: game events to the product's analytics ingest for the build's environment, with the
    /// environment's ingest key from <see cref="PlaifulConfig"/>. <see cref="Track"/> is cheap and never waits; events
    /// are queued on disk, batched, gzipped and sent in the background (a worker thread where the platform has one),
    /// flushed on an interval, when the game loses focus and on quit, and kept through outages. With no ingest URL or
    /// key it is disabled and every call is a no-op.
    /// </summary>
    public sealed class AnalyticsClient
    {
        private readonly AnalyticsClientOptions _options;
        private CancellationTokenSource _loop;

        /// <summary>Creates the client for one environment (not started; <c>Plaiful.StartAsync</c> starts it).</summary>
        public AnalyticsClient(EnvironmentConfig settings, PlaifulEnvironment environment, IHttp http, AnalyticsClientOptions options = null)
        {
            settings = settings ?? new EnvironmentConfig();
            _options = options ?? new AnalyticsClientOptions();
            var s = new AnalyticsSettings
            {
                Url = settings.analyticsIngestUrl,
                Key = settings.analyticsIngestKey,
                Product = settings.productId,
                Environment = environment.ToId(),
                DeviceId = _options.DeviceId ?? DeviceId(settings.productId),
                SessionId = Guid.NewGuid().ToString("D"),
                Platform = PlatformName(Application.platform),
                AppVersion = _options.AppVersion ?? Application.version,
            };
            _options.Configure?.Invoke(s);
            var runtime = _options.Runtime ?? new AnalyticsRuntime();
            if (runtime.Offload == null && Application.platform != RuntimePlatform.WebGLPlayer) runtime.Offload = work => Task.Run(work);
            var store = _options.Store;
            if (store == null && s.Missing().Count == 0) store = new FileEventStore(QueueFile(_options.QueueDirectory, s));
            Queue = new AnalyticsQueue(s, http ?? new UnityHttp(), store, runtime);
            Queue.StatusChanged += status => MainThreadDispatcher.Post(() => StatusChanged?.Invoke(status));
        }

        /// <summary>Raised on the main thread for drops, acknowledgements, retries and pauses.</summary>
        public event Action<AnalyticsStatus> StatusChanged;

        /// <summary>The queue underneath.</summary>
        public AnalyticsQueue Queue { get; }

        /// <summary>False when the ingest URL or key is missing (see <see cref="Missing"/>): every call is a no-op.</summary>
        public bool Enabled => Queue.Enabled;

        /// <summary>What's missing when disabled.</summary>
        public IReadOnlyList<string> Missing => Queue.Missing;

        /// <summary>Events queued and not yet acknowledged.</summary>
        public int Backlog => Queue.Backlog + Queue.PendingAdmissions;

        /// <summary>Counters since the client started.</summary>
        public AnalyticsDiagnostics Diagnostics => Queue.Diagnostics;

        /// <summary>True while the background loop runs.</summary>
        public bool IsRunning => _loop != null;

        /// <summary>
        /// Queues an event. <paramref name="properties"/> is a <c>Dictionary&lt;string, object&gt;</c>, a <c>JObject</c>, or
        /// a small object of your own (keep it immutable). False when it was dropped. The signed-in player's uid is sent
        /// as <c>user_id</c>.
        /// </summary>
        public bool Track(string eventType, object properties = null)
        {
            return Queue.Track(eventType, properties);
        }

        /// <summary>Queues an event with user properties too.</summary>
        public bool Track(string eventType, object properties, object userProperties)
        {
            return Queue.Track(eventType, properties, userProperties);
        }

        /// <summary>Sets the uid sent with events (the SDK does this when the player signs in or out).</summary>
        public void SetUser(string uid)
        {
            Queue.SetUser(uid);
        }

        /// <summary>Sends what's queued at the next tick, without waiting for it.</summary>
        public void Flush()
        {
            Queue.RequestFlush();
        }

        /// <summary>Asks for a send and does the queue's work now (tests and tools; games use <see cref="Flush"/>).</summary>
        public async Task FlushNowAsync(CancellationToken cancellationToken = default)
        {
            Queue.RequestFlush();
            await Queue.PumpAsync(cancellationToken, true);
            await MainThreadDispatcher.SwitchToMainThread();
        }

        /// <summary>Starts the background loop and the focus and quit hooks. Called by <c>Plaiful.StartAsync</c>.</summary>
        public void Start()
        {
            if (!Enabled || _loop != null) return;
            _loop = new CancellationTokenSource();
            Application.focusChanged += OnFocusChanged;
            Application.quitting += OnQuitting;
            Loop(_loop.Token);
        }

        /// <summary>Stops the loop and writes admitted events to disk (nothing waits for the network).</summary>
        public void Stop()
        {
            Application.focusChanged -= OnFocusChanged;
            Application.quitting -= OnQuitting;
            if (_loop != null)
            {
                _loop.Cancel();
                _loop = null;
            }

            Queue.PersistNow();
        }

        /// <summary>The platform name sent with events: <c>windows</c>, <c>macos</c>, <c>linux</c>, <c>ios</c>, <c>android</c>, <c>webgl</c>, ...</summary>
        public static string PlatformName(RuntimePlatform platform)
        {
            switch (platform)
            {
                case RuntimePlatform.WindowsPlayer:
                case RuntimePlatform.WindowsEditor:
                    return "windows";
                case RuntimePlatform.OSXPlayer:
                case RuntimePlatform.OSXEditor:
                    return "macos";
                case RuntimePlatform.LinuxPlayer:
                case RuntimePlatform.LinuxEditor:
                    return "linux";
                case RuntimePlatform.IPhonePlayer:
                    return "ios";
                case RuntimePlatform.Android:
                    return "android";
                case RuntimePlatform.WebGLPlayer:
                    return "webgl";
                default:
                    return platform.ToString().ToLowerInvariant();
            }
        }

        private async void Loop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await MainThreadDispatcher.Delay(_options.PumpInterval, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                await Queue.PumpAsync(token);
            }
        }

        private void OnFocusChanged(bool focused)
        {
            if (!focused) Queue.RequestFlush();
        }

        private void OnQuitting()
        {
            Queue.PersistNow();
        }

        private static string DeviceId(string product)
        {
            var key = "PlaifulSdk.DeviceId." + (product ?? "default");
            var id = PlayerPrefs.GetString(key, null);
            if (!string.IsNullOrEmpty(id)) return id;
            id = Guid.NewGuid().ToString("D");
            PlayerPrefs.SetString(key, id);
            PlayerPrefs.Save();
            return id;
        }

        private static string QueueFile(string directory, AnalyticsSettings s)
        {
            var dir = directory ?? Path.Combine(Application.persistentDataPath, "Plaiful", "Analytics");
            string hash;
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(s.Environment + "|" + s.Url));
                hash = BitConverter.ToString(bytes, 0, 6).Replace("-", string.Empty).ToLowerInvariant();
            }

            return Path.Combine(dir, s.Environment + "-" + s.Product + "-" + hash + ".json");
        }
    }
}
