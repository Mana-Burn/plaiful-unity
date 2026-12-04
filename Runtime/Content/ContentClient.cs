using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>
    /// The game's records, read from the product's own gateway (<c>/game/{agent}</c>) and kept on disk (the assets'
    /// cache). Reach it as <c>Plaiful.Content</c>. Every call completes on the main thread and reports failures in its
    /// result. A kept list is revalidated with its <c>ETag</c> (a <c>304</c> costs no download), refreshed by age when
    /// the server sends none, and served offline or when the server refuses: check <see cref="PlaifulResult{T}.Cache"/>.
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

        /// <summary>The reader underneath (its calls complete on whatever thread the network did).</summary>
        public ContentReader Reader => _reader;

        /// <summary>Every record of <paramref name="agent"/> (the bare agent name, such as <c>npc-portraits</c>).</summary>
        /// <exception cref="ArgumentException"><paramref name="agent"/> isn't a bare agent name.</exception>
        public Task<PlaifulResult<IReadOnlyList<JObject>>> ListAsync(string agent, CancellationToken cancellationToken)
        {
            return ListAsync(agent, null, cancellationToken);
        }

        /// <summary>
        /// The records of <paramref name="agent"/> that <paramref name="query"/> asks for (its parameters, or only the
        /// kept copy, or a fresh download). A failure means there was no copy to serve.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="agent"/> isn't a bare agent name, or a query parameter isn't allowed.</exception>
        public async Task<PlaifulResult<IReadOnlyList<JObject>>> ListAsync(string agent, ContentQuery query = null, CancellationToken cancellationToken = default)
        {
            var r = await _reader.ListAsync(agent, query, cancellationToken);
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

        /// <summary>The records <paramref name="query"/> asks for, converted to the game's own class (with <paramref name="serializer"/> when given).</summary>
        public async Task<PlaifulResult<IReadOnlyList<T>>> ListAsync<T>(string agent, ContentQuery query, JsonSerializer serializer = null, CancellationToken cancellationToken = default)
        {
            var r = await _reader.ListAsync<T>(agent, query, serializer, cancellationToken);
            await MainThreadDispatcher.SwitchToMainThread();
            return r;
        }

        /// <summary>
        /// The kept copy of <paramref name="agent"/>'s list, read from disk now with no network, so a game can boot from
        /// it and refresh with <see cref="ListAsync(string, ContentQuery, CancellationToken)"/> after. False when there's none.
        /// </summary>
        public bool TryGetCached(string agent, out IReadOnlyList<JObject> items, ContentQuery query = null)
        {
            return _reader.TryGetCached(agent, out items, query);
        }

        /// <summary>The kept copy of one record (by uuid, or from the agent's kept list), with no network.</summary>
        public bool TryGetCached(string agent, string uuid, out JObject record)
        {
            return _reader.TryGetCached(agent, uuid, out record);
        }

        /// <summary>
        /// One record, kept on disk by uuid. A record that doesn't exist is a <see cref="PlaifulErrorCode.NotFound"/>
        /// failure; offline, the kept copy is served.
        /// </summary>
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
