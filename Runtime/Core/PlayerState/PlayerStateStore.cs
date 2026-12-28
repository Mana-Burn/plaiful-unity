using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Settings for the player's state. Every one is optional.</summary>
    public sealed class PlayerStateOptions
    {
        /// <summary>The bundle read's timeout per page. Default 15 s.</summary>
        public int TimeoutSeconds { get; set; } = 15;

        /// <summary>How the bundle read is retried. Default once, with backoff (<c>429</c>, <c>5xx</c>, network).</summary>
        public RetryPolicy Retry { get; set; } = new RetryPolicy { MaxRetries = 1 };

        /// <summary>
        /// The kept copy's settings. By default the copy is revalidated on every read (<c>If-None-Match</c>; a
        /// <c>304</c> serves it) and a copy without an <c>ETag</c> is downloaded again.
        /// </summary>
        public ContentCacheOptions Cache { get; set; }

        /// <summary>How sections are read into your types and written back (<see cref="PlayerStateJson.DefaultSettings"/> when null).</summary>
        public JsonSerializerSettings Json { get; set; }

        /// <summary>Where unsaved client-section changes are kept between runs, so a save made offline goes later. Default: memory only.</summary>
        public IKeptJsonStore Drafts { get; set; }

        /// <summary>The device's clock. Defaults to <see cref="DateTimeOffset.UtcNow"/>.</summary>
        public Func<DateTimeOffset> Clock { get; set; }

        /// <summary>The timer for savers' debounce and retries. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>; the Unity layer uses its dispatcher.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }

        /// <summary>Awaited after each request, to continue on the caller's thread (the Unity layer: the main thread). Null: none.</summary>
        public Func<Task> Resume { get; set; }

        /// <summary>The most bundle pages read (<c>next</c>). Default 50.</summary>
        public int MaxPages { get; set; } = 50;
    }

    /// <summary>
    /// The signed-in player's state on the device: the bundle from <c>GET /game/player-state</c> (kept on the device per
    /// player with its <c>ETag</c>, revalidated on the next read, served when the server can't be reached), each
    /// section's version, and every change the server sends back from a save, an action, an attempt or a commit
    /// (<see cref="Apply"/>). <see cref="Changed"/> says which sections changed and why. Client sections are written
    /// through a <see cref="SectionSaver{T}"/>; server sections only change from the server's answers. Thread-safe.
    /// </summary>
    public sealed class PlayerStateStore
    {
        private readonly object _gate = new object();
        private readonly Func<string> _uid;
        private readonly string _product;
        private readonly PlayerStateOptions _options;
        private readonly JsonSerializerSettings _settings;
        private readonly JsonSerializer _serializer;
        private readonly IKeptJsonStore _draftStore;
        private readonly List<JObject> _keptDrafts;
        private Dictionary<string, SectionState> _sections = new Dictionary<string, SectionState>(StringComparer.Ordinal);
        private readonly Dictionary<string, JToken> _drafts = new Dictionary<string, JToken>(StringComparer.Ordinal);
        private string _owner;
        private bool _bundleRead;
        private JObject _meta = new JObject();
        private string _keptETag;
        private string _keptVersion;
        private DateTime? _keptFetched;

        /// <summary>Creates the store.</summary>
        /// <param name="rest">The routes.</param>
        /// <param name="uid">The signed-in uid (the state is the player's, and kept per player).</param>
        /// <param name="product">The product id, checked against the bundle and part of the cache key; null skips the check.</param>
        /// <param name="options">Optional settings.</param>
        /// <param name="cache">The disk cache the bundle is kept on (the assets' cache); null keeps nothing.</param>
        public PlayerStateStore(PlayerStateRestClient rest, Func<string> uid, string product = null, PlayerStateOptions options = null, DiskCache cache = null)
        {
            Rest = rest ?? throw new ArgumentNullException(nameof(rest));
            _uid = uid ?? (() => null);
            _product = ConfigValues.Clean(product);
            _options = options ?? new PlayerStateOptions();
            _settings = _options.Json ?? PlayerStateJson.DefaultSettings();
            _serializer = JsonSerializer.Create(_settings);
            _draftStore = _options.Drafts ?? new MemoryKeptJsonStore();
            _keptDrafts = _draftStore.Load();
            Cache = new JsonCache(cache, _options.Cache ?? new ContentCacheOptions { MaxAgeWithoutETag = TimeSpan.Zero });
            Clock = new ServerClock(_options.Clock);
            Progression = new ProgressionStore();
        }

        /// <summary>Sections changed (from a read, a save, an action, an attempt or a commit).</summary>
        public event Action<PlayerStateChange> Changed;

        /// <summary>The server sent the player's balances with an answer (an action's price, an attempt's or commit's grant).</summary>
        public event Action<IReadOnlyDictionary<string, long>> BalancesReceived;

        /// <summary>A client section's save lost to another write; the server's copy is now the device's (see <see cref="SectionSaver{T}"/>).</summary>
        public event Action<SectionConflict> Conflict;

        /// <summary>The routes.</summary>
        public PlayerStateRestClient Rest { get; }

        /// <summary>The kept copies.</summary>
        public JsonCache Cache { get; }

        /// <summary>The server's clock as seen from the device.</summary>
        public ServerClock Clock { get; }

        /// <summary>The player's progression (from the bundle, and from each answer that carries it).</summary>
        public ProgressionStore Progression { get; }

        /// <summary>The settings.</summary>
        public PlayerStateOptions Options => _options;

        /// <summary>How sections are read into the game's types.</summary>
        public JsonSerializerSettings JsonSettings => _settings;

        /// <summary>True once the bundle was read for the signed-in player.</summary>
        public bool IsLoaded
        {
            get
            {
                lock (_gate) return _bundleRead && Mine();
            }
        }

        /// <summary>The last <see cref="LoadAsync"/>'s answer, or null.</summary>
        public PlayerStateLoad Last { get; private set; }

        /// <summary>The player the device's state belongs to, or null.</summary>
        public string Owner
        {
            get
            {
                lock (_gate) return _owner;
            }
        }

        /// <summary>The sections the device has for the signed-in player.</summary>
        public IReadOnlyList<string> Sections
        {
            get
            {
                lock (_gate) return Mine() ? _sections.Keys.ToList() : new List<string>();
            }
        }

        /// <summary>True when the player has <paramref name="section"/>.</summary>
        public bool Has(string section)
        {
            lock (_gate) return section != null && Mine() && _sections.ContainsKey(section);
        }

        /// <summary>The section's mode, or null when the device doesn't have it.</summary>
        public SectionMode? ModeOf(string section)
        {
            var s = Find(section);
            return s?.Mode;
        }

        /// <summary>The section's version the server last confirmed (0 when the player doesn't have it yet).</summary>
        public long VersionOf(string section)
        {
            var s = Find(section);
            return s?.Version ?? 0;
        }

        /// <summary>
        /// The section as <typeparamref name="T"/> (a document's value with any unsaved change; a collection's record
        /// values as a list); the type's default when the player doesn't have it.
        /// </summary>
        public T Get<T>(string section)
        {
            return PlayerStateJson.ToObject<T>(GetJson(section), _serializer);
        }

        /// <summary>The section as <typeparamref name="T"/>; false when the player doesn't have it (or it can't be read as the type).</summary>
        public bool TryGet<T>(string section, out T value)
        {
            value = default;
            var json = GetJson(section);
            if (json == null) return false;
            try
            {
                value = PlayerStateJson.ToObject<T>(json, _serializer);
                return true;
            }
            catch (JsonException e)
            {
                PlaifulLog.Warning("Section " + section + " couldn't be read as " + typeof(T).Name + ": " + e.Message);
                return false;
            }
        }

        /// <summary>The section's JSON (a copy), or null.</summary>
        public JToken GetJson(string section)
        {
            if (section == null) return null;
            lock (_gate)
            {
                if (!Mine()) return null;
                if (_drafts.TryGetValue(section, out var draft)) return draft.DeepClone();
                if (!_sections.TryGetValue(section, out var s)) return null;
                if (s.Shape == SectionShape.Collection) return new JArray(s.Records.Select(r => (object)r.Value.DeepClone()).ToArray());
                return s.Value?.DeepClone();
            }
        }

        /// <summary>A collection's records as <typeparamref name="T"/> (empty when the player has none).</summary>
        public IReadOnlyList<PlayerStateRecord<T>> Records<T>(string section)
        {
            var s = Find(section);
            if (s == null || s.Shape != SectionShape.Collection) return Array.Empty<PlayerStateRecord<T>>();
            return s.Records.Select(r => new PlayerStateRecord<T>(r.Id, r.Version, PlayerStateJson.ToObject<T>(r.Value, _serializer))).ToList();
        }

        /// <summary>One record as <typeparamref name="T"/>; false when there's none.</summary>
        public bool TryGetRecord<T>(string section, string id, out PlayerStateRecord<T> record)
        {
            record = null;
            var r = Find(section)?.Records.FirstOrDefault(x => x.Id == id);
            if (r == null) return false;
            record = new PlayerStateRecord<T>(r.Id, r.Version, PlayerStateJson.ToObject<T>(r.Value, _serializer));
            return true;
        }

        /// <summary>A copy of the section, or null.</summary>
        public PlayerStateSection Section(string section)
        {
            if (section == null) return null;
            lock (_gate)
            {
                if (!Mine() || !_sections.TryGetValue(section, out var s))
                {
                    return _drafts.TryGetValue(section, out var only) && Mine()
                        ? new PlayerStateSection(section, SectionMode.Client, SectionShape.Document, 0, only.DeepClone(), null, true)
                        : null;
                }

                var hasDraft = _drafts.TryGetValue(section, out var draft);
                return new PlayerStateSection(s.Id, s.Mode, s.Shape, s.Version, hasDraft ? draft.DeepClone() : s.Value?.DeepClone(),
                    s.Records.Select(r => new PlayerStateRecord<JToken>(r.Id, r.Version, r.Value.DeepClone())).ToList(), hasDraft);
            }
        }

        /// <summary>
        /// Reads the player's state: the server's bundle (revalidated with the kept copy's <c>ETag</c>; every page past
        /// 4 MB followed), else the kept copy, as <see cref="PlayerStateLoad.Source"/> says. Fails only when there's
        /// neither (offline on a first run, or the read refused with nothing kept), nobody is signed in, or it was cancelled.
        /// </summary>
        public async Task<PlaifulResult<PlayerStateLoad>> LoadAsync(CacheReadMode mode = CacheReadMode.Default, CancellationToken cancellationToken = default)
        {
            if (!Rest.IsConfigured) return PlaifulResult<PlayerStateLoad>.Failure(PlayerStateErrors.Missing());
            var uid = _uid();
            if (string.IsNullOrEmpty(uid) || Rest.Api.Tokens == null) return PlaifulResult<PlayerStateLoad>.Failure(PlayerStateErrors.NotSignedIn("the player's state"));
            var key = Key(uid);
            var r = await Cache.ReadAsync(key, mode, "the player's state", FetchAsync, null, cancellationToken);
            await Resume();
            if (!r.Ok) return r.AsFailure<PlayerStateLoad>();
            if (_uid() != uid) return PlaifulResult<PlayerStateLoad>.Failure(new PlaifulError(PlaifulErrorCode.Cancelled, 0, "player_changed", "The player changed while their state was read."));
            var bundle = PlayerStateJson.Parse(BodyText(r.Value.Body)) as JObject;
            if (bundle == null)
            {
                Cache.Remove(key);
                return PlaifulResult<PlayerStateLoad>.Failure(PlaifulError.InvalidResponse(r.Status, "The kept player state couldn't be read and was dropped."));
            }

            var info = r.Cache;
            var fromNetwork = info == null || info.Source == CacheSource.Network;
            if (fromNetwork) Clock.Observe(PlayerStateJson.Time(bundle["server_time"]));
            bool wasLoaded;
            lock (_gate)
            {
                wasLoaded = _bundleRead && _owner == uid;
                _keptETag = r.Value.ETag;
                _keptVersion = r.Value.Version;
                _keptFetched = r.Value.FetchedAtUtc;
            }

            var changed = ApplyBundle(bundle, uid, fromNetwork);
            var load = new PlayerStateLoad(
                fromNetwork ? PlayerStateSource.Network : PlayerStateSource.Cache,
                info == null || info.Source != CacheSource.Cache,
                info?.RefreshError,
                info?.ETag ?? r.Value.ETag,
                info?.FetchedAtUtc ?? r.Value.FetchedAtUtc,
                PlayerStateJson.Time(bundle["server_time"]),
                JsonRead.Long(bundle, "part_version"),
                JsonRead.Str(bundle, "product"),
                JsonRead.Str(bundle, "environment"),
                Sections);
            Last = load;
            if (changed.Count > 0 || !wasLoaded) RaiseChanged(changed, PlayerStateChangeReason.Load);
            return PlaifulResult<PlayerStateLoad>.Success(load, r.Status, info);
        }

        /// <summary>Loads the kept copy for the signed-in player now, with no network (to start offline). False when there's none.</summary>
        public bool TryLoadCached()
        {
            var uid = _uid();
            if (!Rest.IsConfigured || string.IsNullOrEmpty(uid) || !Cache.TryRead(Key(uid), out var kept)) return false;
            if (!(PlayerStateJson.Parse(BodyText(kept.Body)) is JObject bundle)) return false;
            lock (_gate)
            {
                _keptETag = kept.ETag;
                _keptVersion = kept.Version;
                _keptFetched = kept.FetchedAtUtc;
            }

            var changed = ApplyBundle(bundle, uid, false);
            Last = new PlayerStateLoad(PlayerStateSource.Cache, false, null, kept.ETag, kept.FetchedAtUtc, PlayerStateJson.Time(bundle["server_time"]),
                JsonRead.Long(bundle, "part_version"), JsonRead.Str(bundle, "product"), JsonRead.Str(bundle, "environment"), Sections);
            RaiseChanged(changed, PlayerStateChangeReason.Load);
            return true;
        }

        /// <summary><c>GET /game/player-state/{section}</c>: reads one section again (for a screen that needs it fresh).</summary>
        public async Task<PlaifulResult<PlayerStateSection>> RefreshAsync(string section, CancellationToken cancellationToken = default)
        {
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<PlayerStateSection>.Failure(PlayerStateErrors.NotSignedIn("the player's state"));
            var r = await Rest.GetSectionAsync(section, cancellationToken);
            await Resume();
            if (!r.Ok) return r.AsFailure<PlayerStateSection>();
            if (!ApplySectionReply(section, r.Value, uid, PlayerStateChangeReason.Refresh))
            {
                return PlaifulResult<PlayerStateSection>.Failure(PlaifulError.InvalidResponse(r.Status, "The reply for section " + section + " isn't a section."));
            }

            return PlaifulResult<PlayerStateSection>.Success(Section(section), r.Status);
        }

        /// <summary>
        /// <c>PUT /game/player-state/{section}/{record_id}</c>: writes one record of a client collection against the
        /// version the device has (0 for a new one). <c>409 stale_version</c> rereads the section and fails: don't
        /// overwrite; look at the server's record and decide.
        /// </summary>
        public async Task<PlaifulResult<PlayerStateRecord<JToken>>> PutRecordAsync(string section, string recordId, JToken value, CancellationToken cancellationToken = default)
        {
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<PlayerStateRecord<JToken>>.Failure(PlayerStateErrors.NotSignedIn("the player's state"));
            if (ModeOf(section) == SectionMode.Server) return PlaifulResult<PlayerStateRecord<JToken>>.Failure(ServerSectionError(section));
            var expected = Find(section)?.Records.FirstOrDefault(x => x.Id == recordId)?.Version ?? 0;
            var r = await Rest.PutRecordAsync(section, recordId, value, expected, cancellationToken);
            await Resume();
            if (!r.Ok)
            {
                if (PlayerStateErrors.IsStaleVersion(r.Error)) await RefreshAsync(section, cancellationToken);
                return r.AsFailure<PlayerStateRecord<JToken>>();
            }

            var o = r.Value as JObject;
            Clock.Observe(PlayerStateJson.Time(o?["server_time"]));
            var version = JsonRead.Long(o, "version") ?? JsonRead.Long(o?["record"], "version") ?? expected + 1;
            var stored = (o?["record"] as JObject)?["value"] ?? value ?? JValue.CreateNull();
            UpsertRecord(uid, section, recordId, version, stored, JsonRead.Long(o, "section_version"));
            Persist();
            RaiseChanged(new[] { section }, PlayerStateChangeReason.Save);
            return PlaifulResult<PlayerStateRecord<JToken>>.Success(new PlayerStateRecord<JToken>(recordId, version, stored.DeepClone()), r.Status);
        }

        /// <summary><c>DELETE /game/player-state/{section}/{record_id}</c> against the version the device has.</summary>
        public async Task<PlaifulResult<bool>> DeleteRecordAsync(string section, string recordId, CancellationToken cancellationToken = default)
        {
            var uid = _uid();
            if (string.IsNullOrEmpty(uid)) return PlaifulResult<bool>.Failure(PlayerStateErrors.NotSignedIn("the player's state"));
            if (ModeOf(section) == SectionMode.Server) return PlaifulResult<bool>.Failure(ServerSectionError(section));
            var expected = Find(section)?.Records.FirstOrDefault(x => x.Id == recordId)?.Version ?? 0;
            var r = await Rest.DeleteRecordAsync(section, recordId, expected, cancellationToken);
            await Resume();
            if (!r.Ok)
            {
                if (PlayerStateErrors.IsStaleVersion(r.Error)) await RefreshAsync(section, cancellationToken);
                return r.AsFailure<bool>();
            }

            RemoveRecord(uid, section, recordId, JsonRead.Long(r.Value, "section_version"));
            Persist();
            RaiseChanged(new[] { section }, PlayerStateChangeReason.Save);
            return PlaifulResult<bool>.Success(true, r.Status);
        }

        /// <summary>
        /// A debounced saver for a client section (one request at a time, against the version it read; a conflict
        /// reloads the server's copy and raises <see cref="SectionSaver{T}.Conflict"/>, never overwriting).
        /// </summary>
        /// <exception cref="InvalidOperationException">The section is a server section (it changes only through actions).</exception>
        public SectionSaver<T> CreateSaver<T>(string section, TimeSpan? debounce = null)
        {
            if (!PlayerStateRestClient.IsSectionId(section)) throw new ArgumentException("Not a section id: " + section, nameof(section));
            if (ModeOf(section) == SectionMode.Server) throw new InvalidOperationException("Section " + section + " is a server section: it changes only through the game's actions (Plaiful.Actions.RunAsync).");
            var options = new SectionSaverOptions { Delay = _options.Delay };
            if (debounce.HasValue) options.Debounce = debounce.Value;
            return new SectionSaver<T>(this, section, options);
        }

        /// <summary>
        /// Applies a server answer (an action's, an attempt finish's or a commit's): <c>sections</c>, <c>records</c>,
        /// <c>changed</c> versions (a section whose new version came without its value is read again),
        /// <c>progression</c> and <c>balances</c>. Returns the sections that changed. The SDK's own clients call it.
        /// </summary>
        public IReadOnlyList<string> Apply(JToken result, PlayerStateChangeReason reason)
        {
            if (!(result is JObject o)) return Array.Empty<string>();
            var uid = _uid();
            Clock.Observe(PlayerStateJson.Time(o["server_time"]));
            var changed = new List<string>();
            var refresh = new List<string>();
            var versions = new Dictionary<string, long>(StringComparer.Ordinal);
            if (o["changed"] is JObject cv)
            {
                foreach (var p in cv.Properties())
                {
                    var v = JsonRead.Long(p.Value) ?? JsonRead.Long(p.Value, "version");
                    if (v.HasValue) versions[p.Name] = v.Value;
                }
            }

            lock (_gate)
            {
                if (string.IsNullOrEmpty(uid) || (_owner != null && _owner != uid)) return Array.Empty<string>();
                if (_owner == null) _owner = uid;
                var next = new Dictionary<string, SectionState>(_sections, StringComparer.Ordinal);
                if (o["sections"] is JObject sections)
                {
                    foreach (var p in sections.Properties())
                    {
                        next.TryGetValue(p.Name, out var existing);
                        var s = SectionState.Read(p.Name, p.Value, versions.TryGetValue(p.Name, out var hint) ? hint : (long?)null, existing);
                        if (s == null || (existing != null && existing.Version > s.Version)) continue;
                        next[p.Name] = s;
                        if (!changed.Contains(p.Name)) changed.Add(p.Name);
                    }
                }

                if (o["records"] is JObject records)
                {
                    foreach (var p in records.Properties())
                    {
                        next.TryGetValue(p.Name, out var existing);
                        var s = SectionState.WithRecords(p.Name, existing, p.Value, versions.TryGetValue(p.Name, out var hint) ? hint : (long?)null);
                        if (s == null) continue;
                        next[p.Name] = s;
                        if (!changed.Contains(p.Name)) changed.Add(p.Name);
                    }
                }

                foreach (var v in versions)
                {
                    if (changed.Contains(v.Key)) continue;
                    if (!next.TryGetValue(v.Key, out var existing) || existing.Version < v.Value) refresh.Add(v.Key);
                }

                _sections = next;
            }

            if (o["progression"] != null) Progression.Apply(o["progression"]);
            if (o["balances"] is JObject balances)
            {
                var map = JsonRead.LongMap(balances);
                if (map.Count > 0) RaiseBalances(map);
            }

            if (changed.Count > 0)
            {
                Persist();
                RaiseChanged(changed, reason);
            }
            else if (o["progression"] != null)
            {
                Persist();
            }

            foreach (var s in refresh) _ = RefreshInBackground(s);
            return changed;
        }

        /// <summary>The signed-in player changed: forget the previous player's state. <c>Plaiful</c> calls it.</summary>
        public void OnUserChanged(string uid)
        {
            string owner;
            lock (_gate) owner = _owner;
            if (owner != null && owner != uid) Clear();
        }

        /// <summary>Forgets the device's state for the player (the kept copy and kept drafts stay on disk).</summary>
        public void Clear()
        {
            List<string> gone;
            lock (_gate)
            {
                gone = _sections.Keys.ToList();
                _sections = new Dictionary<string, SectionState>(StringComparer.Ordinal);
                _drafts.Clear();
                _owner = null;
                _bundleRead = false;
                _meta = new JObject();
                _keptETag = null;
                _keptVersion = null;
                _keptFetched = null;
            }

            Progression.Clear();
            Last = null;
            RaiseChanged(gone, PlayerStateChangeReason.Cleared);
        }

        internal string CurrentUid => _uid();

        internal JsonSerializer Serializer => _serializer;

        internal Task Resume()
        {
            return _options.Resume != null ? _options.Resume() : Task.CompletedTask;
        }

        internal void SetDraft(string section, JToken value)
        {
            lock (_gate)
            {
                if (_owner == null) _owner = _uid();
                _drafts[section] = value.DeepClone();
            }

            RaiseChanged(new[] { section }, PlayerStateChangeReason.Local);
        }

        internal bool HasDraft(string section)
        {
            lock (_gate) return _drafts.ContainsKey(section);
        }

        internal void ClearDraft(string section, PlayerStateChangeReason? raise)
        {
            bool had;
            lock (_gate) had = _drafts.Remove(section);
            if (had && raise.HasValue) RaiseChanged(new[] { section }, raise.Value);
        }

        /// <summary>A client section's save was confirmed at <paramref name="version"/>; <paramref name="keepDraft"/> when a newer change waits.</summary>
        internal void ConfirmSaved(string uid, string section, long version, JToken value, bool keepDraft)
        {
            lock (_gate)
            {
                if (_owner != null && _owner != uid) return;
                if (_owner == null) _owner = uid;
                _sections.TryGetValue(section, out var existing);
                if (existing == null || existing.Version <= version)
                {
                    var next = new Dictionary<string, SectionState>(_sections, StringComparer.Ordinal)
                    {
                        [section] = new SectionState(section, existing?.Mode ?? SectionMode.Client, SectionShape.Document, version, value.DeepClone(), null),
                    };
                    _sections = next;
                }

                if (!keepDraft) _drafts.Remove(section);
            }

            Persist();
            RaiseChanged(new[] { section }, PlayerStateChangeReason.Save);
        }

        internal void RaiseConflict(SectionConflict conflict)
        {
            Raise(Conflict, conflict);
        }

        internal JObject KeptDraft(string uid, string section)
        {
            lock (_gate) return _keptDrafts.FirstOrDefault(d => JsonRead.Str(d, "uid") == uid && JsonRead.Str(d, "section") == section)?.DeepClone() as JObject;
        }

        internal void KeepDraft(string uid, string section, JToken value, long baseVersion)
        {
            lock (_gate)
            {
                _keptDrafts.RemoveAll(d => JsonRead.Str(d, "uid") == uid && JsonRead.Str(d, "section") == section);
                _keptDrafts.Add(new JObject
                {
                    ["uid"] = uid, ["section"] = section, ["value"] = value.DeepClone(), ["base_version"] = baseVersion,
                    ["at"] = Clock.LocalNow.ToUnixTimeMilliseconds(),
                });
                _draftStore.Save(_keptDrafts);
            }
        }

        internal void DropKeptDraft(string uid, string section)
        {
            lock (_gate)
            {
                if (_keptDrafts.RemoveAll(d => JsonRead.Str(d, "uid") == uid && JsonRead.Str(d, "section") == section) > 0) _draftStore.Save(_keptDrafts);
            }
        }

        /// <summary>Applies a section read's reply (<c>{mode, version, value|records}</c>, or <c>{sections: {s: …}}</c>). False when it isn't a section.</summary>
        internal bool ApplySectionReply(string section, JToken reply, string uid, PlayerStateChangeReason reason)
        {
            var o = reply as JObject;
            Clock.Observe(PlayerStateJson.Time(o?["server_time"]));
            var entry = reply;
            if (o?["sections"] is JObject ss && ss[section] != null) entry = ss[section];
            else if (o?["section"] is JObject so) entry = so;
            lock (_gate)
            {
                if (_owner != null && _owner != uid) return true;
                if (_owner == null) _owner = uid;
                _sections.TryGetValue(section, out var existing);
                if (!(entry is JObject eo) || !SectionState.IsStructured(eo)) return false;
                var s = SectionState.Read(section, entry, null, existing);
                if (s == null) return false;
                if (existing == null || s.Version >= existing.Version)
                {
                    _sections = new Dictionary<string, SectionState>(_sections, StringComparer.Ordinal) { [section] = s };
                }
            }

            if (o?["progression"] != null) Progression.Apply(o["progression"]);
            Persist();
            RaiseChanged(new[] { section }, reason);
            return true;
        }

        private async Task RefreshInBackground(string section)
        {
            try
            {
                var r = await RefreshAsync(section);
                if (!r.Ok) PlaifulLog.Info("Section " + section + " changed on the server and couldn't be read again now (" + r.Error.Message + "); the next load brings it.");
            }
            catch (Exception e)
            {
                PlaifulLog.Error("Reading section " + section + " again failed: " + e);
            }
        }

        private async Task<PlaifulResult<FetchedJson>> FetchAsync(CacheValidators validators, CancellationToken cancellationToken)
        {
            var first = await Rest.GetBundlePageAsync(validators.IfNoneMatch, null, _options.TimeoutSeconds, _options.Retry, cancellationToken);
            if (!first.Ok) return first.AsFailure<FetchedJson>();
            if (first.Value.Status == 304) return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(first.Value, null), 304);
            if (!(PlayerStateJson.Parse(first.Value.Text) is JObject merged)) return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(first.Status, "The player state reply isn't a JSON object."));
            var product = JsonRead.Str(merged, "product");
            if (_product != null && product != null && product != _product)
            {
                return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(first.Status, "The player state reply is for " + product + ", not " + _product + "."));
            }

            var next = JsonRead.Str(merged, "next");
            var pages = 1;
            while (!string.IsNullOrEmpty(next))
            {
                if (pages >= Math.Max(1, _options.MaxPages)) return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(first.Status, "The player state has more than " + _options.MaxPages + " pages."));
                var more = await Rest.GetBundlePageAsync(null, next, _options.TimeoutSeconds, _options.Retry, cancellationToken);
                if (!more.Ok) return more.AsFailure<FetchedJson>();
                if (!(PlayerStateJson.Parse(more.Value.Text) is JObject page)) return PlaifulResult<FetchedJson>.Failure(PlaifulError.InvalidResponse(more.Status, "A player state page isn't a JSON object."));
                MergePage(merged, page);
                next = JsonRead.Str(page, "next");
                pages++;
            }

            merged.Remove("next");
            // Kept as text, so nothing in it (a value that looks like a date) is read as anything else.
            return PlaifulResult<FetchedJson>.Success(FetchedJson.FromResponse(first.Value, new JValue(merged.ToString(Formatting.None))), first.Status);
        }

        private static void MergePage(JObject merged, JObject page)
        {
            var into = merged["sections"] as JObject;
            if (into == null) merged["sections"] = into = new JObject();
            if (page["sections"] is JObject more)
            {
                foreach (var p in more.Properties())
                {
                    if (into[p.Name] is JObject had && had["records"] is JArray a && p.Value is JObject now && now["records"] is JArray b)
                    {
                        foreach (var r in b) a.Add(r.DeepClone());
                    }
                    else
                    {
                        into[p.Name] = p.Value.DeepClone();
                    }
                }
            }

            if (merged["progression"] == null && page["progression"] != null) merged["progression"] = page["progression"].DeepClone();
        }

        private List<string> ApplyBundle(JObject bundle, string uid, bool fromNetwork)
        {
            var changed = new List<string>();
            var cleared = false;
            lock (_gate)
            {
                if (_owner != uid)
                {
                    cleared = _owner != null;
                    _sections = new Dictionary<string, SectionState>(StringComparer.Ordinal);
                    _drafts.Clear();
                    _owner = uid;
                    _bundleRead = false;
                }

                var next = new Dictionary<string, SectionState>(_sections, StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                if (bundle["sections"] is JObject incoming)
                {
                    foreach (var p in incoming.Properties())
                    {
                        next.TryGetValue(p.Name, out var existing);
                        var s = SectionState.Read(p.Name, p.Value, null, existing);
                        if (s == null) continue;
                        seen.Add(p.Name);
                        if (existing != null && existing.Version > s.Version) continue; // an answer applied since is newer
                        if (existing == null || existing.Version != s.Version || existing.Mode != s.Mode || existing.Shape != s.Shape) changed.Add(p.Name);
                        next[p.Name] = s;
                    }
                }

                if (fromNetwork)
                {
                    foreach (var gone in next.Keys.Where(k => !seen.Contains(k)).ToList())
                    {
                        next.Remove(gone);
                        changed.Add(gone);
                    }
                }

                _sections = next;
                _bundleRead = true;
                _meta = new JObject
                {
                    ["product"] = bundle["product"]?.DeepClone(), ["environment"] = bundle["environment"]?.DeepClone(),
                    ["server_time"] = bundle["server_time"]?.DeepClone(), ["part_version"] = bundle["part_version"]?.DeepClone(),
                };
            }

            if (cleared) Progression.Clear();
            if (bundle["progression"] != null) Progression.Apply(bundle["progression"], fromNetwork);
            return changed;
        }

        private void UpsertRecord(string uid, string section, string id, long version, JToken value, long? sectionVersion)
        {
            lock (_gate)
            {
                if (_owner != null && _owner != uid) return;
                if (_owner == null) _owner = uid;
                _sections.TryGetValue(section, out var existing);
                var records = (existing?.Records ?? new List<RecordState>()).Where(r => r.Id != id).ToList();
                var index = existing?.Records.FindIndex(r => r.Id == id) ?? -1;
                var record = new RecordState(id, version, value.DeepClone());
                if (index >= 0 && index <= records.Count) records.Insert(index, record);
                else records.Add(record);
                var s = new SectionState(section, existing?.Mode ?? SectionMode.Client, SectionShape.Collection, sectionVersion ?? existing?.Version ?? 0, null, records);
                _sections = new Dictionary<string, SectionState>(_sections, StringComparer.Ordinal) { [section] = s };
            }
        }

        private void RemoveRecord(string uid, string section, string id, long? sectionVersion)
        {
            lock (_gate)
            {
                if ((_owner != null && _owner != uid) || !_sections.TryGetValue(section, out var existing)) return;
                var s = new SectionState(section, existing.Mode, SectionShape.Collection, sectionVersion ?? existing.Version, null, existing.Records.Where(r => r.Id != id).ToList());
                _sections = new Dictionary<string, SectionState>(_sections, StringComparer.Ordinal) { [section] = s };
            }
        }

        /// <summary>Writes the device's state (as the server confirmed it) back over the kept copy, keeping its ETag.</summary>
        private void Persist()
        {
            string uid;
            string text;
            string etag;
            string version;
            DateTime fetched;
            lock (_gate)
            {
                uid = _owner;
                if (uid == null || !Cache.Enabled || !Rest.IsConfigured || uid != _uid()) return;
                var sections = new JObject();
                foreach (var s in _sections.Values) sections[s.Id] = s.ToJson();
                var bundle = (JObject)_meta.DeepClone();
                bundle["sections"] = sections;
                bundle["progression"] = Progression.ToJson();
                text = bundle.ToString(Formatting.None);
                etag = _keptETag;
                version = _keptVersion;
                fetched = _keptFetched ?? Clock.LocalNow.UtcDateTime;
            }

            Cache.Write(Key(uid), new JValue(text), etag, version, fetched);
        }

        private SectionState Find(string section)
        {
            if (section == null) return null;
            lock (_gate) return Mine() && _sections.TryGetValue(section, out var s) ? s : null;
        }

        private bool Mine()
        {
            return _owner != null && _owner == _uid();
        }

        private string Key(string uid)
        {
            return Rest.Endpoint + "?product=" + Uri.EscapeDataString(_product ?? string.Empty) + "&uid=" + Uri.EscapeDataString(uid);
        }

        private static string BodyText(JToken kept)
        {
            if (kept == null) return null;
            return kept.Type == JTokenType.String ? (string)kept : kept.ToString(Formatting.None);
        }

        private static PlaifulError ServerSectionError(string section)
        {
            return PlayerStateErrors.InvalidRequestError("Section " + section + " is a server section: it changes only through the game's actions.");
        }

        private void RaiseChanged(IReadOnlyList<string> sections, PlayerStateChangeReason reason)
        {
            Raise(Changed, new PlayerStateChange(sections?.ToList() ?? new List<string>(), reason));
        }

        private void RaiseBalances(IReadOnlyDictionary<string, long> balances)
        {
            Raise(BalancesReceived, balances);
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

        private sealed class RecordState
        {
            public RecordState(string id, long version, JToken value)
            {
                Id = id;
                Version = version;
                Value = value ?? JValue.CreateNull();
            }

            public string Id { get; }

            public long Version { get; }

            public JToken Value { get; }

            public static RecordState Read(JToken t)
            {
                var id = JsonRead.Str(t, "id");
                return string.IsNullOrEmpty(id) ? null : new RecordState(id, JsonRead.Long(t, "version") ?? 0, t["value"]?.DeepClone());
            }
        }

        /// <summary>One section as the server confirmed it. Never changed once stored: a change stores a new one.</summary>
        private sealed class SectionState
        {
            public SectionState(string id, SectionMode mode, SectionShape shape, long version, JToken value, List<RecordState> records)
            {
                Id = id;
                Mode = mode;
                Shape = shape;
                Version = version;
                Value = value;
                Records = records ?? new List<RecordState>();
            }

            public string Id { get; }

            public SectionMode Mode { get; }

            public SectionShape Shape { get; }

            public long Version { get; }

            public JToken Value { get; }

            public List<RecordState> Records { get; }

            /// <summary>True for <c>{mode?, version?, value|records}</c> (rather than a bare value).</summary>
            public static bool IsStructured(JObject o)
            {
                return (o.ContainsKey("value") || o["records"] is JArray) && (o.ContainsKey("version") || o.ContainsKey("mode"));
            }

            public static SectionState Read(string id, JToken t, long? versionHint, SectionState existing)
            {
                if (t == null) return null;
                if (t is JObject o && IsStructured(o))
                {
                    var mode = ParseMode(JsonRead.Str(o, "mode")) ?? existing?.Mode ?? SectionMode.Server;
                    var version = JsonRead.Long(o, "version") ?? versionHint ?? (existing?.Version ?? 0) + 1;
                    if (o["records"] is JArray a)
                    {
                        return new SectionState(id, mode, SectionShape.Collection, version, null, a.Select(RecordState.Read).Where(r => r != null).ToList());
                    }

                    return new SectionState(id, mode, SectionShape.Document, version, o["value"]?.DeepClone() ?? JValue.CreateNull(), null);
                }

                return new SectionState(id, existing?.Mode ?? SectionMode.Server, SectionShape.Document, versionHint ?? (existing?.Version ?? 0) + 1, t.DeepClone(), null);
            }

            /// <summary>
            /// <paramref name="existing"/> with records changed: <c>[{id, version, value}|{id, deleted: true}]</c>, or
            /// <c>{id: {version, value}|value|null}</c>.
            /// </summary>
            public static SectionState WithRecords(string id, SectionState existing, JToken changes, long? version)
            {
                var records = (existing?.Records ?? new List<RecordState>()).ToList();
                void Upsert(RecordState r)
                {
                    var i = records.FindIndex(x => x.Id == r.Id);
                    if (i >= 0) records[i] = r;
                    else records.Add(r);
                }

                if (changes is JArray a)
                {
                    foreach (var t in a)
                    {
                        var rid = JsonRead.Str(t, "id");
                        if (string.IsNullOrEmpty(rid)) continue;
                        if (JsonRead.Bool(t, "deleted")) records.RemoveAll(x => x.Id == rid);
                        else Upsert(RecordState.Read(t));
                    }
                }
                else if (changes is JObject o)
                {
                    foreach (var p in o.Properties())
                    {
                        if (p.Value == null || p.Value.Type == JTokenType.Null || JsonRead.Bool(p.Value, "deleted")) records.RemoveAll(x => x.Id == p.Name);
                        else if (p.Value is JObject ro && ro.ContainsKey("value")) Upsert(new RecordState(p.Name, JsonRead.Long(ro, "version") ?? 0, ro["value"]?.DeepClone()));
                        else Upsert(new RecordState(p.Name, 0, p.Value.DeepClone()));
                    }
                }
                else
                {
                    return null;
                }

                return new SectionState(id, existing?.Mode ?? SectionMode.Server, SectionShape.Collection, version ?? existing?.Version ?? 0, null, records);
            }

            public JObject ToJson()
            {
                var o = new JObject { ["mode"] = Mode == SectionMode.Client ? "client" : "server", ["version"] = Version };
                if (Shape == SectionShape.Collection)
                {
                    o["records"] = new JArray(Records.Select(r => (object)new JObject { ["id"] = r.Id, ["version"] = r.Version, ["value"] = r.Value.DeepClone() }).ToArray());
                }
                else
                {
                    o["value"] = Value?.DeepClone() ?? JValue.CreateNull();
                }

                return o;
            }

            private static SectionMode? ParseMode(string s)
            {
                if (string.Equals(s, "client", StringComparison.OrdinalIgnoreCase)) return SectionMode.Client;
                if (string.Equals(s, "server", StringComparison.OrdinalIgnoreCase)) return SectionMode.Server;
                return null;
            }
        }
    }
}
