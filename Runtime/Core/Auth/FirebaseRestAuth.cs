using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>Settings for a <see cref="FirebaseRestAuth"/>.</summary>
    public sealed class FirebaseRestAuthOptions
    {
        /// <summary>How long before expiry a token is refreshed. Default 5 minutes.</summary>
        public TimeSpan RefreshMargin { get; set; } = TokenTiming.DefaultMargin;

        /// <summary>The clock. Defaults to <see cref="DateTimeOffset.UtcNow"/>.</summary>
        public Func<DateTimeOffset> Clock { get; set; }

        /// <summary>The key the session is saved under. Defaults to <c>plaiful.auth.{projectId}</c>.</summary>
        public string StorageKey { get; set; }

        /// <summary>Endpoints and the optional referer for Firebase's REST API.</summary>
        public FirebaseAuthApiOptions Api { get; set; }
    }

    /// <summary>
    /// The SDK's own player sign-in: Firebase Auth over its REST API for the product's game Firebase project. No
    /// native plugin, so it runs in the editor, on desktop and on mobile. Play first as an anonymous player (a stable
    /// uid, kept on the device across launches), link Google or Apple later to the same uid. ID tokens are refreshed
    /// before they expire; the refresh token is saved through an <see cref="ISessionStore"/>.
    /// </summary>
    public sealed class FirebaseRestAuth : IPlaifulAuth, ICustomTokenAuth
    {
        private const int StoreVersion = 1;
        private readonly FirebaseAuthApi _api;
        private readonly ISessionStore _store;
        private readonly FirebaseRestAuthOptions _options;
        private readonly string _storageKey;
        private readonly object _gate = new object();
        private Session _session;
        private Task<PlaifulResult<string>> _refreshing;

        /// <summary>Creates the provider for the product's game Firebase project.</summary>
        /// <param name="firebase">The project's web config; its <c>webApiKey</c> is required.</param>
        /// <param name="http">The transport.</param>
        /// <param name="store">Where the session is kept between launches. Null keeps it in memory only.</param>
        /// <param name="options">Timing, storage key and endpoints.</param>
        public FirebaseRestAuth(FirebaseWebConfig firebase, IHttp http, ISessionStore store = null, FirebaseRestAuthOptions options = null)
        {
            if (firebase == null) throw new ArgumentNullException(nameof(firebase));
            var key = ConfigValues.Clean(firebase.webApiKey);
            if (key == null) throw new ArgumentException("The Firebase config has no webApiKey.", nameof(firebase));
            _options = options ?? new FirebaseRestAuthOptions();
            _api = new FirebaseAuthApi(http, key, _options.Api);
            _store = store ?? new MemorySessionStore();
            ProjectId = ConfigValues.Clean(firebase.projectId);
            _storageKey = _options.StorageKey ?? "plaiful.auth." + (ProjectId ?? "default");
        }

        /// <inheritdoc />
        public event Action<PlaifulUser> SignedIn;

        /// <inheritdoc />
        public event Action<PlaifulUser> UserChanged;

        /// <summary>The Firebase project this provider signs players in to.</summary>
        public string ProjectId { get; }

        /// <inheritdoc />
        public PlaifulUser User
        {
            get
            {
                lock (_gate) return _session?.User;
            }
        }

        /// <inheritdoc />
        public string Uid => User?.Uid;

        /// <inheritdoc />
        public bool IsSignedIn => User != null;

        /// <inheritdoc />
        public bool IsAnonymous => User?.IsAnonymous ?? false;

        /// <summary>When the current ID token expires, or null when there is none yet.</summary>
        public DateTimeOffset? TokenExpiresAt
        {
            get
            {
                lock (_gate) return _session?.ExpiresAt;
            }
        }

        /// <inheritdoc />
        public async Task<string> GetTokenAsync(bool forceRefresh)
        {
            Session s;
            lock (_gate) s = _session;
            if (s == null) return null;
            var now = Now();
            if (!forceRefresh && s.IdToken != null && !TokenTiming.NeedsRefresh(now, s.ExpiresAt, _options.RefreshMargin)) return s.IdToken;

            var refreshed = await RefreshAsync();
            if (refreshed.Ok) return refreshed.Value;

            // A refresh that failed for now: a token that hasn't expired yet still works.
            lock (_gate) s = _session;
            if (!forceRefresh && s != null && s.IdToken != null && TokenTiming.IsUsable(Now(), s.ExpiresAt)) return s.IdToken;
            if (s == null) return null;
            throw new PlaifulTokenException(refreshed.Error);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> RestoreAsync(CancellationToken cancellationToken = default)
        {
            if (IsSignedIn) return PlaifulResult<PlaifulUser>.Success(User, 0);
            string saved;
            try
            {
                saved = await _store.LoadAsync(_storageKey);
            }
            catch (Exception e)
            {
                return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.NotFound, 0, "session_unreadable", "The saved sign-in couldn't be read: " + e.Message));
            }

            var restored = Session.Parse(saved);
            if (restored == null) return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.NotFound, 0, "no_session", "No player is saved on this device."));
            lock (_gate) _session = restored;

            var refreshed = await RefreshAsync(cancellationToken);
            if (refreshed.Ok || IsSignedIn)
            {
                var user = User;
                RaiseSignedIn(user);
                return refreshed.Ok ? PlaifulResult<PlaifulUser>.Success(user, refreshed.Status) : PlaifulResult<PlaifulUser>.Failure(refreshed.Error);
            }

            return PlaifulResult<PlaifulUser>.Failure(refreshed.Error);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInAnonymouslyAsync(CancellationToken cancellationToken = default)
        {
            var current = User;
            if (current != null) return PlaifulResult<PlaifulUser>.Success(current, 0);
            var r = await _api.SignUpAnonymousAsync(cancellationToken);
            if (!r.Ok) return r.AsFailure<PlaifulUser>();
            var user = await Adopt(r.Value, true);
            RaiseSignedIn(user);
            RaiseChanged(user);
            return PlaifulResult<PlaifulUser>.Success(user, r.Status);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> LinkAsync(IdpCredential credential, CancellationToken cancellationToken = default)
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            var before = User;
            if (before == null)
            {
                return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in to link an account to."));
            }

            string idToken;
            try
            {
                idToken = await GetTokenAsync(false);
            }
            catch (PlaifulTokenException e)
            {
                return PlaifulResult<PlaifulUser>.Failure(e.Error);
            }

            if (idToken == null) return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in."));
            var r = await _api.SignInWithIdpAsync(credential, idToken, cancellationToken);
            if (!r.Ok) return r.AsFailure<PlaifulUser>();
            if (r.Value.Uid != before.Uid)
            {
                return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.InvalidResponse, r.Status, "link_changed_uid",
                    "Firebase linked the credential to a different account (" + r.Value.Uid + "); the player stays " + before.Uid + "."));
            }

            var user = await Adopt(r.Value, false, credential.ProviderId);
            RaiseChanged(user);
            return PlaifulResult<PlaifulUser>.Success(user, r.Status);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInWithCredentialAsync(IdpCredential credential, CancellationToken cancellationToken = default)
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            var r = await _api.SignInWithIdpAsync(credential, null, cancellationToken);
            if (!r.Ok) return r.AsFailure<PlaifulUser>();
            var user = await Adopt(r.Value, false, credential.ProviderId);
            RaiseSignedIn(user);
            RaiseChanged(user);
            return PlaifulResult<PlaifulUser>.Success(user, r.Status);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInWithCustomTokenAsync(string customToken, string providerId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(customToken)) throw new ArgumentNullException(nameof(customToken));
            var before = User;
            var r = await _api.SignInWithCustomTokenAsync(customToken, cancellationToken);
            if (!r.Ok) return r.AsFailure<PlaifulUser>();
            var user = await Adopt(r.Value, false, providerId);
            if (before == null || before.Uid != user.Uid) RaiseSignedIn(user);
            RaiseChanged(user);
            return PlaifulResult<PlaifulUser>.Success(user, r.Status);
        }

        /// <inheritdoc />
        public async Task SignOutAsync()
        {
            bool had;
            lock (_gate)
            {
                had = _session != null;
                _session = null;
            }

            try
            {
                await _store.DeleteAsync(_storageKey);
            }
            catch (Exception e)
            {
                PlaifulLog.Warning("Couldn't forget the saved sign-in: " + e.Message);
            }

            if (had) RaiseChanged(null);
        }

        /// <summary>Reads the account behind the current token from Firebase (<c>accounts:lookup</c>) and updates <see cref="User"/>.</summary>
        public async Task<PlaifulResult<PlaifulUser>> ReloadUserAsync(CancellationToken cancellationToken = default)
        {
            string token;
            try
            {
                token = await GetTokenAsync(false);
            }
            catch (PlaifulTokenException e)
            {
                return PlaifulResult<PlaifulUser>.Failure(e.Error);
            }

            if (token == null) return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in."));
            var r = await _api.LookupAsync(token, cancellationToken);
            if (!r.Ok) return r.AsFailure<PlaifulUser>();
            var providers = new List<string>();
            if (r.Value["providerUserInfo"] is JArray infos)
            {
                foreach (var p in infos)
                {
                    var id = (string)p["providerId"];
                    if (!string.IsNullOrEmpty(id)) providers.Add(id);
                }
            }

            PlaifulUser user;
            lock (_gate)
            {
                if (_session == null) return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in."));
                user = new PlaifulUser(_session.User.Uid, providers.Count == 0, (string)r.Value["email"],
                    r.Value["emailVerified"]?.Type == JTokenType.Boolean && (bool)r.Value["emailVerified"], (string)r.Value["displayName"], providers);
                _session.User = user;
            }

            await Save();
            return PlaifulResult<PlaifulUser>.Success(user, r.Status);
        }

        /// <summary>Refreshes the ID token now (one refresh at a time; concurrent callers share it).</summary>
        public Task<PlaifulResult<string>> RefreshAsync(CancellationToken cancellationToken = default)
        {
            Session session;
            TaskCompletionSource<PlaifulResult<string>> pending;
            lock (_gate)
            {
                if (_session == null) return Task.FromResult(PlaifulResult<string>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in.")));
                if (_refreshing != null) return _refreshing;
                pending = new TaskCompletionSource<PlaifulResult<string>>();
                _refreshing = pending.Task;
                session = _session;
            }

            RunRefresh(session, pending, cancellationToken);
            return pending.Task;
        }

        private async void RunRefresh(Session session, TaskCompletionSource<PlaifulResult<string>> pending, CancellationToken cancellationToken)
        {
            PlaifulResult<string> result;
            try
            {
                result = await RefreshCore(session, cancellationToken);
            }
            catch (Exception e)
            {
                result = PlaifulResult<string>.Failure(PlaifulError.Network("The token refresh failed: " + e.Message));
            }

            lock (_gate)
            {
                if (_refreshing == pending.Task) _refreshing = null;
            }

            pending.TrySetResult(result);
        }

        private async Task<PlaifulResult<string>> RefreshCore(Session session, CancellationToken cancellationToken)
        {
            var r = await _api.RefreshAsync(session.RefreshToken, cancellationToken);
            if (r.Ok)
            {
                lock (_gate)
                {
                    if (_session != session) return PlaifulResult<string>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "signed_out", "The player signed out during the refresh."));
                    Apply(_session, r.Value, null);
                }

                await Save();
                return PlaifulResult<string>.Success(r.Value.IdToken, r.Status);
            }

            if (FirebaseAuthErrors.IsSessionRevoked(r.Error))
            {
                var wasCurrent = false;
                lock (_gate)
                {
                    if (_session == session)
                    {
                        _session = null;
                        wasCurrent = true;
                    }
                }

                if (wasCurrent)
                {
                    PlaifulLog.Warning("The saved player's sign-in was rejected (" + r.Error.ServerCode + "); signed out.");
                    try
                    {
                        await _store.DeleteAsync(_storageKey);
                    }
                    catch (Exception e)
                    {
                        PlaifulLog.Warning("Couldn't forget the saved sign-in: " + e.Message);
                    }

                    RaiseChanged(null);
                }
            }

            return r.AsFailure<string>();
        }

        private async Task<PlaifulUser> Adopt(FirebaseTokens tokens, bool anonymous, string provider = null)
        {
            PlaifulUser user;
            lock (_gate)
            {
                var s = new Session { RefreshToken = tokens.RefreshToken };
                Apply(s, tokens, anonymous ? (bool?)true : false, provider);
                _session = s;
                user = s.User;
            }

            await Save();
            return user;
        }

        private void Apply(Session s, FirebaseTokens tokens, bool? anonymous, string provider = null)
        {
            var claims = IdTokenClaims.Parse(tokens.IdToken);
            s.IdToken = tokens.IdToken;
            s.RefreshToken = tokens.RefreshToken ?? s.RefreshToken;
            s.ExpiresAt = claims?.ExpiresAt ?? Now().AddSeconds(tokens.ExpiresInSeconds);
            var uid = tokens.Uid ?? claims?.Subject ?? s.User?.Uid;
            var providers = new List<string>();
            if (claims != null)
            {
                foreach (var p in claims.Identities)
                {
                    if (p != "email") providers.Add(p);
                }
            }

            if (provider != null && !providers.Contains(provider)) providers.Add(provider);
            if (providers.Count == 0 && s.User != null)
            {
                foreach (var p in s.User.Providers) providers.Add(p);
            }

            var isAnonymous = anonymous ?? (claims != null ? claims.IsAnonymous && providers.Count == 0 : s.User?.IsAnonymous ?? true);
            if (providers.Count > 0) isAnonymous = false;
            s.User = new PlaifulUser(uid, isAnonymous,
                tokens.Email ?? claims?.Email ?? s.User?.Email,
                tokens.EmailVerified || (claims?.EmailVerified ?? false) || (s.User?.EmailVerified ?? false),
                tokens.DisplayName ?? claims?.Name ?? s.User?.DisplayName,
                providers);
        }

        private async Task Save()
        {
            string json;
            lock (_gate)
            {
                if (_session == null) return;
                json = _session.ToJson(ProjectId);
            }

            try
            {
                await _store.SaveAsync(_storageKey, json);
            }
            catch (Exception e)
            {
                PlaifulLog.Warning("Couldn't save the sign-in on this device (the player is signed in until the game closes): " + e.Message);
            }
        }

        private DateTimeOffset Now()
        {
            return _options.Clock != null ? _options.Clock() : DateTimeOffset.UtcNow;
        }

        private void RaiseSignedIn(PlaifulUser user)
        {
            if (user == null) return;
            try
            {
                SignedIn?.Invoke(user);
            }
            catch (Exception e)
            {
                PlaifulLog.Error("A SignedIn handler threw: " + e);
            }
        }

        private void RaiseChanged(PlaifulUser user)
        {
            try
            {
                UserChanged?.Invoke(user);
            }
            catch (Exception e)
            {
                PlaifulLog.Error("A UserChanged handler threw: " + e);
            }
        }

        private sealed class Session
        {
            public string IdToken;
            public string RefreshToken;
            public DateTimeOffset? ExpiresAt;
            public PlaifulUser User;

            public string ToJson(string projectId)
            {
                var providers = new JArray();
                foreach (var p in User.Providers) providers.Add(p);
                return new JObject
                {
                    ["v"] = StoreVersion,
                    ["project"] = projectId,
                    ["uid"] = User.Uid,
                    ["refresh_token"] = RefreshToken,
                    ["anonymous"] = User.IsAnonymous,
                    ["email"] = User.Email,
                    ["email_verified"] = User.EmailVerified,
                    ["display_name"] = User.DisplayName,
                    ["providers"] = providers,
                }.ToString(Formatting.None);
            }

            public static Session Parse(string json)
            {
                if (string.IsNullOrEmpty(json)) return null;
                try
                {
                    if (!(JToken.Parse(json) is JObject o)) return null;
                    var uid = (string)o["uid"];
                    var refresh = (string)o["refresh_token"];
                    if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(refresh)) return null;
                    var providers = new List<string>();
                    if (o["providers"] is JArray a)
                    {
                        foreach (var p in a)
                        {
                            if (p.Type == JTokenType.String) providers.Add((string)p);
                        }
                    }

                    return new Session
                    {
                        RefreshToken = refresh,
                        User = new PlaifulUser(uid, (bool?)o["anonymous"] ?? providers.Count == 0, (string)o["email"], (bool?)o["email_verified"] ?? false, (string)o["display_name"], providers),
                    };
                }
                catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidCastException || e is FormatException)
                {
                    return null;
                }
            }
        }
    }
}
