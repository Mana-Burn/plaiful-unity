using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>
    /// One WebSocket connection, as the live session needs it. Implementations: <see cref="ClientWebSocketTransport"/>
    /// (System.Net.WebSockets: the editor, desktop and mobile) and the WebGL one in <c>Plaiful.Live</c> (a
    /// <c>.jslib</c> over the browser's WebSocket). Tests use a fake. A transport is used for one connection only.
    /// </summary>
    /// <remarks>Events may be raised on any thread; the session moves them to its own.</remarks>
    public interface ILiveTransport : IDisposable
    {
        /// <summary>A text frame arrived.</summary>
        event Action<string> MessageReceived;

        /// <summary>The connection closed or failed (raised once, with a reason), unless <see cref="Close"/> was called first.</summary>
        event Action<string> Closed;

        /// <summary>Opens the connection. Completes with null when open, or the reason it couldn't open.</summary>
        Task<string> ConnectAsync(string url, CancellationToken cancellationToken);

        /// <summary>Sends one text frame. False when the connection isn't open or the send failed.</summary>
        Task<bool> SendAsync(string text);

        /// <summary>Closes the connection (no <see cref="Closed"/> event follows).</summary>
        void Close();
    }

    /// <summary>
    /// The live socket over <see cref="ClientWebSocket"/>, for the editor, desktop and mobile players. Not for WebGL
    /// (System.Net.WebSockets doesn't run in the browser): <c>Plaiful.Live</c> picks its <c>.jslib</c> transport there.
    /// </summary>
    public sealed class ClientWebSocketTransport : ILiveTransport
    {
        private const int BufferSize = 8192;
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly TimeSpan _connectTimeout;
        private ClientWebSocket _ws;
        private int _closed;

        /// <summary>Creates a transport.</summary>
        /// <param name="connectTimeout">How long the opening handshake may take. Default 15 s.</param>
        public ClientWebSocketTransport(TimeSpan? connectTimeout = null)
        {
            _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(15);
        }

        /// <inheritdoc />
        public event Action<string> MessageReceived;

        /// <inheritdoc />
        public event Action<string> Closed;

        /// <inheritdoc />
        public async Task<string> ConnectAsync(string url, CancellationToken cancellationToken)
        {
            if (_ws != null) throw new InvalidOperationException("A transport is used for one connection only.");
            _ws = new ClientWebSocket();
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token))
            {
                linked.CancelAfter(_connectTimeout);
                try
                {
                    await _ws.ConnectAsync(new Uri(url), linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return cancellationToken.IsCancellationRequested || _cts.IsCancellationRequested ? "cancelled" : "the connection timed out";
                }
                catch (Exception e)
                {
                    return Describe(e);
                }
            }

            if (_ws.State != WebSocketState.Open) return "the socket didn't open (" + _ws.State + ")";
            _ = ReceiveLoop();
            return null;
        }

        /// <inheritdoc />
        public async Task<bool> SendAsync(string text)
        {
            var ws = _ws;
            if (ws == null || ws.State != WebSocketState.Open || Volatile.Read(ref _closed) != 0) return false;
            var bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
            try
            {
                await _sendLock.WaitAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            try
            {
                await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception e)
            {
                if (!(e is OperationCanceledException)) PlaifulLog.Warning("The live socket couldn't send: " + Describe(e));
                return false;
            }
            finally
            {
                _sendLock.Release();
            }
        }

        /// <inheritdoc />
        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            var ws = _ws;
            if (ws != null && (ws.State == WebSocketState.Open || ws.State == WebSocketState.CloseReceived))
            {
                try
                {
                    // Best effort: tell the server, don't wait for its answer.
                    _ = ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "client closed", CancellationToken.None)
                        .ContinueWith(t => t.Exception?.Handle(_ => true), TaskContinuationOptions.OnlyOnFaulted);
                }
                catch (Exception)
                {
                    // The socket is already gone.
                }
            }

            _cts.Cancel();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Close();
            _ws?.Dispose();
        }

        private async Task ReceiveLoop()
        {
            var buffer = new byte[BufferSize];
            var reason = "the server closed the connection";
            try
            {
                while (_ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
                {
                    WebSocketReceiveResult r;
                    var bytes = new System.IO.MemoryStream();
                    do
                    {
                        r = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token).ConfigureAwait(false);
                        if (r.MessageType == WebSocketMessageType.Close)
                        {
                            reason = "the server closed the connection" + (r.CloseStatus.HasValue ? " (" + (int)r.CloseStatus.Value + (string.IsNullOrEmpty(r.CloseStatusDescription) ? string.Empty : " " + r.CloseStatusDescription) + ")" : string.Empty);
                            try
                            {
                                // Answer the close handshake, so the server isn't left waiting.
                                await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closing", CancellationToken.None).ConfigureAwait(false);
                            }
                            catch (Exception)
                            {
                                // Already gone.
                            }

                            return;
                        }

                        bytes.Write(buffer, 0, r.Count);
                    }
                    while (!r.EndOfMessage);

                    if (r.MessageType != WebSocketMessageType.Text) continue;
                    var frame = Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
                    try
                    {
                        MessageReceived?.Invoke(frame);
                    }
                    catch (Exception e)
                    {
                        PlaifulLog.Error("A live socket handler threw: " + e);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                reason = "closed";
            }
            catch (Exception e)
            {
                reason = Describe(e);
            }
            finally
            {
                if (Interlocked.Exchange(ref _closed, 1) == 0)
                {
                    try
                    {
                        Closed?.Invoke(reason);
                    }
                    catch (Exception e)
                    {
                        PlaifulLog.Error("A live socket handler threw: " + e);
                    }
                }
            }
        }

        private static string Describe(Exception e)
        {
            var inner = e;
            while (inner.InnerException != null) inner = inner.InnerException;
            return inner == e ? e.Message : e.Message + " (" + inner.Message + ")";
        }
    }
}
