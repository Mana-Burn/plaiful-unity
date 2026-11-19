using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace PlaifulSdk
{
    /// <summary>
    /// Google sign-in for the editor and desktop builds: Google's installed-app OAuth flow with PKCE and a loopback
    /// redirect (the same flow as Mana Burn's editor sign-in). It opens the player's browser at Google's consent page,
    /// catches the redirect on <c>http://127.0.0.1:{port}/</c>, and exchanges the code for a Google ID token, which
    /// is then linked to (or signs in) the player's Firebase account.
    /// </summary>
    /// <remarks>
    /// Needs a <b>Desktop app</b> OAuth client in the Google Cloud project behind the game's Firebase project
    /// (<see cref="PlaifulConfig.GoogleSignIn"/>). Mobile and WebGL don't use this: WebGL signs in through the
    /// Firebase JS SDK, and mobile through the Firebase Unity SDK or a Google Sign-In plugin
    /// (<see cref="PlaifulAuth.GoogleCredentialSource"/>).
    /// </remarks>
    public sealed class GoogleDesktopSignIn
    {
        private readonly string _clientId;
        private readonly string _clientSecret;
        private readonly IHttp _http;

        /// <summary>Creates the flow for an OAuth Desktop client.</summary>
        public GoogleDesktopSignIn(string clientId, string clientSecret = null, IHttp http = null)
        {
            _clientId = ConfigValues.Clean(clientId);
            _clientSecret = ConfigValues.Clean(clientSecret);
            _http = http ?? new UnityHttp();
        }

        /// <summary>How long to wait for the player to finish in the browser. Default 3 minutes.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(3);

        /// <summary>A Google account to suggest on the consent page, or null.</summary>
        public string LoginHint { get; set; }

        /// <summary>True where the loopback flow runs: the editor, Windows, macOS and Linux players.</summary>
        public static bool IsSupported
        {
            get
            {
#if UNITY_EDITOR || UNITY_STANDALONE
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>Runs the flow and returns the Google credential. Never throws for a failed or cancelled sign-in.</summary>
        public async Task<PlaifulResult<IdpCredential>> GetCredentialAsync(CancellationToken cancellationToken = default)
        {
            if (!IsSupported)
            {
                return PlaifulResult<IdpCredential>.Failure(PlaifulError.NotConfigured(
                    "Google desktop sign-in runs in the editor and desktop builds only. On mobile set Plaiful.Auth.GoogleCredentialSource (the Firebase Unity SDK or a Google Sign-In plugin)."));
            }

            if (_clientId == null)
            {
                return PlaifulResult<IdpCredential>.Failure(PlaifulError.NotConfigured(
                    "No Google OAuth client id: create a Desktop app OAuth client in the game's Google Cloud project and enter it in the Plaiful config (Window > Plaiful > Player sign-in)."));
            }

            await MainThreadDispatcher.SwitchToMainThread();
            var verifier = GoogleOAuth.NewVerifier();
            var state = GoogleOAuth.NewState();
            int port;
            HttpListener listener;
            string redirect;
            try
            {
                port = FreeLoopbackPort();
                redirect = "http://127.0.0.1:" + port + "/";
                listener = new HttpListener();
                listener.Prefixes.Add(redirect);
                listener.Start(); // before the browser opens, or the redirect can beat it
            }
            catch (Exception e) when (e is HttpListenerException || e is SocketException || e is InvalidOperationException || e is PlatformNotSupportedException)
            {
                return PlaifulResult<IdpCredential>.Failure(PlaifulError.NotConfigured("Couldn't listen for Google's redirect on 127.0.0.1: " + e.Message));
            }

            PlaifulResult<string> code;
            try
            {
                Application.OpenURL(GoogleOAuth.AuthorizationUrl(_clientId, redirect, GoogleOAuth.Challenge(verifier), state, LoginHint));
                var contextTask = listener.GetContextAsync();
                _ = contextTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // stopping the listener faults it
                using (var giveUp = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    var timeout = MainThreadDispatcher.Delay(Timeout, giveUp.Token);
                    var first = await Task.WhenAny(contextTask, timeout);
                    giveUp.Cancel();
                    await MainThreadDispatcher.SwitchToMainThread();
                    if (first != contextTask)
                    {
                        return PlaifulResult<IdpCredential>.Failure(cancellationToken.IsCancellationRequested
                            ? PlaifulError.Cancelled()
                            : PlaifulError.Timeout("The Google sign-in wasn't finished in the browser in time."));
                    }
                }

                var context = await contextTask;
                code = GoogleOAuth.ReadRedirect(context.Request.Url?.Query, state);
                Respond(context, code.Ok);
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
            {
                return PlaifulResult<IdpCredential>.Failure(PlaifulError.Network("The Google sign-in's redirect didn't arrive: " + e.Message));
            }
            finally
            {
                Stop(listener);
            }

            if (!code.Ok) return code.AsFailure<IdpCredential>();

            var request = new HttpRequest("POST", GoogleOAuth.TokenEndpoint)
            {
                Body = Encoding.UTF8.GetBytes(GoogleOAuth.TokenRequestBody(code.Value, _clientId, _clientSecret, redirect, verifier)),
                TimeoutSeconds = 20,
            };
            request.Headers["Content-Type"] = "application/x-www-form-urlencoded";
            request.Headers["Accept"] = "application/json";
            HttpResponse response;
            try
            {
                response = await _http.SendAsync(request, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return PlaifulResult<IdpCredential>.Failure(PlaifulError.Cancelled());
            }

            await MainThreadDispatcher.SwitchToMainThread();
            return GoogleOAuth.ReadTokenResponse(response ?? HttpResponse.Failed("no response"));
        }

        private static void Respond(HttpListenerContext context, bool ok)
        {
            var html = ok
                ? "<html><body style='font-family:sans-serif;padding:32px'><h2>Signed in.</h2><p>You can close this tab and return to the game.</p></body></html>"
                : "<html><body style='font-family:sans-serif;padding:32px'><h2>The sign-in didn't complete.</h2><p>Return to the game and try again.</p></body></html>";
            try
            {
                var bytes = Encoding.UTF8.GetBytes(html);
                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.ContentLength64 = bytes.Length;
                context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                context.Response.Close();
            }
            catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException || e is System.IO.IOException)
            {
                // The browser went away; the sign-in itself can still finish.
            }
        }

        private static void Stop(HttpListener listener)
        {
            try
            {
                listener.Stop();
                listener.Close();
            }
            catch (Exception e) when (e is ObjectDisposedException || e is HttpListenerException)
            {
                // Already stopped.
            }
        }

        private static int FreeLoopbackPort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}
