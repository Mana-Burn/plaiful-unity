using System.Threading.Tasks;
using UnityEditor;

namespace PlaifulSdk.Editor
{
    /// <summary>A session store in this machine's EditorPrefs, for the editor's own checks (never in the project or a build).</summary>
    internal sealed class EditorPrefsSessionStore : ISessionStore
    {
        private const string Prefix = "PlaifulSdk.Editor.";

        public Task<string> LoadAsync(string key)
        {
            return MainThreadDispatcher.RunAsync(() => EditorPrefs.HasKey(Prefix + key) ? EditorPrefs.GetString(Prefix + key) : null);
        }

        public Task SaveAsync(string key, string value)
        {
            return MainThreadDispatcher.RunAsync(() => EditorPrefs.SetString(Prefix + key, value ?? string.Empty));
        }

        public Task DeleteAsync(string key)
        {
            return MainThreadDispatcher.RunAsync(() => EditorPrefs.DeleteKey(Prefix + key));
        }
    }
}
