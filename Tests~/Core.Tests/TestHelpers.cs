using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk.Tests
{
    /// <summary>A settable clock.</summary>
    internal sealed class FakeClock
    {
        public FakeClock(DateTimeOffset start)
        {
            Now = start;
        }

        public DateTimeOffset Now { get; set; }

        public void Advance(TimeSpan by)
        {
            Now += by;
        }
    }

    /// <summary>A delay function whose delays complete only when the test advances it.</summary>
    internal sealed class ManualTimer
    {
        private readonly List<(TimeSpan Due, TaskCompletionSource<bool> Done, CancellationToken Token)> _pending =
            new List<(TimeSpan, TaskCompletionSource<bool>, CancellationToken)>();

        public TimeSpan Elapsed { get; private set; }

        public int Waiting => _pending.Count(p => !p.Done.Task.IsCompleted);

        public Task Delay(TimeSpan delay, CancellationToken token)
        {
            var tcs = new TaskCompletionSource<bool>();
            if (token.IsCancellationRequested)
            {
                tcs.SetCanceled();
                return tcs.Task;
            }

            _pending.Add((Elapsed + delay, tcs, token));
            token.Register(() => tcs.TrySetCanceled());
            return tcs.Task;
        }

        public void Advance(TimeSpan by)
        {
            Elapsed += by;
            foreach (var p in _pending.Where(p => p.Due <= Elapsed).ToList())
            {
                _pending.Remove(p);
                if (!p.Token.IsCancellationRequested) p.Done.TrySetResult(true);
            }
        }
    }

    internal static class TestJwt
    {
        /// <summary>An unsigned Firebase-shaped ID token.</summary>
        public static string Make(string uid, DateTimeOffset expires, string provider = "anonymous", string email = null, params string[] identities)
        {
            var ids = new JObject();
            foreach (var i in identities) ids[i] = new JArray("x");
            var payload = new JObject
            {
                ["iss"] = "https://securetoken.google.com/game-fb",
                ["aud"] = "game-fb",
                ["sub"] = uid,
                ["user_id"] = uid,
                ["exp"] = expires.ToUnixTimeSeconds(),
                ["firebase"] = new JObject { ["sign_in_provider"] = provider, ["identities"] = ids },
            };
            if (email != null)
            {
                payload["email"] = email;
                payload["email_verified"] = true;
            }

            return B64("{\"alg\":\"RS256\"}") + "." + B64(payload.ToString()) + ".sig";
        }

        private static string B64(string s)
        {
            return IdTokenClaims.Base64UrlEncode(Encoding.UTF8.GetBytes(s));
        }
    }

    /// <summary>An IHttp whose replies the test releases one by one.</summary>
    internal sealed class GatedHttp : IHttp
    {
        private readonly Queue<TaskCompletionSource<HttpResponse>> _waiting = new Queue<TaskCompletionSource<HttpResponse>>();

        public List<HttpRequest> Requests { get; } = new List<HttpRequest>();

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var tcs = new TaskCompletionSource<HttpResponse>();
            _waiting.Enqueue(tcs);
            return tcs.Task;
        }

        public void Release(HttpResponse response)
        {
            _waiting.Dequeue().SetResult(response);
        }
    }
}
