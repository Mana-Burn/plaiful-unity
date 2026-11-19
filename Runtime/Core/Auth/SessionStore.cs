using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>
    /// Where a sign-in provider keeps the player's session on the device (the refresh token, so the same player comes
    /// back on the next launch). The Unity layer keeps it in <c>PlayerPrefs</c>; never in the project or a build.
    /// </summary>
    public interface ISessionStore
    {
        /// <summary>The value saved under <paramref name="key"/>, or null.</summary>
        Task<string> LoadAsync(string key);

        /// <summary>Saves <paramref name="value"/> under <paramref name="key"/>.</summary>
        Task SaveAsync(string key, string value);

        /// <summary>Forgets <paramref name="key"/>.</summary>
        Task DeleteAsync(string key);
    }

    /// <summary>A session store that keeps nothing past the process: for tests, tools and kiosk builds.</summary>
    public sealed class MemorySessionStore : ISessionStore
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The saved values, for tests.</summary>
        public IReadOnlyDictionary<string, string> Values
        {
            get
            {
                lock (_values) return new Dictionary<string, string>(_values);
            }
        }

        /// <inheritdoc />
        public Task<string> LoadAsync(string key)
        {
            lock (_values) return Task.FromResult(_values.TryGetValue(key, out var v) ? v : null);
        }

        /// <inheritdoc />
        public Task SaveAsync(string key, string value)
        {
            lock (_values) _values[key] = value;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task DeleteAsync(string key)
        {
            lock (_values) _values.Remove(key);
            return Task.CompletedTask;
        }
    }
}
