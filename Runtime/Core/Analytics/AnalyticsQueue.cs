using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PlaifulSdk
{
    /// <summary>The clock, randomness and threading an <see cref="AnalyticsQueue"/> uses. Tests replace them.</summary>
    public sealed class AnalyticsRuntime
    {
        /// <summary>The clock. Defaults to <see cref="DateTimeOffset.UtcNow"/>.</summary>
        public Func<DateTimeOffset> Clock { get; set; }

        /// <summary>A number in [0, 1) for jitter. Defaults to a random number.</summary>
        public Func<double> Random { get; set; }

        /// <summary>New event ids. Defaults to a UUID v4.</summary>
        public Func<string> NewId { get; set; }

        /// <summary>
        /// Runs the queue's disk and JSON work. Defaults to running it inline; the Unity layer moves it to a worker
        /// thread where the platform has threads (not WebGL).
        /// </summary>
        public Func<Func<Task>, Task> Offload { get; set; }

        /// <summary>Compresses a body; null or an exception sends it uncompressed. Defaults to <see cref="GZipStream"/>.</summary>
        public Func<byte[], byte[]> Compress { get; set; }
    }

    /// <summary>
    /// The analytics pipeline (ANALYTICS_CLIENT_INTEGRATION_GUIDE.md): <see cref="Track"/> admits an event without
    /// waiting for disk or network; <see cref="PumpAsync"/> (called on a timer) writes admitted events to the
    /// durable queue and sends batches of up to 500 events and 1 MiB, gzipped when possible, to the ingest URL with
    /// the product's key. It honours <c>429</c>/<c>Retry-After</c> with capped, jittered backoff (kept across
    /// launches), halves a batch on <c>413</c>, keeps events through outages, and pauses (keeping the queue) when the
    /// key or the request is refused. A queue whose settings are incomplete is disabled: every call is a no-op.
    /// </summary>
    public sealed class AnalyticsQueue
    {
        private static readonly Regex EventName = new Regex("^[a-zA-Z0-9_.-]{1,128}$", RegexOptions.CultureInvariant);
        private static readonly string[] Hoistable = { "device_id", "user_id", "session_id", "platform", "app_version" };
        private const int EnvelopeBytes = 2048;
        private readonly AnalyticsSettings _settings;
        private readonly IHttp _http;
        private readonly IEventStore _store;
        private readonly AnalyticsRuntime _runtime;
        private readonly ConcurrentQueue<Capture> _admitted = new ConcurrentQueue<Capture>();
        private readonly SemaphoreSlim _pump = new SemaphoreSlim(1, 1);
        private readonly List<JObject> _rows = new List<JObject>();
        private readonly List<int> _sizes = new List<int>();
        private readonly AnalyticsDiagnostics _diagnostics = new AnalyticsDiagnostics();
        private readonly object _random = new object();
        private readonly System.Random _rng = new System.Random();
        private readonly string _url;
        private readonly string _scope;
        private int _pending;
        private volatile Identity _identity;
        private volatile bool _flushRequested;
        private bool _opened;
        private bool _gzipBroken;
        private long _retryUntilMs;
        private long _backoffMs = 1000;
        private long _nextFlushMs;
        private long _lastSendMs;
        private int _batchSize;

        /// <summary>Creates a queue. Without complete settings it is disabled (see <see cref="Missing"/>).</summary>
        public AnalyticsQueue(AnalyticsSettings settings, IHttp http, IEventStore store = null, AnalyticsRuntime runtime = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _store = store ?? new MemoryEventStore();
            _runtime = runtime ?? new AnalyticsRuntime();
            Missing = settings.Missing();
            Enabled = Missing.Count == 0;
            _url = ConfigValues.CleanUrl(settings.Url);
            _scope = (settings.Environment ?? string.Empty) + "|" + (_url ?? string.Empty);
            _batchSize = Math.Max(1, Math.Min(settings.MaxBatchEvents, 500));
            _identity = new Identity(settings.DeviceId, null, settings.SessionId, settings.Platform, settings.AppVersion);
        }

        /// <summary>Raised for drops, acknowledgements, retries and pauses. Raised on the queue's worker, not the main thread.</summary>
        public event Action<AnalyticsStatus> StatusChanged;

        /// <summary>False when the settings are incomplete: <see cref="Track"/> returns false and nothing is sent.</summary>
        public bool Enabled { get; }

        /// <summary>What's missing when disabled.</summary>
        public IReadOnlyList<string> Missing { get; }

        /// <summary>True after the server refused the key or the request; the queue is kept. See <see cref="Resume"/>.</summary>
        public bool IsPaused { get; private set; }

        /// <summary>Events admitted but not yet written to the queue.</summary>
        public int PendingAdmissions => Volatile.Read(ref _pending);

        /// <summary>Events in the durable queue.</summary>
        public int Backlog
        {
            get
            {
                lock (_rows) return _rows.Count;
            }
        }

        /// <summary>The signed-in player's uid sent as <c>user_id</c>, or null.</summary>
        public string UserId => _identity.UserId;

        /// <summary>Counters since the queue started.</summary>
        public AnalyticsDiagnostics Diagnostics
        {
            get
            {
                lock (_rows)
                {
                    _diagnostics.Backlog = _rows.Count;
                    return _diagnostics.Clone();
                }
            }
        }

        /// <summary>
        /// Admits an event: its name, its properties (a <see cref="JObject"/>, a dictionary, or a small immutable
        /// object), and the time now. Returns false when it was dropped (disabled, a bad name, the admission queue
        /// full). Cheap: no disk, network or JSON work happens here.
        /// </summary>
        public bool Track(string eventType, object properties = null, object userProperties = null)
        {
            if (!Enabled) return false;
            if (eventType == null || !EventName.IsMatch(eventType))
            {
                Drop("the event name must be 1 to 128 letters, digits, '_', '.' or '-'", 1);
                return false;
            }

            if (Interlocked.Increment(ref _pending) > Math.Max(1, _settings.MaxPending))
            {
                Interlocked.Decrement(ref _pending);
                Drop("the admission queue is full", 1);
                return false;
            }

            _admitted.Enqueue(new Capture(eventType, NowMs(), _identity, properties, userProperties));
            if (_admitted.Count + Backlog >= _settings.FlushEvents) _flushRequested = true;
            return true;
        }

        /// <summary>Sets the uid sent as <c>user_id</c> on events tracked from now on (null when signed out).</summary>
        public void SetUser(string uid)
        {
            var i = _identity;
            _identity = new Identity(i.DeviceId, string.IsNullOrEmpty(uid) ? null : uid, i.SessionId, i.Platform, i.AppVersion);
        }

        /// <summary>Asks for a send at the next <see cref="PumpAsync"/> (for pause, focus loss and quit).</summary>
        public void RequestFlush()
        {
            _flushRequested = true;
        }

        /// <summary>Lets a paused queue send again (after the config was fixed).</summary>
        public void Resume()
        {
            IsPaused = false;
            _flushRequested = true;
        }

        /// <summary>
        /// Does the queue's work: opens it (once), writes admitted events to it, drops expired ones, and sends one
        /// batch when one is due. Call it on a timer, about once a second. When another pump is running it returns at
        /// once, unless <paramref name="wait"/> is set. Never throws.
        /// </summary>
        public async Task PumpAsync(CancellationToken cancellationToken = default, bool wait = false)
        {
            if (!Enabled) return;
            try
            {
                if (wait) await _pump.WaitAsync(cancellationToken);
                else if (!await _pump.WaitAsync(0)) return;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await Offload(() =>
                {
                    Open();
                    if (AdmitAll()) Persist();
                });
                if (IsPaused || cancellationToken.IsCancellationRequested) return;
                var now = NowMs();
                if (_retryUntilMs > now) return;
                var expired = await OffloadValue(() => Prune(now));
                if (expired > 0) Drop("older than " + (int)_settings.MaxAge.TotalDays + " days", expired);
                int backlog;
                lock (_rows) backlog = _rows.Count;
                if (backlog == 0)
                {
                    _flushRequested = false;
                    return;
                }

                var due = _flushRequested || backlog >= _settings.FlushEvents || now >= _nextFlushMs;
                if (!due) return;
                if (now < _lastSendMs + (long)_settings.MinSendInterval.TotalMilliseconds) return;
                _flushRequested = false;
                await SendBatchAsync(now, cancellationToken);
            }
            catch (Exception e)
            {
                Report(new AnalyticsStatus(AnalyticsStatusKind.Error, "the analytics queue failed: " + e.Message));
            }
            finally
            {
                _pump.Release();
            }
        }

        /// <summary>
        /// Writes admitted events to the queue now, on the calling thread (for quit, where nothing may wait for the
        /// network). Never throws.
        /// </summary>
        public void PersistNow()
        {
            if (!Enabled) return;
            if (!_pump.Wait(0)) return;
            try
            {
                Open();
                if (AdmitAll()) Persist();
            }
            catch (Exception e)
            {
                Report(new AnalyticsStatus(AnalyticsStatusKind.Error, "the analytics queue couldn't be saved: " + e.Message));
            }
            finally
            {
                _pump.Release();
            }
        }

        /// <summary>
        /// The request body for a batch: <c>{ environment, defaults, events }</c>, with the fields every event shares
        /// (device, user, session, platform, version) hoisted into <c>defaults</c>.
        /// </summary>
        public static JObject BuildPayload(IReadOnlyList<JObject> rows, string environment)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            var defaults = new JObject();
            if (rows.Count > 0)
            {
                foreach (var field in Hoistable)
                {
                    var first = rows[0][field];
                    if (first == null || first.Type == JTokenType.Null) continue;
                    var same = true;
                    for (var i = 1; i < rows.Count && same; i++) same = JToken.DeepEquals(rows[i][field], first);
                    if (same) defaults[field] = first.DeepClone();
                }
            }

            var events = new JArray();
            foreach (var row in rows)
            {
                var e = (JObject)row.DeepClone();
                foreach (var p in defaults.Properties()) e.Remove(p.Name);
                events.Add(e);
            }

            return new JObject { ["environment"] = environment, ["defaults"] = defaults, ["events"] = events };
        }

        /// <summary>
        /// How many of the leading events fit one request: at most <paramref name="maxEvents"/> and
        /// <paramref name="maxBytes"/> of JSON (with room for the envelope). Always at least one when any are given.
        /// </summary>
        public static int CountThatFits(IReadOnlyList<int> sizes, int maxEvents, int maxBytes)
        {
            if (sizes == null) throw new ArgumentNullException(nameof(sizes));
            var n = 0;
            long bytes = EnvelopeBytes;
            while (n < sizes.Count && n < maxEvents)
            {
                var size = sizes[n] + 1;
                if (n > 0 && bytes + size > maxBytes) break;
                bytes += size;
                n++;
            }

            return n;
        }

        /// <summary>Gzips bytes.</summary>
        public static byte[] GzipBytes(byte[] raw)
        {
            using (var output = new MemoryStream())
            {
                using (var gzip = new GZipStream(output, CompressionLevel.Fastest, true)) gzip.Write(raw, 0, raw.Length);
                return output.ToArray();
            }
        }

        private void Open()
        {
            if (_opened) return;
            _opened = true;
            EventQueueSnapshot saved = null;
            try
            {
                saved = _store.Load();
            }
            catch (Exception e)
            {
                Report(new AnalyticsStatus(AnalyticsStatusKind.Error, "the saved analytics queue couldn't be read: " + e.Message));
            }

            if (saved != null && saved.Scope != _scope)
            {
                Drop("the saved queue belongs to another environment or ingest URL", saved.Events.Count);
                saved = null;
            }

            if (saved != null)
            {
                lock (_rows)
                {
                    foreach (var row in saved.Events)
                    {
                        if (_rows.Count >= _settings.MaxQueued) break;
                        _rows.Add(row);
                        _sizes.Add(SizeOf(row));
                    }
                }

                _retryUntilMs = saved.RetryUntilMs;
                if (saved.BackoffMs > 0) _backoffMs = saved.BackoffMs;
            }

            _nextFlushMs = NowMs() + 1000 + (long)(NextRandom() * 4000);
            Report(new AnalyticsStatus(AnalyticsStatusKind.Ready, backlog: Backlog));
        }

        private bool AdmitAll()
        {
            var changed = false;
            while (_admitted.TryDequeue(out var c))
            {
                Interlocked.Decrement(ref _pending);
                var row = ToRow(c, out var reason);
                if (row == null)
                {
                    Drop(reason, 1);
                    continue;
                }

                var size = SizeOf(row);
                if (size > _settings.MaxEventBytes)
                {
                    Drop("an event is larger than " + _settings.MaxEventBytes + " bytes (" + c.Type + ")", 1);
                    continue;
                }

                lock (_rows)
                {
                    if (_rows.Count >= _settings.MaxQueued)
                    {
                        Drop("the queue is full (" + _settings.MaxQueued + " events)", 1);
                        continue;
                    }

                    _rows.Add(row);
                    _sizes.Add(size);
                }

                changed = true;
            }

            return changed;
        }

        private JObject ToRow(Capture c, out string reason)
        {
            reason = null;
            var row = new JObject
            {
                ["event_id"] = NewId(),
                ["event_time_ms"] = c.TimeMs,
                ["event_type"] = c.Type,
                ["device_id"] = c.Identity.DeviceId,
            };
            if (c.Identity.UserId != null) row["user_id"] = c.Identity.UserId;
            if (c.Identity.SessionId != null) row["session_id"] = c.Identity.SessionId;
            if (c.Identity.Platform != null) row["platform"] = c.Identity.Platform;
            if (c.Identity.AppVersion != null) row["app_version"] = c.Identity.AppVersion;
            try
            {
                var props = ToObject(c.Properties);
                if (c.Properties != null && props == null)
                {
                    reason = "an event's properties must be an object (" + c.Type + ")";
                    return null;
                }

                row["event_properties"] = props ?? new JObject();
                var user = ToObject(c.UserProperties);
                if (user != null) row["user_properties"] = user;
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
            {
                reason = "an event's properties couldn't be serialized (" + c.Type + "): " + e.Message;
                return null;
            }

            return row;
        }

        private static JObject ToObject(object value)
        {
            switch (value)
            {
                case null:
                    return null;
                case JObject o:
                    return (JObject)o.DeepClone();
                case string _:
                case JToken _:
                case IEnumerable _ when !(value is IDictionary):
                    return null;
                default:
                    return JToken.FromObject(value) as JObject;
            }
        }

        private int Prune(long now)
        {
            var oldest = now - (long)_settings.MaxAge.TotalMilliseconds;
            var removed = 0;
            lock (_rows)
            {
                for (var i = _rows.Count - 1; i >= 0; i--)
                {
                    var t = _rows[i]["event_time_ms"];
                    if (t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) && (long)(double)t < oldest)
                    {
                        _rows.RemoveAt(i);
                        _sizes.RemoveAt(i);
                        removed++;
                    }
                }
            }

            if (removed > 0) Persist();
            return removed;
        }

        private async Task SendBatchAsync(long now, CancellationToken cancellationToken)
        {
            List<JObject> batch;
            lock (_rows)
            {
                var count = CountThatFits(_sizes, Math.Min(_batchSize, _settings.MaxBatchEvents), _settings.MaxBatchBytes);
                batch = _rows.GetRange(0, count);
            }

            byte[] body = null;
            var gzipped = false;
            await Offload(() =>
            {
                var raw = new UTF8Encoding(false).GetBytes(BuildPayload(batch, _settings.Environment).ToString(Formatting.None));
                body = raw;
                if (!_settings.Gzip || _gzipBroken) return;
                try
                {
                    var compress = _runtime.Compress ?? GzipBytes;
                    var z = compress(raw);
                    if (z != null)
                    {
                        body = z;
                        gzipped = true;
                    }
                }
                catch (Exception)
                {
                    _gzipBroken = true; // e.g. no native zlib on this platform: send plain JSON from now on
                }
            });

            var request = new HttpRequest("POST", _url) { Body = body, TimeoutSeconds = _settings.TimeoutSeconds };
            request.Headers["Content-Type"] = "application/json";
            request.Headers["Accept"] = "application/json";
            request.Headers["Authorization"] = "Bearer " + _settings.Key;
            if (gzipped) request.Headers["Content-Encoding"] = "gzip";

            HttpResponse response;
            try
            {
                response = await _http.SendAsync(request, cancellationToken) ?? HttpResponse.Failed("no response");
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                response = HttpResponse.Failed(e.Message);
            }

            ContractVersion.Shared.Observe(response); // the ingest route says the contract version too
            _lastSendMs = NowMs();
            lock (_rows) _diagnostics.Requests++;
            var status = response.Status;
            if (status == 200 || status == 202)
            {
                var ack = ReadAck(response, batch);
                if (ack == null)
                {
                    await Retry(response, "the acknowledgement couldn't be read");
                    return;
                }

                int backlog;
                lock (_rows)
                {
                    var n = Math.Min(batch.Count, _rows.Count);
                    _rows.RemoveRange(0, n);
                    _sizes.RemoveRange(0, n);
                    backlog = _rows.Count;
                    _diagnostics.Acknowledged += batch.Count;
                    _diagnostics.Rejected += ack.Count;
                }

                _backoffMs = 1000;
                _retryUntilMs = 0;
                _batchSize = Math.Max(1, Math.Min(_settings.MaxBatchEvents, 500));
                await Offload(Persist);
                _nextFlushMs = backlog > 0
                    ? _lastSendMs + 1000
                    : _lastSendMs + (long)(_settings.FlushInterval.TotalMilliseconds * (0.85 + 0.3 * NextRandom()));
                Report(new AnalyticsStatus(AnalyticsStatusKind.Acknowledged, ack.Count > 0 ? ack.Count + " rejected by the server" : null, batch.Count, backlog, status, rejected: ack));
                return;
            }

            if (status == 413)
            {
                if (batch.Count == 1)
                {
                    lock (_rows)
                    {
                        _rows.RemoveAt(0);
                        _sizes.RemoveAt(0);
                    }

                    await Offload(Persist);
                    Drop("the server refused an event as too large (413)", 1);
                }

                _batchSize = Math.Max(1, batch.Count / 2);
                _nextFlushMs = _lastSendMs + 1000;
                _flushRequested = true;
                return;
            }

            if (response.IsTransportFailure || status == 429 || status == 408 || (status >= 500 && status <= 599))
            {
                await Retry(response, response.IsTransportFailure ? "no response (" + response.TransportError + ")" : "the server answered " + status);
                return;
            }

            IsPaused = true;
            var why = status == 401 || status == 403
                ? "the ingest key was refused (" + status + "): fix analyticsIngestKey in the Plaiful config"
                : "the server refused the batch (" + status + ")";
            Report(new AnalyticsStatus(AnalyticsStatusKind.Paused, why + "; the queue is kept", 0, Backlog, status));
        }

        private async Task Retry(HttpResponse response, string why)
        {
            var now = NowMs();
            var retryAfter = response != null && !response.IsTransportFailure
                ? RetryPolicy.ParseRetryAfter(response.GetHeader("Retry-After"), DateTimeOffset.FromUnixTimeMilliseconds(now))
                : null;
            var jittered = (long)(NextRandom() * _backoffMs);
            var delayMs = Math.Max(retryAfter.HasValue ? (long)retryAfter.Value.TotalMilliseconds : 0, jittered);
            _backoffMs = Math.Min((long)_settings.MaxBackoff.TotalMilliseconds, _backoffMs * 2);
            _retryUntilMs = now + delayMs;
            lock (_rows) _diagnostics.Retries++;
            await Offload(Persist);
            Report(new AnalyticsStatus(AnalyticsStatusKind.Retry, why, 0, Backlog, response?.Status ?? 0, TimeSpan.FromMilliseconds(delayMs)));
        }

        private List<RejectedEvent> ReadAck(HttpResponse response, List<JObject> batch)
        {
            JObject o;
            try
            {
                o = JToken.Parse(response.Text) as JObject;
            }
            catch (JsonException)
            {
                return null;
            }

            if (o == null || o["accepted"]?.Type != JTokenType.Integer || !(o["rejected"] is JArray rejected)) return null;
            var accepted = (long)o["accepted"];
            if (accepted < 0 || accepted > batch.Count) return null;
            var env = o["environment"];
            if (env != null && env.Type == JTokenType.String && (string)env != _settings.Environment) return null;
            var product = o["product"];
            if (product != null && product.Type == JTokenType.String && (string)product != _settings.Product) return null;
            var list = new List<RejectedEvent>();
            foreach (var r in rejected)
            {
                if (!(r is JObject ro) || ro["index"]?.Type != JTokenType.Integer) return null;
                var index = (int)ro["index"];
                if (index < 0 || index >= batch.Count) return null;
                var reason = ro["error"]?.Type == JTokenType.String ? (string)ro["error"] : ro["reason"]?.Type == JTokenType.String ? (string)ro["reason"] : "rejected by the server";
                list.Add(new RejectedEvent(index, (string)batch[index]["event_id"], reason));
            }

            return list;
        }

        private void Persist()
        {
            var snapshot = new EventQueueSnapshot { Scope = _scope, RetryUntilMs = _retryUntilMs, BackoffMs = _backoffMs };
            lock (_rows) snapshot.Events.AddRange(_rows);
            try
            {
                _store.Save(snapshot);
            }
            catch (Exception e)
            {
                Report(new AnalyticsStatus(AnalyticsStatusKind.Error, "the analytics queue couldn't be saved (events are kept in memory): " + e.Message));
            }
        }

        private Task Offload(Action work)
        {
            if (_runtime.Offload == null)
            {
                work();
                return Task.CompletedTask;
            }

            return _runtime.Offload(() =>
            {
                work();
                return Task.CompletedTask;
            });
        }

        private async Task<T> OffloadValue<T>(Func<T> work)
        {
            var value = default(T);
            await Offload(() => value = work());
            return value;
        }

        private void Drop(string reason, int count)
        {
            if (count <= 0) return;
            lock (_rows) _diagnostics.Dropped += count;
            Report(new AnalyticsStatus(AnalyticsStatusKind.Dropped, reason, count, -1));
        }

        private void Report(AnalyticsStatus status)
        {
            try
            {
                StatusChanged?.Invoke(status);
            }
            catch (Exception)
            {
                // A listener's bug must not stop the queue.
            }
        }

        private long NowMs()
        {
            return (_runtime.Clock != null ? _runtime.Clock() : DateTimeOffset.UtcNow).ToUnixTimeMilliseconds();
        }

        private double NextRandom()
        {
            if (_runtime.Random != null) return _runtime.Random();
            lock (_random) return _rng.NextDouble();
        }

        private string NewId()
        {
            return _runtime.NewId != null ? _runtime.NewId() : Guid.NewGuid().ToString("D");
        }

        private static int SizeOf(JObject row)
        {
            return Encoding.UTF8.GetByteCount(row.ToString(Formatting.None));
        }

        private sealed class Identity
        {
            public Identity(string deviceId, string userId, string sessionId, string platform, string appVersion)
            {
                DeviceId = string.IsNullOrEmpty(deviceId) ? "unknown-device" : deviceId;
                UserId = userId;
                SessionId = string.IsNullOrEmpty(sessionId) ? null : sessionId;
                Platform = string.IsNullOrEmpty(platform) ? null : platform;
                AppVersion = string.IsNullOrEmpty(appVersion) ? null : appVersion;
            }

            public string DeviceId { get; }

            public string UserId { get; }

            public string SessionId { get; }

            public string Platform { get; }

            public string AppVersion { get; }
        }

        private readonly struct Capture
        {
            public Capture(string type, long timeMs, Identity identity, object properties, object userProperties)
            {
                Type = type;
                TimeMs = timeMs;
                Identity = identity;
                Properties = properties;
                UserProperties = userProperties;
            }

            public string Type { get; }

            public long TimeMs { get; }

            public Identity Identity { get; }

            public object Properties { get; }

            public object UserProperties { get; }
        }
    }
}
