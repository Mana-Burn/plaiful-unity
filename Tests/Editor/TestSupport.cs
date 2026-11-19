using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace PlaifulSdk.Tests
{
    internal static class TestSupport
    {
        /// <summary>Yields editor frames until <paramref name="task"/> finishes (the dispatcher drains each frame).</summary>
        public static IEnumerator Await(Task task, double timeoutSeconds = 10)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (!task.IsCompleted)
            {
                if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for a task.");
                yield return null;
            }

            if (task.IsFaulted) throw task.Exception.GetBaseException();
        }
    }

    /// <summary>An <see cref="IHttp"/> that answers from a function and records every request.</summary>
    internal sealed class FakeHttp : IHttp
    {
        private readonly Func<HttpRequest, int, HttpResponse> _answer;

        public FakeHttp(Func<HttpRequest, int, HttpResponse> answer)
        {
            _answer = answer;
        }

        public List<HttpRequest> Requests { get; } = new List<HttpRequest>();

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var index = Requests.Count - 1;
            // Answer from a pool thread, as a real network callback would, so the main-thread resume is exercised.
            return Task.Run(() => _answer(request, index));
        }

        public static HttpResponse Reply(int status, byte[] body = null, params string[] headerPairs)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i + 1 < headerPairs.Length; i += 2) headers[headerPairs[i]] = headerPairs[i + 1];
            return new HttpResponse(status, body, headers);
        }

        public static HttpResponse Json(int status, string json)
        {
            return Reply(status, Encoding.UTF8.GetBytes(json));
        }
    }
}
