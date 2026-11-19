using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>A sign-in that can link or sign in with a provider through the browser's popup (the WebGL provider).</summary>
    public interface IPopupAuth
    {
        /// <summary>Links <paramref name="providerId"/> (for example <c>google.com</c>) to the signed-in player through a popup.</summary>
        Task<PlaifulResult<PlaifulUser>> LinkWithPopupAsync(string providerId, CancellationToken cancellationToken = default);

        /// <summary>Signs in with <paramref name="providerId"/>'s account through a popup, replacing the current player.</summary>
        Task<PlaifulResult<PlaifulUser>> SignInWithPopupAsync(string providerId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// The WebGL player's sign-in: the Firebase JS SDK (loaded from gstatic the first time) driven through
    /// <c>PlaifulFirebase.jslib</c>. Anonymous sign-in, the browser's own persistence (IndexedDB), token refresh by the
    /// JS SDK, and Google or Apple linked through a popup (<see cref="IPopupAuth"/>), keeping the uid. Outside a WebGL
    /// player every call reports <see cref="PlaifulErrorCode.NotConfigured"/>.
    /// </summary>
    /// <remarks>
    /// The game's host must be in the Firebase project's Authorized domains. A popup has to start from a click: if the
    /// browser blocks it, it opens on the player's next click.
    /// </remarks>
    public sealed class FirebaseJsAuth : IPlaifulAuth, IPopupAuth
    {
        /// <summary>The Firebase JS SDK version loaded from gstatic by default.</summary>
        public const string DefaultSdkVersion = "10.14.1";

        private static readonly Dictionary<int, TaskCompletionSource<Reply>> Pending = new Dictionary<int, TaskCompletionSource<Reply>>();
        private static int _nextId;
        private readonly FirebaseWebConfig _firebase;
        private readonly string _sdkVersion;
        private Task<Reply> _init;
        private PlaifulUser _user;

        /// <summary>Creates the provider for the game's Firebase project.</summary>
        public FirebaseJsAuth(FirebaseWebConfig firebase, string sdkVersion = DefaultSdkVersion)
        {
            _firebase = firebase ?? throw new ArgumentNullException(nameof(firebase));
            _sdkVersion = string.IsNullOrEmpty(sdkVersion) ? DefaultSdkVersion : sdkVersion;
        }

        /// <summary>True in a WebGL player, where the JS SDK can run.</summary>
        public static bool IsSupported
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        /// <inheritdoc />
        public event Action<PlaifulUser> SignedIn;

        /// <inheritdoc />
        public event Action<PlaifulUser> UserChanged;

        /// <inheritdoc />
        public PlaifulUser User => _user;

        /// <inheritdoc />
        public string Uid => _user?.Uid;

        /// <inheritdoc />
        public bool IsSignedIn => _user != null;

        /// <inheritdoc />
        public bool IsAnonymous => _user?.IsAnonymous ?? false;

        /// <inheritdoc />
        public async Task<string> GetTokenAsync(bool forceRefresh)
        {
            var ready = await Ready();
            if (!ready.Ok) throw new PlaifulTokenException(ready.Error);
            var r = await Call(id => GetIdToken(forceRefresh ? 1 : 0, id));
            if (!r.Ok) throw new PlaifulTokenException(MapError(r.Text));
            return string.IsNullOrEmpty(r.Text) ? null : r.Text;
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> RestoreAsync(CancellationToken cancellationToken = default)
        {
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            if (_user == null) return PlaifulResult<PlaifulUser>.Failure(new PlaifulError(PlaifulErrorCode.NotFound, 0, "no_session", "No player is saved in this browser."));
            Raise(SignedIn, _user);
            return PlaifulResult<PlaifulUser>.Success(_user, 0);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInAnonymouslyAsync(CancellationToken cancellationToken = default)
        {
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            if (_user != null) return PlaifulResult<PlaifulUser>.Success(_user, 0);
            return await UserCall(SignInAnonymously, true);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> LinkAsync(IdpCredential credential, CancellationToken cancellationToken = default)
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            return await UserCall(id => Credential(1, credential.ProviderId, credential.IdToken, credential.AccessToken, credential.Nonce, id), false);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInWithCredentialAsync(IdpCredential credential, CancellationToken cancellationToken = default)
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            return await UserCall(id => Credential(0, credential.ProviderId, credential.IdToken, credential.AccessToken, credential.Nonce, id), true);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> LinkWithPopupAsync(string providerId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(providerId)) throw new ArgumentNullException(nameof(providerId));
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            return await UserCall(id => LinkWithPopup(providerId, id), false);
        }

        /// <inheritdoc />
        public async Task<PlaifulResult<PlaifulUser>> SignInWithPopupAsync(string providerId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(providerId)) throw new ArgumentNullException(nameof(providerId));
            var ready = await Ready();
            if (!ready.Ok) return ready.AsFailure<PlaifulUser>();
            return await UserCall(id => SignInWithPopup(providerId, id), true);
        }

        /// <inheritdoc />
        public async Task SignOutAsync()
        {
            var ready = await Ready();
            if (!ready.Ok) return;
            await Call(SignOut);
            if (_user == null) return;
            _user = null;
            Raise(UserChanged, null);
        }

        /// <summary>Maps a Firebase JS SDK error (<c>{ code, message }</c>) to an error.</summary>
        public static PlaifulError MapError(string json)
        {
            string code = null;
            string message = null;
            try
            {
                if (JToken.Parse(json ?? "null") is JObject o)
                {
                    code = (string)o["code"];
                    message = (string)o["message"];
                }
            }
            catch (JsonException)
            {
                message = json;
            }

            switch (code)
            {
                case "auth/credential-already-in-use":
                case "auth/provider-already-linked":
                    return new PlaifulError(PlaifulErrorCode.Conflict, 0, FirebaseAuthErrors.CredentialInUse,
                        "That account already belongs to another player of this game: sign in with it instead, or link a different one.");
                case "auth/email-already-in-use":
                case "auth/account-exists-with-different-credential":
                    return new PlaifulError(PlaifulErrorCode.Conflict, 0, FirebaseAuthErrors.EmailExists, "An account with that email already exists under another sign-in method.");
                case "auth/popup-closed-by-user":
                case "auth/cancelled-popup-request":
                case "auth/user-cancelled":
                    return PlaifulError.Cancelled();
                case "auth/operation-not-allowed":
                case "auth/admin-restricted-operation":
                    return new PlaifulError(PlaifulErrorCode.NotConfigured, 0, FirebaseAuthErrors.OperationNotAllowed,
                        "This sign-in method is turned off in the game's Firebase project: turn it on in the Firebase console (Authentication > Sign-in method).");
                case "auth/unauthorized-domain":
                    return new PlaifulError(PlaifulErrorCode.NotConfigured, 0, "unauthorized_domain",
                        "This site isn't in the Firebase project's Authorized domains (Authentication > Settings): add the game's host.");
                case "auth/network-request-failed":
                    return PlaifulError.Network("Couldn't reach Firebase Auth.");
                case "auth/user-token-expired":
                case "auth/invalid-user-token":
                case "auth/user-disabled":
                    return new PlaifulError(PlaifulErrorCode.Unauthorized, 0, code, "The player's sign-in is no longer valid: sign in again.");
                case "auth/too-many-requests":
                    return new PlaifulError(PlaifulErrorCode.Throttled, 0, code, "Firebase is throttling sign-ins from this browser; try again later.");
                default:
                    return new PlaifulError(code == "plaiful/not-initialized" ? PlaifulErrorCode.NotConfigured : PlaifulErrorCode.BadRequest, 0, code,
                        "Firebase JS sign-in failed" + (message != null ? ": " + message : "."));
            }
        }

        private static PlaifulUser ReadUser(string json)
        {
            try
            {
                if (!(JToken.Parse(json ?? "null") is JObject o) || string.IsNullOrEmpty((string)o["uid"])) return null;
                var providers = new List<string>();
                if (o["providers"] is JArray a)
                {
                    foreach (var p in a)
                    {
                        var id = (string)p;
                        if (!string.IsNullOrEmpty(id) && id != "firebase") providers.Add(id);
                    }
                }

                return new PlaifulUser((string)o["uid"], (bool?)o["isAnonymous"] ?? providers.Count == 0, (string)o["email"], (bool?)o["emailVerified"] ?? false, (string)o["displayName"], providers);
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidCastException)
            {
                return null;
            }
        }

        private async Task<PlaifulResult<bool>> Ready()
        {
            if (!IsSupported)
            {
                return PlaifulResult<bool>.Failure(PlaifulError.NotConfigured("The Firebase JS sign-in runs in a WebGL player only."));
            }

            if (_init == null)
            {
                var config = new JObject
                {
                    ["apiKey"] = _firebase.webApiKey,
                    ["authDomain"] = _firebase.authDomain,
                    ["projectId"] = _firebase.projectId,
                    ["sdkVersion"] = _sdkVersion,
                }.ToString(Formatting.None);
                _init = Call(id => Init(config, id));
            }

            var r = await _init;
            if (!r.Ok)
            {
                _init = null;
                return PlaifulResult<bool>.Failure(MapError(r.Text));
            }

            if (_user == null && r.Text != null) _user = ReadUser(r.Text);
            return PlaifulResult<bool>.Success(true, 0);
        }

        private async Task<PlaifulResult<PlaifulUser>> UserCall(Action<int> call, bool signIn)
        {
            var r = await Call(call);
            if (!r.Ok) return PlaifulResult<PlaifulUser>.Failure(MapError(r.Text));
            var user = ReadUser(r.Text);
            if (user == null) return PlaifulResult<PlaifulUser>.Failure(PlaifulError.InvalidResponse(0, "Firebase JS returned no user."));
            _user = user;
            if (signIn) Raise(SignedIn, user);
            Raise(UserChanged, user);
            return PlaifulResult<PlaifulUser>.Success(user, 0);
        }

        private static Task<Reply> Call(Action<int> start)
        {
            var tcs = new TaskCompletionSource<Reply>();
            int id;
            lock (Pending)
            {
                id = ++_nextId;
                Pending[id] = tcs;
            }

            try
            {
                start(id);
            }
            catch (Exception e)
            {
                lock (Pending) Pending.Remove(id);
                tcs.TrySetResult(new Reply(false, new JObject { ["code"] = "plaiful/bridge", ["message"] = e.Message }.ToString(Formatting.None)));
            }

            return tcs.Task;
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

        [AOT.MonoPInvokeCallback(typeof(ResultCallback))]
        private static void OnResult(int id, int ok, IntPtr text)
        {
            string value = null;
            if (text != IntPtr.Zero)
            {
                value = Marshal.PtrToStringUTF8(text);
                Free(text);
            }

            TaskCompletionSource<Reply> tcs;
            lock (Pending)
            {
                if (!Pending.TryGetValue(id, out tcs)) return;
                Pending.Remove(id);
            }

            tcs.TrySetResult(new Reply(ok != 0, value == "null" ? null : value));
        }

        private delegate void ResultCallback(int id, int ok, IntPtr text);

        private readonly struct Reply
        {
            public Reply(bool ok, string text)
            {
                Ok = ok;
                Text = text;
            }

            public bool Ok { get; }

            public string Text { get; }
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern void PlaifulFirebase_Init(string configJson, ResultCallback callback, int id);
        [DllImport("__Internal")] private static extern void PlaifulFirebase_GetIdToken(int force, int id);
        [DllImport("__Internal")] private static extern void PlaifulFirebase_SignInAnonymously(int id);
        [DllImport("__Internal")] private static extern void PlaifulFirebase_LinkWithPopup(string providerId, int id);
        [DllImport("__Internal")] private static extern void PlaifulFirebase_SignInWithPopup(string providerId, int id);
        [DllImport("__Internal")] private static extern void PlaifulFirebase_Credential(int link, string providerId, string idToken, string accessToken, string nonce, int id);
        [DllImport("__Internal")] private static extern void PlaifulFirebase_SignOut(int id);
        [DllImport("__Internal")] private static extern void PlaifulFirebase_Free(IntPtr ptr);

        private static void Init(string config, int id) => PlaifulFirebase_Init(config, OnResult, id);
        private static void GetIdToken(int force, int id) => PlaifulFirebase_GetIdToken(force, id);
        private static void SignInAnonymously(int id) => PlaifulFirebase_SignInAnonymously(id);
        private static void LinkWithPopup(string providerId, int id) => PlaifulFirebase_LinkWithPopup(providerId, id);
        private static void SignInWithPopup(string providerId, int id) => PlaifulFirebase_SignInWithPopup(providerId, id);
        private static void Credential(int link, string providerId, string idToken, string accessToken, string nonce, int id) => PlaifulFirebase_Credential(link, providerId, idToken, accessToken, nonce, id);
        private static void SignOut(int id) => PlaifulFirebase_SignOut(id);
        private static void Free(IntPtr ptr) => PlaifulFirebase_Free(ptr);
#else
        private static void Init(string config, int id) => Unsupported(id);
        private static void GetIdToken(int force, int id) => Unsupported(id);
        private static void SignInAnonymously(int id) => Unsupported(id);
        private static void LinkWithPopup(string providerId, int id) => Unsupported(id);
        private static void SignInWithPopup(string providerId, int id) => Unsupported(id);
        private static void Credential(int link, string providerId, string idToken, string accessToken, string nonce, int id) => Unsupported(id);
        private static void SignOut(int id) => Unsupported(id);
        private static void Free(IntPtr ptr)
        {
            // Nothing is allocated outside WebGL.
        }

        private static void Unsupported(int id)
        {
            TaskCompletionSource<Reply> tcs;
            lock (Pending)
            {
                if (!Pending.TryGetValue(id, out tcs)) return;
                Pending.Remove(id);
            }

            tcs.TrySetResult(new Reply(false, "{\"code\":\"plaiful/not-initialized\",\"message\":\"The Firebase JS sign-in runs in a WebGL player only.\"}"));
            _ = (ResultCallback)OnResult; // keeps OnResult referenced outside WebGL
        }
#endif
    }
}
