using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Where a <see cref="SectionSaver{T}"/> stands.</summary>
    public enum SectionSaveStatus
    {
        /// <summary>Everything is saved.</summary>
        Saved,

        /// <summary>A change is waiting for the debounce.</summary>
        Pending,

        /// <summary>A save is in flight.</summary>
        Saving,

        /// <summary>
        /// The save couldn't reach the server (offline, a timeout, <c>5xx</c>, the game not caught up here). The change is
        /// kept on the device, shown by <c>Get</c>, and sent again later (with backoff, with the next change, or on
        /// <see cref="SectionSaver{T}.FlushAsync"/>).
        /// </summary>
        Offline,

        /// <summary>The server throttled the save (<c>429</c>). The change is kept and sent again later.</summary>
        Throttled,

        /// <summary>
        /// Another write won (<c>409 stale_version</c>). The server's copy replaced the device's and
        /// <see cref="SectionSaver{T}.Conflict"/> was raised; saving stops until <see cref="SectionSaver{T}.Resolve"/> or
        /// <see cref="SectionSaver{T}.ReloadAsync"/>. Nothing was overwritten.
        /// </summary>
        Conflict,

        /// <summary>The server refused the value (<c>422 invalid</c>, <c>413 too_large</c>, <c>400</c>): it was dropped and the device shows the server's copy. The next change is saved as usual.</summary>
        Rejected,

        /// <summary>The player's sign-in or access was refused (<c>401</c>, <c>403</c>). The change is kept; saving resumes with the next change or flush.</summary>
        AuthError,
    }

    /// <summary>Settings for a <see cref="SectionSaver{T}"/>.</summary>
    public sealed class SectionSaverOptions
    {
        /// <summary>How long changes are gathered before a save. Default 600 ms.</summary>
        public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(600);

        /// <summary>The wait after the first save that didn't reach the server; doubled after each. Default 5 s.</summary>
        public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>The longest wait between tries. Default 2 minutes.</summary>
        public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(2);

        /// <summary>The timer. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>; the Unity layer uses its dispatcher.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }
    }

    /// <summary>
    /// Debounced, serialized, versioned saves of one client section (<c>PUT /game/player-state/{section}</c> with
    /// <c>expected_version</c>). <see cref="Set"/> shows the value at once (<c>Get</c> returns it; <c>Changed</c> says
    /// <see cref="PlayerStateChangeReason.Local"/>) and restarts the debounce; one save is in flight at a time, against
    /// the version the change was made on. A change that can't reach the server is kept on the device (across restarts,
    /// with the player state's draft store) and sent later. <c>409 stale_version</c> reads the server's copy: if it is
    /// already this value the save is done; otherwise the device takes the server's copy, <see cref="Conflict"/> is
    /// raised with both values, and saving stops until the game decides (<see cref="Resolve"/> or
    /// <see cref="ReloadAsync"/>). It never overwrites another write blindly.
    /// </summary>
    /// <typeparam name="T">The section's type (a class of your save data, or <c>JObject</c>).</typeparam>
    public sealed class SectionSaver<T> : IDisposable
    {
        private readonly PlayerStateStore _store;
        private readonly SectionSaverOptions _options;
        private readonly object _gate = new object();
        private readonly string _uid;
        private JToken _pending;
        private long _base;
        private bool _busy;
        private bool _stopped;
        private bool _blocked;
        private bool _flushAfter;
        private int _failures;
        private CancellationTokenSource _timer;

        internal SectionSaver(PlayerStateStore store, string section, SectionSaverOptions options)
        {
            _store = store;
            Section = section;
            _options = options ?? new SectionSaverOptions();
            _uid = store.CurrentUid;
            Status = SectionSaveStatus.Saved;
            var kept = string.IsNullOrEmpty(_uid) ? null : store.KeptDraft(_uid, section);
            if (kept != null && kept["value"] != null)
            {
                // A change kept from an earlier run (made offline, or the app closed before it was saved): send it.
                _pending = kept["value"];
                _base = JsonRead.Long(kept, "base_version") ?? 0;
                store.SetDraft(section, _pending);
                Status = SectionSaveStatus.Pending;
                Schedule(_options.Debounce);
            }
        }

        /// <summary>Raised on every change of <see cref="Status"/>, with the error when one failed.</summary>
        public event Action<SectionSaveStatus, PlaifulError> StatusChanged;

        /// <summary>Another write won: the device's value and the server's (now the device's copy). Decide with <see cref="Resolve"/> or <see cref="ReloadAsync"/>.</summary>
        public event Action<SectionConflict<T>> Conflict;

        /// <summary>The section.</summary>
        public string Section { get; }

        /// <summary>The current status.</summary>
        public SectionSaveStatus Status { get; private set; }

        /// <summary>The last failure, or null.</summary>
        public PlaifulError LastError { get; private set; }

        /// <summary>The section's value on the device (with a change not saved yet).</summary>
        public T Value => _store.Get<T>(Section);

        /// <summary>The version the server last confirmed.</summary>
        public long Version => _store.VersionOf(Section);

        /// <summary>True after a conflict: changes are ignored until <see cref="Resolve"/> or <see cref="ReloadAsync"/>.</summary>
        public bool IsBlocked
        {
            get
            {
                lock (_gate) return _blocked;
            }
        }

        /// <summary>True while a change waits to be saved (or to reach the server).</summary>
        public bool HasPendingChanges
        {
            get
            {
                lock (_gate) return _pending != null || _busy;
            }
        }

        /// <summary>Sets the section's value: shown at once, saved after the debounce. Ignored while blocked by a conflict.</summary>
        public void Set(T value)
        {
            var json = PlayerStateJson.FromObject(value, _store.JsonSettings);
            lock (_gate)
            {
                if (_stopped || _blocked) return;
                if (_pending == null && !_busy) _base = _store.VersionOf(Section);
                _pending = json;
                _failures = 0;
            }

            _store.SetDraft(Section, json);
            Report(SectionSaveStatus.Pending, null);
            Schedule(_options.Debounce);
        }

        /// <summary>Changes the value: <paramref name="change"/> gets the current one (a copy) and returns the new one.</summary>
        public void Update(Func<T, T> change)
        {
            if (change == null) throw new ArgumentNullException(nameof(change));
            Set(change(Value));
        }

        /// <summary>Saves the waiting change now (a no-op when there's none, a save is in flight, or saving is blocked).</summary>
        public async Task FlushAsync()
        {
            JToken value;
            long expected;
            lock (_gate)
            {
                if (_busy) _flushAfter = true;
                if (_stopped || _busy || _blocked || _pending == null) return;
                _timer?.Cancel();
                _timer = null;
                _busy = true;
                value = _pending;
                expected = _base;
                _pending = null;
            }

            var again = false;
            try
            {
                if (_store.CurrentUid != _uid)
                {
                    // Another player signed in: this saver was theirs.
                    Stop();
                    return;
                }

                _store.KeepDraft(_uid, Section, value, expected);
                Report(SectionSaveStatus.Saving, null);
                PlaifulResult<JToken> r;
                try
                {
                    r = await _store.Rest.PutSectionAsync(Section, value, expected);
                }
                catch (Exception e)
                {
                    r = PlaifulResult<JToken>.Failure(PlaifulError.Network("The save failed: " + e.Message));
                }

                await _store.Resume();
                if (IsStopped) return;
                if (r.Ok)
                {
                    var o = r.Value as JObject;
                    var version = JsonRead.Long(o, "version") ?? JsonRead.Long(o?["section"], "version") ?? JsonRead.Long((o?["sections"] as JObject)?[Section], "version") ?? expected + 1;
                    again = Saved(value, version);
                    return;
                }

                again = await Failed(r.Error, value, expected);
            }
            finally
            {
                lock (_gate)
                {
                    _busy = false;
                    if (_flushAfter && _pending != null && !_blocked) again = true;
                    _flushAfter = false;
                }

                if (again) await FlushAsync();
            }
        }

        /// <summary>
        /// After a conflict: saves <paramref name="value"/> (your merge of <see cref="SectionConflict{T}.Yours"/> and
        /// <see cref="SectionConflict{T}.Server"/>) against the server's version, and lets saving resume.
        /// </summary>
        public void Resolve(T value)
        {
            var json = PlayerStateJson.FromObject(value, _store.JsonSettings);
            lock (_gate)
            {
                if (_stopped) return;
                _blocked = false;
                _base = _store.VersionOf(Section); // the server's version, read with the conflict
                _pending = json;
                _failures = 0;
            }

            _store.SetDraft(Section, json);
            Report(SectionSaveStatus.Pending, null);
            Schedule(_options.Debounce);
        }

        /// <summary>
        /// Drops the change, reads the server's copy, and lets saving resume (after a conflict, or to give up a change
        /// that can't be saved). Returns false when the server couldn't be read (saving still resumes).
        /// </summary>
        public async Task<bool> ReloadAsync()
        {
            lock (_gate)
            {
                if (_stopped) return false;
                _pending = null;
                _blocked = false;
                _failures = 0;
                _timer?.Cancel();
                _timer = null;
            }

            if (!string.IsNullOrEmpty(_uid)) _store.DropKeptDraft(_uid, Section);
            _store.ClearDraft(Section, PlayerStateChangeReason.Refresh);
            var r = await _store.RefreshAsync(Section);
            if (IsStopped) return false;
            Report(r.Ok ? SectionSaveStatus.Saved : Status, r.Ok ? null : r.Error);
            return r.Ok;
        }

        /// <summary>Stops the saver: the timer stops and nothing more is sent or reported. A change not sent yet stays kept on the device for the next saver of this section.</summary>
        public void Stop()
        {
            lock (_gate)
            {
                _stopped = true;
                _timer?.Cancel();
                _timer = null;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Stop();
        }

        private bool IsStopped
        {
            get
            {
                lock (_gate) return _stopped;
            }
        }

        /// <summary>The save landed at <paramref name="version"/>. Returns true when a newer change is waiting.</summary>
        private bool Saved(JToken value, long version)
        {
            bool newer;
            lock (_gate)
            {
                _failures = 0;
                newer = _pending != null;
                if (newer) _base = version; // the newer change was made on top of this one
            }

            _store.ConfirmSaved(_uid, Section, version, value, newer);
            if (newer) _store.KeepDraft(_uid, Section, PendingSnapshot(), version);
            else _store.DropKeptDraft(_uid, Section);
            Report(newer ? SectionSaveStatus.Pending : SectionSaveStatus.Saved, null);
            return newer;
        }

        private JToken PendingSnapshot()
        {
            lock (_gate) return _pending ?? JValue.CreateNull();
        }

        /// <summary>Handles a failed save. Returns true when the saver should go again now.</summary>
        private async Task<bool> Failed(PlaifulError error, JToken value, long expected)
        {
            if (PlayerStateErrors.IsStaleVersion(error))
            {
                var fresh = await _store.Rest.GetSectionAsync(Section);
                await _store.Resume();
                if (IsStopped) return false;
                if (fresh.Ok)
                {
                    var o = fresh.Value as JObject;
                    var entry = (o?["sections"] as JObject)?[Section] ?? o?["section"] ?? o;
                    var serverValue = (entry as JObject)?["value"];
                    var serverVersion = JsonRead.Long(entry, "version") ?? PlayerStateErrors.CurrentVersion(error) ?? expected;
                    if (serverValue != null && JToken.DeepEquals(serverValue, value))
                    {
                        // The first try landed and its answer was lost: the server already has this value.
                        return Saved(value, serverVersion);
                    }

                    JToken yours;
                    lock (_gate)
                    {
                        yours = _pending ?? value;
                        _pending = null;
                        _blocked = true;
                    }

                    _store.ClearDraft(Section, null);
                    _store.ApplySectionReply(Section, fresh.Value, _uid, PlayerStateChangeReason.Conflict);
                    var raw = new SectionConflict(Section, yours.DeepClone(), serverValue?.DeepClone() ?? JValue.CreateNull(), serverVersion, error);
                    LastError = error;
                    Report(SectionSaveStatus.Conflict, error);
                    RaiseConflict(raw);
                    return false;
                }

                // The server's copy couldn't be read: keep the change and try again later (it will conflict again and read it then).
                return KeepForLater(value, fresh.Error, SectionSaveStatus.Offline);
            }

            if (error.Code == PlaifulErrorCode.Throttled) return KeepForLater(value, error, SectionSaveStatus.Throttled);
            var kind = PlayerStateErrors.KindOf(error);
            if (error.IsTransient || error.Code == PlaifulErrorCode.Cancelled || kind == PlayerStateErrorKind.NotProvisioned || kind == PlayerStateErrorKind.NotDeclared || error.Code == PlaifulErrorCode.InvalidResponse)
            {
                return KeepForLater(value, error, SectionSaveStatus.Offline);
            }

            if (error.Code == PlaifulErrorCode.Unauthorized || error.Code == PlaifulErrorCode.Forbidden || error.Code == PlaifulErrorCode.NotConfigured)
            {
                lock (_gate)
                {
                    if (_pending == null) _pending = value;
                }

                LastError = error;
                Report(SectionSaveStatus.AuthError, error);
                return false;
            }

            // Refused for itself (422, 413, 400, 404): drop it; the device shows the server's copy again.
            bool newer;
            lock (_gate) newer = _pending != null;
            if (!newer)
            {
                _store.DropKeptDraft(_uid, Section);
                _store.ClearDraft(Section, PlayerStateChangeReason.Refresh);
            }

            PlaifulLog.Warning("The save of section " + Section + " was refused (" + error + ")" + (PlayerStateErrors.Problems(error).Count > 0 ? ": " + string.Join("; ", PlayerStateErrors.Problems(error)) : string.Empty) + ".");
            LastError = error;
            Report(SectionSaveStatus.Rejected, error);
            return newer;
        }

        private bool KeepForLater(JToken value, PlaifulError error, SectionSaveStatus status)
        {
            int failures;
            lock (_gate)
            {
                if (_pending == null) _pending = value; // a newer change wins; it's built on the same base
                failures = ++_failures;
            }

            LastError = error;
            Report(status, error);
            if (error.Code != PlaifulErrorCode.Cancelled)
            {
                var ms = _options.RetryDelay.TotalMilliseconds * Math.Pow(2, Math.Min(failures - 1, 16));
                Schedule(TimeSpan.FromMilliseconds(Math.Min(ms, _options.MaxRetryDelay.TotalMilliseconds)));
            }

            return false;
        }

        private void Schedule(TimeSpan wait)
        {
            CancellationTokenSource timer;
            lock (_gate)
            {
                if (_stopped) return;
                _timer?.Cancel();
                _timer = timer = new CancellationTokenSource();
            }

            Wait(wait, timer.Token);
        }

        private async void Wait(TimeSpan wait, CancellationToken token)
        {
            try
            {
                if (_options.Delay != null) await _options.Delay(wait, token);
                else await Task.Delay(wait, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested) return;
            try
            {
                await FlushAsync();
            }
            catch (Exception e)
            {
                PlaifulLog.Error("The save of section " + Section + " failed: " + e);
            }
        }

        private void RaiseConflict(SectionConflict raw)
        {
            T yours = default;
            T server = default;
            try
            {
                yours = PlayerStateJson.ToObject<T>(raw.YoursJson, _store.Serializer);
                server = PlayerStateJson.ToObject<T>(raw.ServerJson, _store.Serializer);
            }
            catch (Newtonsoft.Json.JsonException e)
            {
                PlaifulLog.Warning("A conflict's values couldn't be read as " + typeof(T).Name + ": " + e.Message);
            }

            var typed = new SectionConflict<T>(raw, yours, server);
            var handler = Conflict;
            if (handler != null)
            {
                foreach (Action<SectionConflict<T>> h in handler.GetInvocationList())
                {
                    try
                    {
                        h(typed);
                    }
                    catch (Exception e)
                    {
                        PlaifulLog.Error("A SectionSaver.Conflict handler threw: " + e);
                    }
                }
            }

            _store.RaiseConflict(typed);
        }

        private void Report(SectionSaveStatus status, PlaifulError error)
        {
            if (IsStopped) return;
            Status = status;
            try
            {
                StatusChanged?.Invoke(status, error);
            }
            catch (Exception e)
            {
                PlaifulLog.Error("A SectionSaver.StatusChanged handler threw: " + e);
            }
        }
    }
}
