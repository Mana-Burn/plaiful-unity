#if PLAIFUL_FIREBASE_SDK
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Firebase;
using Firebase.Auth;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>
    /// The player sign-in for a game that already uses the Firebase Unity SDK (as Mana Burn does): anonymous sign-in,
    /// linking a Google or Apple credential (from the game's sign-in plugin) to the same uid, the SDK's own persistence
    /// and token refresh. Compiled only when the <c>PLAIFUL_FIREBASE_SDK</c> scripting define is set; it then replaces the
    /// REST provider as <c>Plaiful.Auth</c>'s default. Written against Firebase Unity SDK 11 to 13 (<c>AuthResult</c>).
    /// </summary>
    public sealed class FirebaseSdkAuth : IPlaifulAuth, ICustomTokenAuth
    {
        private readonly FirebaseWebConfig _config;
        private readonly bool _useDefaultApp;
        private FirebaseAuth _auth;
        private Task<PlaifulResult<bool>> _ready;
        private string _lastUid;

        /// <summary>Creates the provider.</summary>
        /// <param name="config">The game's Firebase project, as Plaiful knows it.</param>
        /// <param name="useDefaultApp">
        /// Use the app the Firebase SDK configures from <c>google-services.json</c> / <c>GoogleService-Info.plist</c>
        /// (the usual case). False creates a named app from <paramref name="config"/> instead.
        /// </param>
        public FirebaseSdkAuth(FirebaseWebConfig config, bool useDefaultApp = true)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _useDefaultApp = useDefaultApp;
        }

        /// <inheritdoc />
        public event Action<PlaifulUser> SignedIn;

        /// <inheritdoc />
        public event Action<PlaifulUser> UserChanged;

        /// <inheritdoc />
        public PlaifulUser User => ToUser(_auth?.CurrentUser);

        /// <inheritdoc />
        public string Uid => _auth?.CurrentUser?.UserId;

        /// <inheritdoc />
        public bool IsSignedIn => _auth?.CurrentUser != null;

        /// <inheritdoc />
        public bool IsAnonymous => _auth?.CurrentUser?.IsAnonymous ?? false;

        /// <inheritdoc />
        public async Task<string> GetTokenAsync(bool forceRefresh)
        {
            var ready = await Ready();
            if (!ready.Ok) throw new PlaifulTokenException(ready.Error);
            var user = _auth.CurrentUser;
            if (user == null) return null;
            try
            {
                return await user.TokenAsync(forceRefresh);
            }
            catch (Exception e)
            {
                throw new PlaifulTokenException(Map(e));
            }
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> RestoreAsync(CancellationToken cancellationToken = default)
        {
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            var user = User;
            if (user == null) return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.NotFound, 0, "no_session", "No player is saved on this device."));
            Raise(SignedIn, user);
            return PlaifulResult<PlaifulUser>.Success(user, 0);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInAnonymouslyAsync(CancellationToken cancellationToken = default)
        {
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            if (IsSignedIn) return PlaifulResult<PlaifulUser>.Success(User, 0);
            try
            {
                var result = await _auth.SignInAnonymouslyAsync();
                return Done(result.User, true);
            }
            catch (Exception e)
            {
                return PlaifulResult<PlaifulUser>.Failure(Map(e));
            }
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> LinkAsync(IdpCredential credential, CancellationToken cancellationToken = default)
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            var user = _auth.CurrentUser;
            if (user == null) return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.Unauthorized, 0, "not_signed_in", "Nobody is signed in to link an account to."));
            try
            {
                var result = await user.LinkWithCredentialAsync(ToCredential(credential));
                return Done(result.User, false);
            }
            catch (Exception e)
            {
                return PlaifulResult<PlaifulUser>.Failure(Map(e));
            }
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInWithCredentialAsync(IdpCredential credential, CancellationToken cancellationToken = default)
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            try
            {
                var result = await _auth.SignInAndRetrieveDataWithCredentialAsync(ToCredential(credential));
                return Done(result.User, true);
            }
            catch (Exception e)
            {
                return PlaifulResult<PlaifulUser>.Failure(Map(e));
            }
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInWithCustomTokenAsync(string customToken, string providerId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(customToken)) throw new ArgumentNullException(nameof(customToken));
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            try
            {
                var result = await _auth.SignInWithCustomTokenAsync(customToken);
                return Done(result.User, true);
            }
            catch (Exception e)
            {
                return PlaifulResult<PlaifulUser>.Failure(Map(e));
            }
        }

        /// <inheritdoc />
        public async Task SignOutAsync()
        {
            var ready = await Ready();
            if (!ready.Ok) return;
            _auth.SignOut();
        }

        private Task<PlaifulResult<bool>> Ready()
        {
            return _ready ?? (_ready = Init());
        }

        private async Task<PlaifulResult<bool>> Init()
        {
            try
            {
                var status = await FirebaseApp.CheckAndFixDependenciesAsync();
                if (status != DependencyStatus.Available)
                {
                    _ready = null;
                    return PlaifulResult<bool>.Failure(PlaifulError.NotConfigured("The Firebase Unity SDK isn't usable on this device: " + status + "."));
                }

                var app = _useDefaultApp
                    ? FirebaseApp.DefaultInstance
                    : FirebaseApp.Create(new AppOptions { ApiKey = _config.webApiKey, ProjectId = _config.projectId }, "plaiful-" + _config.projectId);
                var projectId = app.Options?.ProjectId;
                if (!string.IsNullOrEmpty(projectId) && !string.IsNullOrEmpty(_config.projectId) && projectId != _config.projectId)
                {
                    PlaifulLog.Warning("The Firebase Unity SDK is set up for project " + projectId + ", but the Plaiful config names " + _config.projectId +
                                       ": the game's routes will refuse its tokens (403 wrong_firebase_project).");
                }

                _auth = FirebaseAuth.GetAuth(app);
                _lastUid = _auth.CurrentUser?.UserId;
                _auth.StateChanged += OnStateChanged;
                return PlaifulResult<bool>.Success(true, 0);
            }
            catch (Exception e)
            {
                _ready = null;
                return PlaifulResult<bool>.Failure(PlaifulError.NotConfigured("The Firebase Unity SDK couldn't start: " + e.GetBaseException().Message));
            }
        }

        private void OnStateChanged(object sender, EventArgs e)
        {
            var uid = _auth?.CurrentUser?.UserId;
            if (uid == _lastUid) return;
            _lastUid = uid;
            Raise(UserChanged, User);
        }

        private PlaifulResult<PlaifulUser> Done(FirebaseUser firebaseUser, bool signIn)
        {
            var user = ToUser(firebaseUser);
            if (user == null) return PlaifulResult<PlaifulUser>.Failure(PlaifulError.InvalidResponse(0, "The Firebase Unity SDK returned no user."));
            _lastUid = user.Uid;
            if (signIn) Raise(SignedIn, user);
            Raise(UserChanged, user);
            return PlaifulResult<PlaifulUser>.Success(user, 0);
        }

        private static Credential ToCredential(IdpCredential c)
        {
            if (c.ProviderId == IdpCredential.GoogleProviderId) return GoogleAuthProvider.GetCredential(c.IdToken, c.AccessToken);
            return OAuthProvider.GetCredential(c.ProviderId, c.IdToken, c.Nonce, c.AccessToken);
        }

        private static PlaifulUser ToUser(FirebaseUser u)
        {
            if (u == null) return null;
            var providers = new List<string>();
            foreach (var info in u.ProviderData)
            {
                if (info != null && !string.IsNullOrEmpty(info.ProviderId) && info.ProviderId != "firebase") providers.Add(info.ProviderId);
            }

            return new PlaifulUser(u.UserId, u.IsAnonymous, u.Email, u.IsEmailVerified, u.DisplayName, providers);
        }

        private static PlaifulError Map(Exception e)
        {
            var fe = e.GetBaseException() as FirebaseException;
            if (fe == null) return PlaifulError.Network("Firebase sign-in failed: " + e.GetBaseException().Message);
            switch ((AuthError)fe.ErrorCode)
            {
                case AuthError.CredentialAlreadyInUse:
                case AuthError.ProviderAlreadyLinked:
                    return new PlaifulError(PlaifulErrorCode.Conflict, 0, FirebaseAuthErrors.CredentialInUse,
                        "That account already belongs to another player of this game: sign in with it instead, or link a different one.");
                case AuthError.EmailAlreadyInUse:
                case AuthError.AccountExistsWithDifferentCredentials:
                    return new PlaifulError(PlaifulErrorCode.Conflict, 0, FirebaseAuthErrors.EmailExists, "An account with that email already exists under another sign-in method.");
                case AuthError.OperationNotAllowed:
                    return new PlaifulError(PlaifulErrorCode.NotConfigured, 0, FirebaseAuthErrors.OperationNotAllowed,
                        "This sign-in method is turned off in the game's Firebase project: turn it on in the Firebase console (Authentication > Sign-in method).");
                case AuthError.NetworkRequestFailed:
                    return PlaifulError.Network("Couldn't reach Firebase Auth.");
                case AuthError.UserTokenExpired:
                case AuthError.InvalidUserToken:
                case AuthError.UserDisabled:
                case AuthError.UserNotFound:
                    return new PlaifulError(PlaifulErrorCode.Unauthorized, 0, ((AuthError)fe.ErrorCode).ToString(), "The player's sign-in is no longer valid: sign in again.");
                default:
                    return new PlaifulError(PlaifulErrorCode.BadRequest, 0, ((AuthError)fe.ErrorCode).ToString(), "Firebase sign-in failed: " + fe.Message);
            }
        }

        private static void Raise(Action<PlaifulUser> handler, PlaifulUser user)
        {
            try
            {
                handler?.Invoke(user);
            }
            catch (Exception e)
            {
                PlaifulLog.Error("A sign-in event handler threw: " + e);
            }
        }
    }

    /// <summary>Makes <see cref="FirebaseSdkAuth"/> the default provider when this assembly is compiled.</summary>
    internal static class FirebaseSdkAuthRegistration
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            PlaifulAuthFactory.Override = context =>
            {
                var fb = context.Settings?.firebase;
                return fb != null && !string.IsNullOrEmpty(fb.projectId) ? new FirebaseSdkAuth(fb) : null;
            };
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterForEditor()
        {
            Register();
        }
#endif
    }
}
#endif
