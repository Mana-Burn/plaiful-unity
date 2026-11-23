using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace PlaifulSdk
{
    /// <summary>
    /// <see cref="IHttp"/> over <c>UnityWebRequest</c>: every platform Unity builds for, WebGL included, and the
    /// editor. Requests are started and read on the main thread (through <see cref="MainThreadDispatcher"/>), so it
    /// may be called from any thread.
    /// </summary>
    public sealed class UnityHttp : IHttp
    {
        // Headers UnityWebRequest manages itself; setting them throws (or is refused by browsers in WebGL).
        private static readonly HashSet<string> ManagedHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Content-Length", "Host", "Connection", "Accept-Encoding", "Transfer-Encoding", "Date", "User-Agent",
        };

        /// <inheritdoc />
        public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            cancellationToken.ThrowIfCancellationRequested();
            await MainThreadDispatcher.SwitchToMainThread();

            using (var web = new UnityWebRequest(request.Url, request.Method))
            {
                web.downloadHandler = new DownloadHandlerBuffer();
                if (request.Body != null && request.Body.Length > 0) web.uploadHandler = new UploadHandlerRaw(request.Body);
                web.timeout = Math.Max(1, request.TimeoutSeconds);
                foreach (var header in request.Headers)
                {
                    if (!ManagedHeaders.Contains(header.Key) && header.Value != null) web.SetRequestHeader(header.Key, header.Value);
                }

                var done = new TaskCompletionSource<bool>();
                UnityWebRequestAsyncOperation operation;
                try
                {
                    operation = web.SendWebRequest();
                }
                catch (InvalidOperationException e)
                {
                    // Unity 2022.1+ refuses http:// unless Player Settings allow it ("Insecure connection not allowed").
                    return HttpResponse.Failed(e.Message);
                }

                if (operation.isDone) done.TrySetResult(true);
                else operation.completed += _ => done.TrySetResult(true);

                using (cancellationToken.Register(() => MainThreadDispatcher.Post(() =>
                       {
                           if (done.Task.IsCompleted) return;
                           try
                           {
                               web.Abort();
                           }
                           catch (Exception)
                           {
                               // Already finished or disposed.
                           }

                           done.TrySetCanceled();
                       })))
                {
                    await done.Task;
                }

                await MainThreadDispatcher.SwitchToMainThread();
                return Read(web);
            }
        }

        private static HttpResponse Read(UnityWebRequest web)
        {
            var status = (int)web.responseCode;
            if (web.result == UnityWebRequest.Result.ConnectionError || status <= 0)
            {
                var error = string.IsNullOrEmpty(web.error) ? "no response" : web.error;
                var timedOut = error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0
                    || error.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0;
                return HttpResponse.Failed(error, timedOut);
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var raw = web.GetResponseHeaders();
            if (raw != null)
            {
                foreach (var h in raw) headers[h.Key] = h.Value;
            }

            return new HttpResponse(status, web.downloadHandler != null ? web.downloadHandler.data : null, headers);
        }
    }
}
