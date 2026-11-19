using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>
    /// Keeps the player's session in <c>PlayerPrefs</c> (the registry on Windows, a plist on macOS and iOS, shared
    /// preferences on Android, IndexedDB in WebGL): on the device, never in the project or a build. Calls run on the
    /// main thread.
    /// </summary>
    public sealed class PlayerPrefsSessionStore : ISessionStore
    {
        private readonly string _prefix;

        /// <summary>Creates a store whose keys start with <paramref name="prefix"/>.</summary>
        public PlayerPrefsSessionStore(string prefix = "PlaifulSdk.")
        {
            _prefix = prefix ?? string.Empty;
        }

        /// <inheritdoc />
        public Task<string> LoadAsync(string key)
        {
            return MainThreadDispatcher.RunAsync(() => PlayerPrefs.HasKey(_prefix + key) ? PlayerPrefs.GetString(_prefix + key) : null);
        }

        /// <inheritdoc />
        public Task SaveAsync(string key, string value)
        {
            return MainThreadDispatcher.RunAsync(() =>
            {
                PlayerPrefs.SetString(_prefix + key, value ?? string.Empty);
                PlayerPrefs.Save();
            });
        }

        /// <inheritdoc />
        public Task DeleteAsync(string key)
        {
            return MainThreadDispatcher.RunAsync(() =>
            {
                PlayerPrefs.DeleteKey(_prefix + key);
                PlayerPrefs.Save();
            });
        }
    }
}
