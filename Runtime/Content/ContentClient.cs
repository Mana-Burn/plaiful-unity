using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The game's records, read from the product's own gateway (<c>/game/{agent}</c>). Reach it as
    /// <c>Plaiful.Content</c>. Every call completes on the main thread and reports failures in its result.
    /// </summary>
    public sealed class ContentClient
    {
        private readonly ContentReader _reader;

        /// <summary>Creates a client over a <see cref="ContentReader"/>.</summary>
        public ContentClient(ContentReader reader)
        {
            _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        }

        /// <summary>The product gateway the records come from, or null when it isn't configured.</summary>
        public string ApiBaseUrl => _reader.ApiBaseUrl;

        /// <summary>Every record of <paramref name="agent"/> (the bare agent name, such as <c>npc-portraits</c>).</summary>
        /// <exception cref="ArgumentException"><paramref name="agent"/> isn't a bare agent name.</exception>
        public async Task<PlaifulResult<IReadOnlyList<JObject>>> ListAsync(string agent, CancellationToken cancellationToken = default)
        {
            var r = await _reader.ListAsync(agent, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>Every record of <paramref name="agent"/>, converted to the game's own class with Json.NET.</summary>
        public async Task<PlaifulResult<IReadOnlyList<T>>> ListAsync<T>(string agent, JsonSerializer serializer = null, CancellationToken cancellationToken = default)
        {
            var r = await _reader.ListAsync<T>(agent, serializer, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>One record. A record that doesn't exist is a <see cref="PlaifulErrorCode.NotFound"/> failure.</summary>
        public async Task<PlaifulResult<JObject>> GetAsync(string agent, string uuid, CancellationToken cancellationToken = default)
        {
            var r = await _reader.GetAsync(agent, uuid, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>One record, converted to the game's own class.</summary>
        public async Task<PlaifulResult<T>> GetAsync<T>(string agent, string uuid, JsonSerializer serializer = null, CancellationToken cancellationToken = default)
        {
            var r = await _reader.GetAsync<T>(agent, uuid, serializer, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }
    }
}
