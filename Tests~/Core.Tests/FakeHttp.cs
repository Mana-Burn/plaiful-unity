using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PlaifulSdk.Tests
{
    /// <summary>An <see cref="IHttp"/> that answers from a queue (or a function) and records every request.</summary>
    internal sealed class FakeHttp : IHttp
    {
        private readonly Queue<HttpResponse> _queue = new Queue<HttpResponse>();
        private readonly Func<HttpRequest, int, HttpResponse> _answer;

        public FakeHttp(params HttpResponse[] replies)
        {
            foreach (var r in replies) _queue.Enqueue(r);
        }

        public FakeHttp(Func<HttpRequest, int, HttpResponse> answer)
        {
            _answer = answer;
        }

        public List<HttpRequest> Requests { get; } = new List<HttpRequest>();

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (_answer != null) return Task.FromResult(_answer(request, Requests.Count - 1));
            if (_queue.Count == 0) throw new InvalidOperationException("unexpected request " + request.Method + " " + request.Url);
            return Task.FromResult(_queue.Dequeue());
        }

        public static HttpResponse Json(int status, string json, params (string Name, string Value)[] headers)
        {
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in headers) h[name] = value;
            return new HttpResponse(status, json == null ? null : Encoding.UTF8.GetBytes(json), h);
        }

        public static ApiClient Client(FakeHttp http, ITokenProvider tokens = null, RetryPolicy retry = null, List<TimeSpan> delays = null)
        {
            return new ApiClient(http, tokens ?? new StaticTokenProvider("tok", "uid-1", () => "fresh"), new ApiClientOptions
            {
                Retry = retry ?? RetryPolicy.Default,
                Jitter = () => 0,
                Clock = () => new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero),
                Delay = (d, ct) =>
                {
                    delays?.Add(d);
                    return Task.CompletedTask;
                },
            });
        }
    }
}
