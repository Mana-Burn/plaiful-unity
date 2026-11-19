using System;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>Where a <see cref="ProfileSaver"/> stands.</summary>
    public enum ProfileSaveStatus
    {
        /// <summary>Everything is saved.</summary>
        Saved,

        /// <summary>A change is waiting for the debounce.</summary>
        Pending,

        /// <summary>A save is in flight.</summary>
        Saving,

        /// <summary>The server throttled the save (<c>429</c>). The change is kept and goes with the next change or flush; it isn't retried by itself.</summary>
        Throttled,

        /// <summary>Another save won (<c>409</c>). The server's copy was reloaded into <see cref="ProfileSaver.Current"/>; saving stops until <see cref="ProfileSaver.ReloadAsync"/>.</summary>
        Conflict,

        /// <summary>A save failed (network, server). Saving stops until <see cref="ProfileSaver.ReloadAsync"/>: a failed save may still have landed.</summary>
        Error,

        /// <summary>The player's sign-in or access was refused (<c>401</c>, <c>403</c>). Saving stops.</summary>
        AuthError,
    }

    /// <summary>Settings for a <see cref="ProfileSaver"/>.</summary>
    public sealed class ProfileSaverOptions
    {
        /// <summary>How long changes are gathered before a save. Default 600 ms.</summary>
        public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(600);

        /// <summary>The timer. Defaults to <see cref="Task.Delay(TimeSpan, CancellationToken)"/>; the Unity layer uses its dispatcher.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; }
    }

    /// <summary>
    /// Debounced, serialized, versioned profile saves. <see cref="Change"/> gathers fields into a draft and restarts
    /// the debounce; one save is in flight at a time, always against the last version the server confirmed. A
    /// conflict reloads the server's copy and stops saving (never overwrites); an error stops saving until
    /// <see cref="ReloadAsync"/>; a <c>429</c> keeps the draft for the next change or flush.
    /// </summary>
    public sealed class ProfileSaver : IDisposable
    {
        private readonly IProfileStore _store;
        private readonly ProfileSaverOptions _options;
        private readonly object _gate = new object();
        private PlayerProfile _profile;
        private ProfileFields _pending;
        private bool _busy;
        private bool _stopped;
        private bool _blocked;
        private CancellationTokenSource _timer;

        /// <summary>Creates a saver for a profile the server returned.</summary>
        public ProfileSaver(PlayerProfile profile, IProfileStore store, ProfileSaverOptions options = null)
        {
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _options = options ?? new ProfileSaverOptions();
            Status = ProfileSaveStatus.Saved;
        }

        /// <summary>
        /// Raised on every change of <see cref="Status"/>, with the server's profile when a save or reload returned one,
        /// and the error when one failed.
        /// </summary>
        public event Action<ProfileSaveStatus, PlayerProfile, PlaifulError> StatusChanged;

        /// <summary>The last profile the server confirmed.</summary>
        public PlayerProfile Current
        {
            get
            {
                lock (_gate) return _profile;
            }
        }

        /// <summary>The current status.</summary>
        public ProfileSaveStatus Status { get; private set; }

        /// <summary>The last failure, or null.</summary>
        public PlaifulError LastError { get; private set; }

        /// <summary>True after a conflict or an error: changes are ignored until <see cref="ReloadAsync"/>.</summary>
        public bool IsBlocked
        {
            get
            {
                lock (_gate) return _blocked;
            }
        }

        /// <summary>True while a change waits to be saved.</summary>
        public bool HasPendingChanges
        {
            get
            {
                lock (_gate) return _pending != null && !_pending.IsEmpty;
            }
        }

        /// <summary>Adds <paramref name="fields"/> to the draft (newer fields win) and restarts the debounce.</summary>
        public void Change(ProfileFields fields)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            CancellationTokenSource timer;
            lock (_gate)
            {
                if (_stopped || _blocked) return;
                _pending = _pending == null ? fields.Clone() : _pending.MergedWith(fields);
                _timer?.Cancel();
                _timer = timer = new CancellationTokenSource();
            }

            Report(ProfileSaveStatus.Pending, null, null);
            Debounce(timer.Token);
        }

        /// <summary>Saves the draft now (no-op when there's nothing to save, a save is in flight, or saving is blocked).</summary>
        public async Task FlushAsync()
        {
            ProfileFields fields;
            long version;
            lock (_gate)
            {
                if (_stopped || _busy || _blocked || _pending == null || _pending.IsEmpty) return;
                _timer?.Cancel();
                _timer = null;
                _busy = true;
                fields = _pending;
                _pending = null;
                version = _profile.ProfileVersion;
            }

            var again = false;
            try
            {
                Report(ProfileSaveStatus.Saving, null, null);
                PlaifulResult<PlayerProfile> r;
                try
                {
                    r = await _store.SaveAsync(version, fields);
                }
                catch (Exception e)
                {
                    r = PlaifulResult<PlayerProfile>.Failure(PlaifulError.Network("The save failed: " + e.Message));
                }

                if (IsStopped) return;
                if (r.Ok)
                {
                    bool newer;
                    lock (_gate)
                    {
                        _profile = r.Value;
                        newer = _pending != null && !_pending.IsEmpty;
                    }

                    // Don't report "saved" over a newer draft while an older save finishes.
                    Report(newer ? ProfileSaveStatus.Pending : ProfileSaveStatus.Saved, r.Value, null);
                    again = newer;
                    return;
                }

                var e2 = r.Error;
                if (e2.Code == PlaifulErrorCode.Throttled)
                {
                    lock (_gate) _pending = _pending == null ? fields : fields.MergedWith(_pending);
                    Report(ProfileSaveStatus.Throttled, null, e2);
                    return;
                }

                lock (_gate)
                {
                    _blocked = true;
                    _pending = null;
                }

                if (e2.Code == PlaifulErrorCode.Conflict && e2.ServerCode == ProfileClient.ConflictCode)
                {
                    var latest = await LoadSafe();
                    if (IsStopped) return;
                    if (latest.Ok)
                    {
                        lock (_gate) _profile = latest.Value;
                        Report(ProfileSaveStatus.Conflict, latest.Value, e2);
                    }
                    else
                    {
                        Report(ProfileSaveStatus.Error, null, latest.Error);
                    }

                    return;
                }

                var auth = e2.Code == PlaifulErrorCode.Unauthorized || e2.Code == PlaifulErrorCode.Forbidden;
                Report(auth ? ProfileSaveStatus.AuthError : ProfileSaveStatus.Error, null, e2);
            }
            finally
            {
                lock (_gate) _busy = false;
                if (again) await FlushAsync();
            }
        }

        /// <summary>
        /// The player's choice after a conflict or error: drops the draft, reloads the server's copy, and lets saving
        /// resume. Returns the reloaded profile, or null.
        /// </summary>
        public async Task<PlayerProfile> ReloadAsync()
        {
            lock (_gate)
            {
                if (_stopped || _busy) return null;
                _busy = true;
                _pending = null;
                _timer?.Cancel();
                _timer = null;
            }

            try
            {
                var r = await LoadSafe();
                if (IsStopped) return null;
                if (r.Ok)
                {
                    lock (_gate)
                    {
                        _profile = r.Value;
                        _blocked = false;
                    }

                    Report(ProfileSaveStatus.Saved, r.Value, null);
                    return r.Value;
                }

                lock (_gate) _blocked = true;
                Report(ProfileSaveStatus.Error, null, r.Error);
                return null;
            }
            finally
            {
                lock (_gate) _busy = false;
            }
        }

        /// <summary>Stops the saver: drops the draft and the timer. Nothing further is saved or reported.</summary>
        public void Stop()
        {
            lock (_gate)
            {
                _stopped = true;
                _pending = null;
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

        private async void Debounce(CancellationToken token)
        {
            try
            {
                if (_options.Delay != null) await _options.Delay(_options.Debounce, token);
                else await Task.Delay(_options.Debounce, token);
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
                PlaifulLog.Error("The profile save failed: " + e);
            }
        }

        private async Task<PlaifulResult<PlayerProfile>> LoadSafe()
        {
            try
            {
                return await _store.LoadAsync();
            }
            catch (Exception e)
            {
                return PlaifulResult<PlayerProfile>.Failure(PlaifulError.Network("The reload failed: " + e.Message));
            }
        }

        private void Report(ProfileSaveStatus status, PlayerProfile profile, PlaifulError error)
        {
            if (IsStopped) return;
            Status = status;
            if (error != null) LastError = error;
            try
            {
                StatusChanged?.Invoke(status, profile, error);
            }
            catch (Exception e)
            {
                PlaifulLog.Error("A ProfileSaver.StatusChanged handler threw: " + e);
            }
        }
    }
}
