using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>Settings for <c>Plaiful.PlayerState</c>. Every one is optional.</summary>
    public sealed class PlayerStateClientOptions
    {
        /// <summary>How sections are read into your types and written back (add converters here, for <c>Vector2</c> say). Default: <see cref="PlayerStateJson.DefaultSettings"/>.</summary>
        public JsonSerializerSettings Json { get; set; }

        /// <summary>Where unsaved client-section changes are kept between runs. Defaults to a file in <c>{persistentDataPath}/Plaiful/PlayerState</c>.</summary>
        public IKeptJsonStore DraftStore { get; set; }

        /// <summary>The bundle read's timeout per page. Default 15 s.</summary>
        public int TimeoutSeconds { get; set; } = 15;

        /// <summary>The kept copy's settings (revalidated on every read by default).</summary>
        public ContentCacheOptions Cache { get; set; }

        /// <summary>A saver's debounce when <see cref="PlayerStateClient.CreateSaver{T}"/> isn't given one. Default 600 ms.</summary>
        public TimeSpan SaveDebounce { get; set; } = TimeSpan.FromMilliseconds(600);
    }

    /// <summary>
    /// <c>Plaiful.PlayerState</c> (also <c>Plaiful.Player.State</c>): the player's state in the sections the game
    /// declares (<c>declaration.player-state.json</c>). <see cref="LoadAsync"/> reads the bundle at launch (revalidated
    /// with its <c>ETag</c>; the copy kept on the device when offline, marked <see cref="PlayerStateSource.Cache"/>);
    /// <see cref="Get{T}"/> and <see cref="Records{T}"/> read a section into your own save classes; <see cref="Changed"/>
    /// says when sections change, from a read, a save, an action, an attempt or a commit. <c>client</c> sections are
    /// written with <see cref="CreateSaver{T}"/> (debounced, versioned, kept offline, never overwriting another write);
    /// <c>server</c> sections change only through <c>Plaiful.Actions</c>, <c>Plaiful.Attempts</c> and
    /// <c>Plaiful.Progression</c>. Every call completes, and every event is raised, on the main thread; none throws for
    /// the network or the server.
    /// </summary>
    /// <example>
    /// <code>
    /// var load = await Plaiful.PlayerState.LoadAsync();                  // at launch; Source says Network or Cache
    /// var map = Plaiful.PlayerState.Get&lt;MapSave&gt;("map");                 // your own class, Json.NET attributes and all
    /// var mapSaver = Plaiful.PlayerState.CreateSaver&lt;MapSave&gt;("map");    // a client section
    /// mapSaver.Set(map);                                                  // shown now, saved after the debounce
    /// mapSaver.Conflict += c => mapSaver.Resolve(Merge(c.Yours, c.Server));
    /// Plaiful.PlayerState.Changed += change => { if (change.Includes("inventory")) RedrawInventory(); };
    /// </code>
    /// </example>
    public sealed class PlayerStateClient : IDisposable
    {
        private readonly PlayerStateClientOptions _options;
        private readonly List<IFlushable> _savers = new List<IFlushable>();
        private bool _disposed;

        /// <summary>Wraps a store (<c>Plaiful</c> builds it with the disk cache and the main thread's timer).</summary>
        public PlayerStateClient(PlayerStateStore store, PlayerStateClientOptions options = null)
        {
            Store = store ?? throw new ArgumentNullException(nameof(store));
            _options = options ?? new PlayerStateClientOptions();
            Store.Changed += change => Main(() => Raise(Changed, change));
            Store.Conflict += conflict => Main(() => Raise(Conflict, conflict));
            Application.focusChanged += OnFocusChanged;
        }

        /// <summary>Sections changed (from a read, a save, an action, an attempt or a commit), on the main thread.</summary>
        public event Action<PlayerStateChange> Changed;

        /// <summary>A client section's save lost to another write; the server's copy is now the device's. The saver's own <c>Conflict</c> carries the typed values.</summary>
        public event Action<SectionConflict> Conflict;

        /// <summary>The store underneath (its calls complete on whatever thread the network did, unless started by <c>Plaiful</c>).</summary>
        public PlayerStateStore Store { get; }

        /// <summary>True once the bundle was read for the signed-in player (from the server or the device).</summary>
        public bool IsLoaded => Store.IsLoaded;

        /// <summary>The last load's answer (its <see cref="PlayerStateLoad.Source"/>, <see cref="PlayerStateLoad.IsCurrent"/>), or null.</summary>
        public PlayerStateLoad Last => Store.Last;

        /// <summary>The sections the player has.</summary>
        public IReadOnlyList<string> Sections => Store.Sections;

        /// <summary>The server's clock now, as best known (for showing a timer a server section holds).</summary>
        public DateTimeOffset ServerNow => Store.Clock.ServerNow;

        /// <summary>
        /// Reads the player's state: <c>GET /game/player-state</c>, revalidated with the kept copy's <c>ETag</c> (a
        /// <c>304</c> serves it), every page followed; else the kept copy (<see cref="PlayerStateSource.Cache"/>, with
        /// <see cref="PlayerStateLoad.Error"/>). Fails only when there's neither, nobody is signed in, or it was cancelled.
        /// </summary>
        public async Task<PlaifulResult<PlayerStateLoad>> LoadAsync(CancellationToken cancellationToken = default)
        {
            var r = await Store.LoadAsync(CacheReadMode.Default, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>Loads the copy kept on the device now, with no network (to show the game before the server answers). False when there's none.</summary>
        public bool TryLoadCached()
        {
            return Store.TryLoadCached();
        }

        /// <summary><c>GET /game/player-state/{section}</c>: reads one section again.</summary>
        public async Task<PlaifulResult<PlayerStateSection>> RefreshAsync(string section, CancellationToken cancellationToken = default)
        {
            var r = await Store.RefreshAsync(section, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>The section as your type (a document's value, with a change not saved yet; a collection's record values as a list); the type's default when the player doesn't have it.</summary>
        public T Get<T>(string section)
        {
            return Store.Get<T>(section);
        }

        /// <summary>The section as your type; false when the player doesn't have it.</summary>
        public bool TryGet<T>(string section, out T value)
        {
            return Store.TryGet(section, out value);
        }

        /// <summary>A collection's records (id, version, value).</summary>
        public IReadOnlyList<PlayerStateRecord<T>> Records<T>(string section)
        {
            return Store.Records<T>(section);
        }

        /// <summary>The version the server last confirmed for the section (0 when the player doesn't have it).</summary>
        public long VersionOf(string section)
        {
            return Store.VersionOf(section);
        }

        /// <summary>The section's mode, or null when the player doesn't have it.</summary>
        public SectionMode? ModeOf(string section)
        {
            return Store.ModeOf(section);
        }

        /// <summary>A copy of the section (mode, shape, version, value or records), or null.</summary>
        public PlayerStateSection Section(string section)
        {
            return Store.Section(section);
        }

        /// <summary>
        /// A debounced saver for a <c>client</c> section: <c>Set</c> shows the value now and saves it after the debounce,
        /// one request at a time, against the version it was made on. Offline, the change is kept on the device and sent
        /// later. On <c>409 stale_version</c> the server's copy is read back and <c>Conflict</c> raised; nothing is
        /// overwritten until you <c>Resolve</c>. Stop it when the player signs out.
        /// </summary>
        /// <exception cref="InvalidOperationException">The section is a <c>server</c> section.</exception>
        public SectionSaver<T> CreateSaver<T>(string section, TimeSpan? debounce = null)
        {
            var saver = Store.CreateSaver<T>(section, debounce ?? _options.SaveDebounce);
            lock (_savers)
            {
                _savers.RemoveAll(w => w.IsGone);
                _savers.Add(new Flushable<T>(saver));
            }

            return saver;
        }

        /// <summary><c>PUT /game/player-state/{section}/{record_id}</c>: writes one record of a client collection (<c>409 stale_version</c> rereads the section and fails).</summary>
        public async Task<PlaifulResult<PlayerStateRecord<T>>> PutRecordAsync<T>(string section, string recordId, T value, CancellationToken cancellationToken = default)
        {
            var r = await Store.PutRecordAsync(section, recordId, PlayerStateJson.FromObject(value, Store.JsonSettings), cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r.Ok ? PlaifulResult<PlayerStateRecord<T>>.Success(new PlayerStateRecord<T>(r.Value.Id, r.Value.Version, value), r.Status) : r.AsFailure<PlayerStateRecord<T>>();
        }

        /// <summary><c>DELETE /game/player-state/{section}/{record_id}</c>: removes one record of a client collection.</summary>
        public async Task<PlaifulResult<bool>> DeleteRecordAsync(string section, string recordId, CancellationToken cancellationToken = default)
        {
            var r = await Store.DeleteRecordAsync(section, recordId, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>Saves every saver's waiting change now (also done when the app loses focus).</summary>
        public async Task FlushAsync()
        {
            await MainThreadDispatcher.SwitchToMainThread();
            var tasks = new List<Task>();
            foreach (var s in Savers()) tasks.Add(s.FlushAsync());
            await Task.WhenAll(tasks);
            await MainThreadDispatcher.SwitchToMainThread();
        }

        /// <summary>The signed-in player changed: forget the previous player's state. <c>Plaiful</c> calls it.</summary>
        public void OnUserChanged(string uid)
        {
            Store.OnUserChanged(uid);
        }

        /// <summary>Stops listening to the app's focus. Kept drafts stay on disk.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Application.focusChanged -= OnFocusChanged;
        }

        private List<IFlushable> Savers()
        {
            var list = new List<IFlushable>();
            lock (_savers)
            {
                foreach (var s in _savers)
                {
                    if (s.IsLive) list.Add(s);
                }
            }

            return list;
        }

        private void OnFocusChanged(bool focused)
        {
            // Losing focus (paused, maybe killed): save what waits now. Regaining it (often back online): try again.
            foreach (var s in Savers()) _ = s.FlushAsync();
        }

        private static void Main(Action action)
        {
            if (MainThreadDispatcher.IsMainThread) action();
            else MainThreadDispatcher.Post(action);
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
                    PlaifulLog.Error("A player state handler threw: " + e);
                }
            }
        }

        private interface IFlushable
        {
            bool IsGone { get; }

            bool IsLive { get; }

            Task FlushAsync();
        }

        private sealed class Flushable<T> : IFlushable
        {
            private readonly WeakReference<SectionSaver<T>> _saver;

            public Flushable(SectionSaver<T> saver)
            {
                _saver = new WeakReference<SectionSaver<T>>(saver);
            }

            public bool IsGone => !_saver.TryGetTarget(out _);

            public bool IsLive => _saver.TryGetTarget(out var s) && s.HasPendingChanges;

            public Task FlushAsync()
            {
                return _saver.TryGetTarget(out var s) ? s.FlushAsync() : Task.CompletedTask;
            }
        }
    }
}
