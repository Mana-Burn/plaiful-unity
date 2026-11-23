using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk.Tests.Conformance
{
    /// <summary>
    /// The mock Plaiful server for one fixture: answers the client's HTTP requests and socket frames in the fixture's
    /// order, checks each against what the fixture says the client must send, and keeps every difference in
    /// <see cref="Problems"/>. A request it didn't expect gets a <c>599</c>, so the client fails visibly too.
    /// </summary>
    internal sealed class MockServer : IHttp
    {
        private readonly Queue<JObject> _http;
        private readonly Queue<JObject> _socket;

        public MockServer(Fixture fixture)
        {
            _http = new Queue<JObject>(fixture.Http);
            _socket = new Queue<JObject>(fixture.Socket);
        }

        public List<string> Problems { get; } = new List<string>();

        public List<HttpRequest> Requests { get; } = new List<HttpRequest>();

        public List<MockSocket> Sockets { get; } = new List<MockSocket>();

        /// <summary>The exchanges the client never made.</summary>
        public IEnumerable<string> Unused =>
            _http.Select(x => "http: " + Match.Show(x["request"])).Concat(_socket.Select(x => "socket: " + Match.Show(x)));

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var n = Requests.Count;
            var sent = Match.Describe(request);
            if (_http.Count == 0)
            {
                Problems.Add("http #" + n + ": unexpected request " + Match.Show(sent));
                return Task.FromResult(Reply(599, "{\"error\":\"conformance: unexpected request\"}", null));
            }

            var exchange = _http.Dequeue();
            var wrong = Match.Subset(Match.Normalize((JObject)exchange["request"]), sent, "http #" + n);
            Problems.AddRange(wrong);
            var response = (JObject)exchange["response"] ?? new JObject { ["status"] = 200 };
            var body = response["body"];
            var text = body == null ? null : body.Type == JTokenType.String && response["raw"] != null && (bool)response["raw"] ? (string)body : body.ToString(Formatting.None);
            return Task.FromResult(Reply((int)response["status"], text, response["headers"] as JObject));
        }

        public ILiveTransport NewSocket()
        {
            var s = new MockSocket(this);
            Sockets.Add(s);
            return s;
        }

        /// <summary>Delivers every frame the server has queued (deliveries may queue more).</summary>
        public void Flush()
        {
            for (var guard = 0; guard < 1000; guard++)
            {
                var socket = Sockets.FirstOrDefault(s => s.Pending.Count > 0);
                if (socket == null) return;
                socket.DeliverOne();
            }

            Problems.Add("socket: the frames never stopped");
        }

        internal JObject NextSocket(string kind, string described)
        {
            if (_socket.Count == 0 || _socket.Peek()[kind] == null)
            {
                Problems.Add("socket: unexpected " + kind + " " + described + (_socket.Count > 0 ? " (next is " + Match.Show(_socket.Peek()) + ")" : string.Empty));
                return null;
            }

            return _socket.Dequeue();
        }

        /// <summary>Queues the server frames that follow, up to the next thing the client must do.</summary>
        internal void QueueReplies(MockSocket socket)
        {
            while (_socket.Count > 0 && _socket.Peek()["receive"] != null) socket.Pending.Enqueue((JObject)_socket.Dequeue()["receive"]);
            if (_socket.Count > 0 && _socket.Peek()["close"] != null)
            {
                _socket.Dequeue();
                socket.Pending.Enqueue(null);
            }
        }

        private static HttpResponse Reply(int status, string body, JObject headers)
        {
            var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (headers != null)
            {
                foreach (var p in headers.Properties()) h[p.Name] = (string)p.Value;
            }

            return new HttpResponse(status, body == null ? null : Encoding.UTF8.GetBytes(body), h);
        }
    }

    /// <summary>One socket connection to the <see cref="MockServer"/>.</summary>
    internal sealed class MockSocket : ILiveTransport
    {
        private readonly MockServer _server;

        public MockSocket(MockServer server)
        {
            _server = server;
        }

        public event Action<string> MessageReceived;

        public event Action<string> Closed;

        public Queue<JObject> Pending { get; } = new Queue<JObject>();

        public List<JObject> Sent { get; } = new List<JObject>();

        public Task<string> ConnectAsync(string url, CancellationToken cancellationToken)
        {
            var exchange = _server.NextSocket("connect", url);
            if (exchange == null) return Task.FromResult("conformance: unexpected connection");
            var q = url.IndexOf('?');
            var query = new JObject();
            if (q >= 0)
            {
                foreach (var pair in url.Substring(q + 1).Split('&'))
                {
                    var eq = pair.IndexOf('=');
                    query[Uri.UnescapeDataString(pair.Substring(0, eq))] = Uri.UnescapeDataString(pair.Substring(eq + 1));
                }
            }

            _server.Problems.AddRange(Match.Subset(exchange["connect"], new JObject { ["url"] = q >= 0 ? url.Substring(0, q) : url, ["query"] = query }, "socket connect"));
            _server.QueueReplies(this);
            return Task.FromResult<string>(null);
        }

        public Task<bool> SendAsync(string text)
        {
            var frame = JObject.Parse(text);
            Sent.Add(frame);
            var exchange = _server.NextSocket("send", Match.Show(frame));
            if (exchange != null)
            {
                _server.Problems.AddRange(Match.Subset(exchange["send"], frame, "socket send " + (string)frame["action"]));
                _server.QueueReplies(this);
            }

            return Task.FromResult(true);
        }

        public void Close()
        {
        }

        public void Dispose()
        {
        }

        public void DeliverOne()
        {
            var frame = Pending.Dequeue();
            if (frame == null) Closed?.Invoke("the server closed the connection");
            else MessageReceived?.Invoke(frame.ToString(Formatting.None));
        }
    }
}
