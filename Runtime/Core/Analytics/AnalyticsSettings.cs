using System;
using System.Collections.Generic;

namespace PlaifulSdk
{
    /// <summary>
    /// Where and how analytics events are sent: the product's ingest URL and key for one environment, the device's
    /// identity, and the queue's limits (the ingest route's caps: 500 events and 1 MiB per request, 32 KiB per event;
    /// 300 requests per 10 seconds per key, 600 per product).
    /// </summary>
    public sealed class AnalyticsSettings
    {
        /// <summary>The ingest URL, already ending in <c>/{product}/events</c> (the client configuration's <c>analyticsIngestUrl</c>).</summary>
        public string Url { get; set; }

        /// <summary>The product's ingest key for this environment (write-only, made to ship), sent as <c>Authorization: Bearer</c>.</summary>
        public string Key { get; set; }

        /// <summary>The product id, checked against the server's acknowledgement.</summary>
        public string Product { get; set; }

        /// <summary>The environment (<c>dev</c>, <c>staging</c>, <c>prod</c>), sent with each batch as a guard.</summary>
        public string Environment { get; set; }

        /// <summary>A stable id for this install (no personal data).</summary>
        public string DeviceId { get; set; }

        /// <summary>This run's session id.</summary>
        public string SessionId { get; set; }

        /// <summary>The platform, for example <c>windows</c>, <c>android</c>, <c>webgl</c>.</summary>
        public string Platform { get; set; }

        /// <summary>The game's version.</summary>
        public string AppVersion { get; set; }

        /// <summary>A batch is sent once this many events are queued. Default 20.</summary>
        public int FlushEvents { get; set; } = 20;

        /// <summary>A batch is sent at least this often while events are queued. Default 30 seconds.</summary>
        public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>The most events in one request (the route's cap is 500).</summary>
        public int MaxBatchEvents { get; set; } = 500;

        /// <summary>The most bytes of JSON in one request, before compression (the route's cap is 1 MiB).</summary>
        public int MaxBatchBytes { get; set; } = 1000000;

        /// <summary>The largest single event (the route's cap is 32 KiB).</summary>
        public int MaxEventBytes { get; set; } = 32768;

        /// <summary>Events admitted but not yet written to the queue; more are dropped (gameplay never waits).</summary>
        public int MaxPending { get; set; } = 256;

        /// <summary>Events kept on disk; more are dropped.</summary>
        public int MaxQueued { get; set; } = 1000;

        /// <summary>Events older than this are dropped (the route rejects them after 30 days).</summary>
        public TimeSpan MaxAge { get; set; } = TimeSpan.FromDays(30);

        /// <summary>Gzip request bodies when the platform can.</summary>
        public bool Gzip { get; set; } = true;

        /// <summary>The longest backoff after <c>429</c> or <c>5xx</c> (a longer <c>Retry-After</c> is still honoured).</summary>
        public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>The shortest gap between two requests from this device.</summary>
        public TimeSpan MinSendInterval { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>The timeout per request.</summary>
        public int TimeoutSeconds { get; set; } = 15;

        /// <summary>
        /// What's missing or wrong for sending (empty when ready): the URL (it must be https, or http to
        /// <c>localhost</c>), the key, the product, the environment.
        /// </summary>
        public IReadOnlyList<string> Missing()
        {
            var missing = new List<string>();
            var url = ConfigValues.CleanUrl(Url);
            if (url == null) missing.Add("analyticsIngestUrl");
            else if (!IsValidUrl(url)) missing.Add("analyticsIngestUrl (must be a plain https URL)");
            if (ConfigValues.Clean(Key) == null) missing.Add("analyticsIngestKey");
            if (ConfigValues.Clean(Product) == null) missing.Add("productId");
            if (ConfigValues.Clean(Environment) == null) missing.Add("environment");
            return missing;
        }

        /// <summary>True for https (or http to localhost), with no credentials, query or fragment.</summary>
        public static bool IsValidUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
            var local = u.Host == "localhost" || u.Host == "127.0.0.1";
            var scheme = u.Scheme == "https" || (local && u.Scheme == "http");
            return scheme && string.IsNullOrEmpty(u.UserInfo) && string.IsNullOrEmpty(u.Query) && string.IsNullOrEmpty(u.Fragment);
        }
    }

    /// <summary>The kinds of <see cref="AnalyticsStatus"/>.</summary>
    public enum AnalyticsStatusKind
    {
        /// <summary>The queue opened; <see cref="AnalyticsStatus.Backlog"/> events were waiting from earlier runs.</summary>
        Ready,

        /// <summary>Events were dropped (<see cref="AnalyticsStatus.Reason"/> says why).</summary>
        Dropped,

        /// <summary>A batch was acknowledged and released from the queue.</summary>
        Acknowledged,

        /// <summary>A batch will be retried after <see cref="AnalyticsStatus.Delay"/> (<c>429</c>, <c>5xx</c>, offline).</summary>
        Retry,

        /// <summary>Sending stopped: the server refused the key or the request. The queue is kept; fix the config.</summary>
        Paused,

        /// <summary>The queue's storage failed.</summary>
        Error,
    }

    /// <summary>One event the server rejected in an acknowledged batch.</summary>
    public sealed class RejectedEvent
    {
        /// <summary>Creates a value.</summary>
        public RejectedEvent(int index, string eventId, string reason)
        {
            Index = index;
            EventId = eventId;
            Reason = reason;
        }

        /// <summary>Its index in the batch.</summary>
        public int Index { get; }

        /// <summary>Its event id.</summary>
        public string EventId { get; }

        /// <summary>The server's reason, or a generic one.</summary>
        public string Reason { get; }
    }

    /// <summary>Something that happened to the analytics queue.</summary>
    public sealed class AnalyticsStatus
    {
        /// <summary>Creates a status.</summary>
        public AnalyticsStatus(AnalyticsStatusKind kind, string reason = null, int count = 0, int backlog = -1, int httpStatus = 0, TimeSpan? delay = null, IReadOnlyList<RejectedEvent> rejected = null)
        {
            Kind = kind;
            Reason = reason;
            Count = count;
            Backlog = backlog;
            HttpStatus = httpStatus;
            Delay = delay;
            Rejected = rejected ?? Array.Empty<RejectedEvent>();
        }

        /// <summary>What happened.</summary>
        public AnalyticsStatusKind Kind { get; }

        /// <summary>Why, in words.</summary>
        public string Reason { get; }

        /// <summary>How many events it concerns.</summary>
        public int Count { get; }

        /// <summary>Events still queued afterwards, or -1 when unknown.</summary>
        public int Backlog { get; }

        /// <summary>The HTTP status, or 0.</summary>
        public int HttpStatus { get; }

        /// <summary>The wait before the next try, for <see cref="AnalyticsStatusKind.Retry"/>.</summary>
        public TimeSpan? Delay { get; }

        /// <summary>The events the server rejected, for <see cref="AnalyticsStatusKind.Acknowledged"/>.</summary>
        public IReadOnlyList<RejectedEvent> Rejected { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            return Kind + (HttpStatus > 0 ? " " + HttpStatus : string.Empty) + (Count > 0 ? " x" + Count : string.Empty) +
                   (Reason != null ? ": " + Reason : string.Empty) + (Backlog >= 0 ? " (backlog " + Backlog + ")" : string.Empty);
        }
    }

    /// <summary>Counters since the queue started.</summary>
    public sealed class AnalyticsDiagnostics
    {
        /// <summary>Events dropped.</summary>
        public int Dropped { get; set; }

        /// <summary>Batches retried.</summary>
        public int Retries { get; set; }

        /// <summary>Events acknowledged.</summary>
        public int Acknowledged { get; set; }

        /// <summary>Events the server rejected.</summary>
        public int Rejected { get; set; }

        /// <summary>Requests sent.</summary>
        public int Requests { get; set; }

        /// <summary>Events queued now.</summary>
        public int Backlog { get; set; }

        /// <summary>A copy.</summary>
        public AnalyticsDiagnostics Clone()
        {
            return (AnalyticsDiagnostics)MemberwiseClone();
        }
    }
}
