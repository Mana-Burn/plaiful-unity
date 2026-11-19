using System;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>What a sign-in provider is created from.</summary>
    public sealed class PlaifulAuthContext
    {
        /// <summary>The environment's settings (its <c>firebase</c> block names the game's project).</summary>
        public EnvironmentConfig Settings { get; set; }

        /// <summary>The environment.</summary>
        public PlaifulEnvironment Environment { get; set; }

        /// <summary>The transport.</summary>
        public IHttp Http { get; set; }

        /// <summary>Where the session is kept on the device.</summary>
        public ISessionStore Store { get; set; }
    }

    /// <summary>
    /// Chooses the player sign-in provider: one an add-on registered (the Firebase Unity SDK provider, when the
    /// <c>PLAIFUL_FIREBASE_SDK</c> define is set), else the Firebase JS SDK in a WebGL player, else the REST provider.
    /// </summary>
    public static class PlaifulAuthFactory
    {
        /// <summary>
        /// A provider factory that replaces the default (the Firebase Unity SDK adapter sets it). Returning null falls
        /// back to the default.
        /// </summary>
        public static Func<PlaifulAuthContext, IPlaifulAuth> Override { get; set; }

        /// <summary>The provider for <paramref name="context"/>, or null when the config has no Firebase web API key.</summary>
        public static IPlaifulAuth Create(PlaifulAuthContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            var fb = context.Settings?.firebase;
            var custom = Override?.Invoke(context);
            if (custom != null) return custom;
            if (fb == null || ConfigValues.Clean(fb.webApiKey) == null) return null;
            if (FirebaseJsAuth.IsSupported) return new FirebaseJsAuth(fb);
            return new FirebaseRestAuth(fb, context.Http ?? new UnityHttp(), context.Store ?? new PlayerPrefsSessionStore());
        }
    }

    /// <summary>
    /// <c>Plaiful.Auth</c>: the player's sign-in. Play first (an anonymous player, kept on the device), then link
    /// Google or Apple to the same account so progress survives. Every call completes on the main thread and reports
    /// failures in its result. When the game signs players in itself (<c>PlaifulStartOptions.TokenProvider</c>),
    /// <see cref="Provider"/> is null and these calls report <see cref="PlaifulErrorCode.NotConfigured"/>.
    /// </summary>
    public sealed class PlaifulAuth
    {
        private readonly GoogleSignInConfig _google;
        private readonly IHttp _http;

        /// <summary>Wraps <paramref name="provider"/> (null when the game supplies its own token provider).</summary>
        public PlaifulAuth(IPlaifulAuth provider, GoogleSignInConfig google = null, IHttp http = null)
        {
            Provider = provider;
            _google = google ?? new GoogleSignInConfig();
            _http = http;
            if (provider == null) return;
            provider.SignedIn += user => OnMain(() => SignedIn?.Invoke(user));
            provider.UserChanged += user => OnMain(() => UserChanged?.Invoke(user));
        }

        /// <summary>Raised on the main thread when a player becomes signed in.</summary>
        public event Action<PlaifulUser> SignedIn;

        /// <summary>Raised on the main thread when the player changes (signed in, linked, signed out: null).</summary>
        public event Action<PlaifulUser> UserChanged;

        /// <summary>The provider in use, or null when the game signs players in itself.</summary>
        public IPlaifulAuth Provider { get; }

        /// <summary>The signed-in player, or null.</summary>
        public PlaifulUser User => Provider?.User;

        /// <summary>The signed-in player's uid, or null.</summary>
        public string Uid => Provider?.Uid;

        /// <summary>True when a player is signed in.</summary>
        public bool IsSignedIn => Provider != null && Provider.IsSignedIn;

        /// <summary>True when the signed-in player hasn't linked an account yet.</summary>
        public bool IsAnonymous => Provider != null && Provider.IsAnonymous;

        /// <summary>Why the automatic sign-in at start failed, or null.</summary>
        public PlaifulError LastError { get; private set; }

        /// <summary>
        /// Restores the player saved on this device; with <paramref name="createAnonymous"/>, signs a new anonymous
        /// player in when there is none (an offline launch keeps the saved player: no new account). A failure is kept
        /// in <see cref="LastError"/>. <c>Plaiful.StartAsync</c> calls this.
        /// </summary>
        public async Task<PlaifulResult<PlaifulUser>> RestoreAsync(bool createAnonymous = true, CancellationToken cancellationToken = default)
        {
            if (Provider == null) return await Main(Task.FromResult(NoProvider()));
            var r = await Main(PlaifulAuthStartup.RestoreOrSignInAnonymouslyAsync(Provider, createAnonymous, cancellationToken));
            LastError = r.Ok || (!createAnonymous && r.Error.Code == PlaifulErrorCode.NotFound) ? null : r.Error;
            return r;
        }

        /// <summary>
        /// Gets a Google credential for <see cref="LinkGoogleAsync"/> and <see cref="SignInWithGoogleAsync"/>. By default
        /// the editor and desktop builds use <see cref="GoogleDesktopSignIn"/> with the config's OAuth client; on mobile set
        /// it to the Firebase Unity SDK's or a Google Sign-In plugin's result. Unused in WebGL (the popup does it).
        /// </summary>
        public Func<CancellationToken, Task<PlaifulResult<IdpCredential>>> GoogleCredentialSource { get; set; }

        /// <summary>
        /// Gets a Sign in with Apple credential (the ID token and its raw nonce) from the game's Apple plugin, for
        /// <see cref="LinkAppleAsync"/>. Unset by default; WebGL uses the popup instead. The Firebase project needs
        /// Apple turned on.
        /// </summary>
        public Func<CancellationToken, Task<PlaifulResult<IdpCredential>>> AppleCredentialSource { get; set; }

        /// <summary>Signs a new anonymous player in (or returns the one signed in).</summary>
        public Task<PlaifulResult<PlaifulUser>> SignInAnonymouslyAsync(CancellationToken cancellationToken = default)
        {
            return Run(p => p.SignInAnonymouslyAsync(cancellationToken));
        }

        /// <summary>
        /// Links a Google account to the signed-in player, keeping the uid: the editor and desktop open the browser,
        /// WebGL a popup, mobile uses <see cref="GoogleCredentialSource"/>. Call it from a button.
        /// </summary>
        public Task<PlaifulResult<PlaifulUser>> LinkGoogleAsync(CancellationToken cancellationToken = default)
        {
            return LinkProviderAsync(IdpCredential.GoogleProviderId, GoogleCredentialSource ?? DefaultGoogleSource(), cancellationToken);
        }

        /// <summary>Links an Apple account to the signed-in player (WebGL: a popup; elsewhere <see cref="AppleCredentialSource"/>).</summary>
        public Task<PlaifulResult<PlaifulUser>> LinkAppleAsync(CancellationToken cancellationToken = default)
        {
            return LinkProviderAsync(IdpCredential.AppleProviderId, AppleCredentialSource, cancellationToken);
        }

        /// <summary>Links a credential the game already has (a platform plugin's Google or Apple token) to the signed-in player.</summary>
        public Task<PlaifulResult<PlaifulUser>> LinkAsync(IdpCredential credential, CancellationToken cancellationToken = default)
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            return Run(p => p.LinkAsync(credential, cancellationToken));
        }

        /// <summary>
        /// Signs in with a Google account's own player, replacing the current one (for a player who linked Google on
        /// another device). An anonymous player signed in now is left behind.
        /// </summary>
        public async Task<PlaifulResult<PlaifulUser>> SignInWithGoogleAsync(CancellationToken cancellationToken = default)
        {
            if (Provider is IPopupAuth popup) return await Main(popup.SignInWithPopupAsync(IdpCredential.GoogleProviderId, cancellationToken));
            var source = GoogleCredentialSource ?? DefaultGoogleSource();
            if (source == null) return await Main(Task.FromResult(NoSource("Google")));
            var credential = await source(cancellationToken);
            if (!credential.Ok) return await Main(Task.FromResult(credential.AsFailure<PlaifulUser>()));
            return await SignInWithCredentialAsync(credential.Value, cancellationToken);
        }

        /// <summary>Signs in with a credential's own player, replacing the current one.</summary>
        public Task<PlaifulResult<PlaifulUser>> SignInWithCredentialAsync(IdpCredential credential, CancellationToken cancellationToken = default)
        {
            if (credential == null) throw new ArgumentNullException(nameof(credential));
            return Run(p => p.SignInWithCredentialAsync(credential, cancellationToken));
        }

        /// <summary>Signs the player out and forgets them on this device (an anonymous player can't be recovered).</summary>
        public async Task SignOutAsync()
        {
            if (Provider != null) await Provider.SignOutAsync();
            await MainThreadDispatcher.SwitchToMainThread();
        }

        private async Task<PlaifulResult<PlaifulUser>> LinkProviderAsync(string providerId, Func<CancellationToken, Task<PlaifulResult<IdpCredential>>> source, CancellationToken cancellationToken)
        {
            if (Provider == null) return await Main(Task.FromResult(NoProvider()));
            if (Provider is IPopupAuth popup) return await Main(popup.LinkWithPopupAsync(providerId, cancellationToken));
            if (source == null) return await Main(Task.FromResult(NoSource(providerId == IdpCredential.AppleProviderId ? "Apple" : "Google")));
            var credential = await source(cancellationToken);
            if (!credential.Ok) return await Main(Task.FromResult(credential.AsFailure<PlaifulUser>()));
            return await Main(Provider.LinkAsync(credential.Value, cancellationToken));
        }

        private Func<CancellationToken, Task<PlaifulResult<IdpCredential>>> DefaultGoogleSource()
        {
            if (!GoogleDesktopSignIn.IsSupported) return null;
            var signIn = new GoogleDesktopSignIn(_google.desktopClientId, _google.desktopClientSecret, _http);
            return ct => signIn.GetCredentialAsync(ct);
        }

        private async Task<PlaifulResult<PlaifulUser>> Run(Func<IPlaifulAuth, Task<PlaifulResult<PlaifulUser>>> call)
        {
            if (Provider == null) return await Main(Task.FromResult(NoProvider()));
            return await Main(call(Provider));
        }

        private static async Task<T> Main<T>(Task<T> task)
        {
            var r = await task;
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        private static PlaifulResult<PlaifulUser> NoProvider()
        {
            return PlaifulResult<PlaifulUser>.Failure(PlaifulError.NotConfigured(
                "The SDK's sign-in isn't in use: the config has no firebase.webApiKey, or the game signs players in itself (PlaifulStartOptions.TokenProvider)."));
        }

        private static PlaifulResult<PlaifulUser> NoSource(string provider)
        {
            return PlaifulResult<PlaifulUser>.Failure(PlaifulError.NotConfigured(
                "No " + provider + " sign-in on this platform: set Plaiful.Auth." + provider + "CredentialSource to your " + provider + " sign-in plugin's result."));
        }

        private static void OnMain(Action action)
        {
            if (MainThreadDispatcher.IsMainThread) action();
            else MainThreadDispatcher.Post(action);
        }
    }
}
