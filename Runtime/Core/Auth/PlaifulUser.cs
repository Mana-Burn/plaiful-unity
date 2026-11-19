using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>The signed-in player, as their Firebase account describes them.</summary>
    public sealed class PlaifulUser
    {
        /// <summary>Creates a user.</summary>
        public PlaifulUser(string uid, bool isAnonymous, string email = null, bool emailVerified = false, string displayName = null, IReadOnlyList<string> providers = null)
        {
            Uid = uid ?? throw new ArgumentNullException(nameof(uid));
            IsAnonymous = isAnonymous;
            Email = string.IsNullOrEmpty(email) ? null : email;
            EmailVerified = emailVerified;
            DisplayName = string.IsNullOrEmpty(displayName) ? null : displayName;
            Providers = providers ?? Array.Empty<string>();
        }

        /// <summary>The Firebase uid: the player's id everywhere in Plaiful. It stays the same when an account is linked.</summary>
        public string Uid { get; }

        /// <summary>True for a play-first account with no sign-in method linked yet.</summary>
        public bool IsAnonymous { get; }

        /// <summary>The account's email, once a provider that has one (Google, Apple) is linked; otherwise null.</summary>
        public string Email { get; }

        /// <summary>True when the provider verified <see cref="Email"/>.</summary>
        public bool EmailVerified { get; }

        /// <summary>The provider's display name, or null.</summary>
        public string DisplayName { get; }

        /// <summary>The linked sign-in providers, for example <c>google.com</c> or <c>apple.com</c>. Empty when anonymous.</summary>
        public IReadOnlyList<string> Providers { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            return Uid + (IsAnonymous ? " (anonymous)" : Email != null ? " (" + Email + ")" : string.Empty);
        }
    }

    /// <summary>
    /// A sign-in credential from an identity provider, for linking it to the player's account or signing in with
    /// it: a Google ID token, an Apple ID token and its nonce, or another provider's token.
    /// </summary>
    public sealed class IdpCredential
    {
        /// <summary>Firebase's id for Google.</summary>
        public const string GoogleProviderId = "google.com";

        /// <summary>Firebase's id for Apple.</summary>
        public const string AppleProviderId = "apple.com";

        /// <summary>Creates a credential.</summary>
        /// <param name="providerId">The Firebase provider id, for example <c>google.com</c>.</param>
        /// <param name="idToken">The provider's OpenID Connect ID token, or null.</param>
        /// <param name="accessToken">The provider's OAuth access token, or null.</param>
        /// <param name="nonce">The raw nonce the ID token was requested with (Apple), or null.</param>
        public IdpCredential(string providerId, string idToken, string accessToken = null, string nonce = null)
        {
            if (string.IsNullOrEmpty(providerId)) throw new ArgumentNullException(nameof(providerId));
            if (string.IsNullOrEmpty(idToken) && string.IsNullOrEmpty(accessToken))
            {
                throw new ArgumentException("A credential needs an ID token or an access token.", nameof(idToken));
            }

            ProviderId = providerId;
            IdToken = string.IsNullOrEmpty(idToken) ? null : idToken;
            AccessToken = string.IsNullOrEmpty(accessToken) ? null : accessToken;
            Nonce = string.IsNullOrEmpty(nonce) ? null : nonce;
        }

        /// <summary>The Firebase provider id.</summary>
        public string ProviderId { get; }

        /// <summary>The provider's ID token, or null.</summary>
        public string IdToken { get; }

        /// <summary>The provider's access token, or null.</summary>
        public string AccessToken { get; }

        /// <summary>The raw nonce, or null.</summary>
        public string Nonce { get; }

        /// <summary>A Google credential (from Google Sign-In, a browser sign-in, or a platform plugin).</summary>
        public static IdpCredential Google(string idToken, string accessToken = null)
        {
            return new IdpCredential(GoogleProviderId, idToken, accessToken);
        }

        /// <summary>A Sign in with Apple credential: the ID token and the raw (unhashed) nonce it was requested with.</summary>
        public static IdpCredential Apple(string idToken, string rawNonce)
        {
            if (string.IsNullOrEmpty(idToken)) throw new ArgumentNullException(nameof(idToken));
            return new IdpCredential(AppleProviderId, idToken, null, rawNonce);
        }

        /// <summary>
        /// The <c>postBody</c> Firebase's <c>accounts:signInWithIdp</c> takes:
        /// <c>id_token=…&amp;access_token=…&amp;providerId=…&amp;nonce=…</c>, form-encoded.
        /// </summary>
        public string ToPostBody()
        {
            var parts = new List<string>();
            if (IdToken != null) parts.Add("id_token=" + Uri.EscapeDataString(IdToken));
            if (AccessToken != null) parts.Add("access_token=" + Uri.EscapeDataString(AccessToken));
            parts.Add("providerId=" + Uri.EscapeDataString(ProviderId));
            if (Nonce != null) parts.Add("nonce=" + Uri.EscapeDataString(Nonce));
            return string.Join("&", parts);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return ProviderId + " credential";
        }
    }

    /// <summary>
    /// Thrown by a token provider when it can't produce a token for a reason the caller should see (offline, the
    /// sign-in was revoked). <see cref="ApiClient"/> turns it into the failed result carrying <see cref="Error"/>.
    /// </summary>
    public sealed class PlaifulTokenException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public PlaifulTokenException(PlaifulError error)
            : base(error?.Message)
        {
            Error = error ?? throw new ArgumentNullException(nameof(error));
        }

        /// <summary>Why no token could be produced.</summary>
        public PlaifulError Error { get; }
    }

    /// <summary>
    /// A player sign-in the SDK drives: play first as an anonymous player, link Google or Apple later to the same
    /// account (the uid doesn't change, so progress survives), sign out. The REST provider, the WebGL provider and
    /// the Firebase Unity SDK provider implement it. Every call reports failures in its result.
    /// </summary>
    public interface IPlaifulAuth : ITokenProvider
    {
        /// <summary>The signed-in player, or null.</summary>
        PlaifulUser User { get; }

        /// <summary>True when a player is signed in (possibly offline, with the token not yet refreshed).</summary>
        bool IsSignedIn { get; }

        /// <summary>True when the signed-in player is anonymous.</summary>
        bool IsAnonymous { get; }

        /// <summary>Raised when a player becomes signed in: a restored session, a new anonymous player, or a sign-in.</summary>
        event Action<PlaifulUser> SignedIn;

        /// <summary>Raised when the player changes: signed in, linked (no longer anonymous), or signed out (null).</summary>
        event Action<PlaifulUser> UserChanged;

        /// <summary>
        /// Restores the player saved on this device. Fails with <see cref="PlaifulErrorCode.NotFound"/> when there is
        /// none; a network failure leaves the saved player signed in (an outage is not a new account).
        /// </summary>
        Task<PlaifulResult<PlaifulUser>> RestoreAsync(CancellationToken cancellationToken = default);

        /// <summary>Signs a new anonymous player in, or returns the player already signed in.</summary>
        Task<PlaifulResult<PlaifulUser>> SignInAnonymouslyAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Links <paramref name="credential"/> to the signed-in player's account: the uid stays the same and the player
        /// is no longer anonymous. When the credential already belongs to another account the result fails with
        /// <see cref="PlaifulErrorCode.Conflict"/> (<see cref="FirebaseAuthErrors.CredentialInUse"/>).
        /// </summary>
        Task<PlaifulResult<PlaifulUser>> LinkAsync(IdpCredential credential, CancellationToken cancellationToken = default);

        /// <summary>
        /// Signs in with <paramref name="credential"/>'s own account, replacing the current player (for "I already
        /// have an account" on a new device). An anonymous player signed in now is left behind.
        /// </summary>
        Task<PlaifulResult<PlaifulUser>> SignInWithCredentialAsync(IdpCredential credential, CancellationToken cancellationToken = default);

        /// <summary>Signs the player out and forgets them on this device. An anonymous player can't be recovered after this.</summary>
        Task SignOutAsync();
    }

    /// <summary>Starting a player's session the SDK's way.</summary>
    public static class PlaifulAuthStartup
    {
        /// <summary>
        /// Restores the player saved on this device; when there is none, and <paramref name="createAnonymous"/> is
        /// set, signs a new anonymous player in. A saved player who can't be refreshed right now (offline) stays the
        /// player: no new account is made.
        /// </summary>
        public static async Task<PlaifulResult<PlaifulUser>> RestoreOrSignInAnonymouslyAsync(IPlaifulAuth auth, bool createAnonymous, CancellationToken cancellationToken = default)
        {
            if (auth == null) throw new ArgumentNullException(nameof(auth));
            var restored = await auth.RestoreAsync(cancellationToken);
            if (restored.Ok || !createAnonymous) return restored;
            if (auth.IsSignedIn) return restored;
            if (restored.Error.Code != PlaifulErrorCode.NotFound && restored.Error.Code != PlaifulErrorCode.Unauthorized) return restored;
            return await auth.SignInAnonymouslyAsync(cancellationToken);
        }
    }
}
