using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk
{
    /// <summary>
    /// The live socket in a WebGL player: the browser's own <c>WebSocket</c>, driven through
    /// <c>PlaifulWebSocket.jslib</c> (System.Net.WebSockets doesn't run in the browser). Its events come on the main
    /// thread (the browser has no other). Outside a WebGL player <see cref="ConnectAsync"/> reports that it can't run.
    /// </summary>
    public sealed class WebGLWebSocketTransport : ILiveTransport
    {
        private const int KindOpen = 0;
        private const int KindMessage = 1;
        private const int KindClose = 2;
        private const int KindError = 3;
        private static readonly Dictionary<int, WebGLWebSocketTransport> Sockets = new Dictionary<int, WebGLWebSocketTransport>();
        private static int _nextId;
        private static bool _callbackSet;
        private readonly int _id;
        private TaskCompletionSource<string> _opening;
        private bool _open;
        private bool _closed;

        /// <summary>Creates a transport (not connected).</summary>
        public WebGLWebSocketTransport()
        {
            _id = Interlocked.Increment(ref _nextId);
        }

        /// <summary>True in a WebGL player, where the browser's WebSocket can be used.</summary>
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
        public event Action<string> MessageReceived;

        /// <inheritdoc />
        public event Action<string> Closed;

        /// <inheritdoc />
        public Task<string> ConnectAsync(string url, CancellationToken cancellationToken)
        {
            if (!IsSupported) return Task.FromResult("the browser WebSocket runs only in a WebGL player");
            if (_opening != null) throw new InvalidOperationException("A transport is used for one connection only.");
            _opening = new TaskCompletionSource<string>();
            Sockets[_id] = this;
            if (!_callbackSet)
            {
                _callbackSet = true;
                PlaifulWS_SetCallback(OnEvent);
            }

            cancellationToken.Register(() => Finish("cancelled"));
            PlaifulWS_Connect(_id, url);
            return _opening.Task;
        }

        /// <inheritdoc />
        public Task<bool> SendAsync(string text)
        {
            if (!_open || _closed) return Task.FromResult(false);
            return Task.FromResult(PlaifulWS_Send(_id, text ?? string.Empty) != 0);
        }

        /// <inheritdoc />
        public void Close()
        {
            if (_closed) return;
            _closed = true;
            Sockets.Remove(_id);
            if (IsSupported) PlaifulWS_Close(_id);
            _opening?.TrySetResult("closed");
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Close();
        }

        private void Finish(string error)
        {
            if (_opening != null && _opening.TrySetResult(error)) return;
            if (_closed) return;
            _closed = true;
            Sockets.Remove(_id);
            Closed?.Invoke(error ?? "closed");
        }

        [AOT.MonoPInvokeCallback(typeof(EventCallback))]
        private static void OnEvent(int id, int kind, IntPtr text)
        {
            string value = null;
            if (text != IntPtr.Zero)
            {
                value = Marshal.PtrToStringUTF8(text);
                PlaifulWS_Free(text);
            }

            if (!Sockets.TryGetValue(id, out var socket)) return;
            try
            {
                switch (kind)
                {
                    case KindOpen:
                        socket._open = true;
                        socket._opening?.TrySetResult(null);
                        break;
                    case KindMessage:
                        socket.MessageReceived?.Invoke(value ?? string.Empty);
                        break;
                    case KindError:
                        if (!socket._open) socket._opening?.TrySetResult("the browser couldn't open the socket" + (string.IsNullOrEmpty(value) ? string.Empty : ": " + value));
                        break;
                    case KindClose:
                        socket._open = false;
                        socket.Finish("the server closed the connection" + (string.IsNullOrEmpty(value) ? string.Empty : " (" + value + ")"));
                        break;
                }
            }
            catch (Exception e)
            {
                PlaifulLog.Error("A live socket handler threw: " + e);
            }
        }

        private delegate void EventCallback(int id, int kind, IntPtr text);

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] private static extern void PlaifulWS_SetCallback(EventCallback callback);

        [DllImport("__Internal")] private static extern void PlaifulWS_Connect(int id, string url);

        [DllImport("__Internal")] private static extern int PlaifulWS_Send(int id, string text);

        [DllImport("__Internal")] private static extern void PlaifulWS_Close(int id);

        [DllImport("__Internal")] private static extern void PlaifulWS_Free(IntPtr ptr);
#else
        // Outside a WebGL player there is no jslib, so no __Internal symbols (iOS and consoles link those statically).
        // IsSupported is false there, so none of these is reached.
        private static void PlaifulWS_SetCallback(EventCallback callback)
        {
            _ = callback;
        }

        private static void PlaifulWS_Connect(int id, string url)
        {
        }

        private static int PlaifulWS_Send(int id, string text)
        {
            return 0;
        }

        private static void PlaifulWS_Close(int id)
        {
        }

        private static void PlaifulWS_Free(IntPtr ptr)
        {
        }
#endif
    }
}
