using System;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>
    /// Supplies the signed-in player's Firebase ID token (from the product's own Firebase project) and uid. The one
    /// seam between the SDK and sign-in: the SDK's providers, the Firebase Unity SDK, or a studio's own accounts
    /// implement it.
    /// </summary>
    public interface ITokenProvider
    {
        /// <summary>The signed-in player's Firebase uid, or null when nobody is signed in.</summary>
        string Uid { get; }

        /// <summary>
        /// Returns a Firebase ID token, or null when nobody is signed in. With <paramref name="forceRefresh"/> the
        /// provider must fetch a new token: the SDK asks for one after a <c>401</c>, then retries once.
        /// </summary>
        Task<string> GetTokenAsync(bool forceRefresh);
    }

    /// <summary>
    /// A token provider with fixed values: for tests, tools, and a token obtained elsewhere.
    /// </summary>
    public sealed class StaticTokenProvider : ITokenProvider
    {
        private readonly Func<string> _refresh;
        private string _token;

        /// <summary>Creates a provider that always returns <paramref name="token"/>.</summary>
        /// <param name="token">The ID token to return; null means "nobody signed in".</param>
        /// <param name="uid">The uid to report.</param>
        /// <param name="refresh">Called on a forced refresh; its result becomes the new token. Null keeps the token.</param>
        public StaticTokenProvider(string token, string uid = null, Func<string> refresh = null)
        {
            _token = token;
            Uid = uid;
            _refresh = refresh;
        }

        /// <inheritdoc />
        public string Uid { get; }

        /// <summary>How many forced refreshes were asked for.</summary>
        public int RefreshCount { get; private set; }

        /// <inheritdoc />
        public Task<string> GetTokenAsync(bool forceRefresh)
        {
            if (forceRefresh)
            {
                RefreshCount++;
                if (_refresh != null) _token = _refresh();
            }

            return Task.FromResult(_token);
        }
    }
}
