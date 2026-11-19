using System;
using System.Globalization;

namespace PlaifulSdk
{
    /// <summary>
    /// When a failed request is tried again, and how long to wait first. Retries cover what may pass on its own
    /// (no response, <c>408</c>, <c>429</c>, <c>5xx</c>), with exponential backoff that honours <c>Retry-After</c>.
    /// Writes are never retried unless <see cref="RetryWrites"/> is set: a write that got no answer may have landed.
    /// </summary>
    public sealed class RetryPolicy
    {
        /// <summary>The default: up to 2 retries for reads, 0.5 s doubling, capped at 8 s.</summary>
        public static RetryPolicy Default => new RetryPolicy();

        /// <summary>Never retry.</summary>
        public static RetryPolicy None => new RetryPolicy { MaxRetries = 0 };

        /// <summary>How many times a request may be retried after the first attempt.</summary>
        public int MaxRetries { get; set; } = 2;

        /// <summary>The first backoff; each retry doubles it.</summary>
        public TimeSpan BaseDelay { get; set; } = TimeSpan.FromMilliseconds(500);

        /// <summary>The longest backoff the policy picks by itself.</summary>
        public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(8);

        /// <summary>A <c>Retry-After</c> longer than this isn't waited for: the failure is reported instead.</summary>
        public TimeSpan MaxRetryAfter { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>Also retry POST, PUT, PATCH and DELETE. Off by default.</summary>
        public bool RetryWrites { get; set; }

        /// <summary>True for a status that may pass if tried again: 408, 429 and 5xx.</summary>
        public static bool IsTransientStatus(int status)
        {
            return status == 408 || status == 429 || (status >= 500 && status <= 599);
        }

        /// <summary>True for methods that only read: GET, HEAD and OPTIONS.</summary>
        public static bool IsReadOnly(string method)
        {
            switch ((method ?? string.Empty).ToUpperInvariant())
            {
                case "GET":
                case "HEAD":
                case "OPTIONS":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Whether to try <paramref name="response"/>'s request again, given how many retries were already made.
        /// </summary>
        public bool ShouldRetry(string method, HttpResponse response, int retriesSoFar, DateTimeOffset now)
        {
            if (response == null) return false;
            if (retriesSoFar >= MaxRetries) return false;
            if (!RetryWrites && !IsReadOnly(method)) return false;
            if (response.IsTransportFailure) return true;
            if (!IsTransientStatus(response.Status)) return false;
            var retryAfter = ParseRetryAfter(response.GetHeader("Retry-After"), now);
            return !retryAfter.HasValue || retryAfter.Value <= MaxRetryAfter;
        }

        /// <summary>
        /// How long to wait before retry number <paramref name="retriesSoFar"/> + 1: the exponential backoff with
        /// jitter (capped at <see cref="MaxDelay"/>), or the server's <c>Retry-After</c> when that is longer.
        /// </summary>
        /// <param name="retriesSoFar">Retries already made (0 before the first retry).</param>
        /// <param name="response">The response being retried.</param>
        /// <param name="now">The current time, for an HTTP-date <c>Retry-After</c>.</param>
        /// <param name="jitter">A number in [0, 1) that spreads clients out; 0 for none.</param>
        public TimeSpan GetDelay(int retriesSoFar, HttpResponse response, DateTimeOffset now, double jitter)
        {
            var exponent = Math.Min(Math.Max(retriesSoFar, 0), 16);
            var backoffMs = BaseDelay.TotalMilliseconds * Math.Pow(2, exponent) + Math.Max(0, Math.Min(jitter, 1)) * BaseDelay.TotalMilliseconds;
            var backoff = TimeSpan.FromMilliseconds(Math.Min(backoffMs, MaxDelay.TotalMilliseconds));
            var retryAfter = ParseRetryAfter(response?.GetHeader("Retry-After"), now);
            return retryAfter.HasValue && retryAfter.Value > backoff ? retryAfter.Value : backoff;
        }

        /// <summary>
        /// Parses a <c>Retry-After</c> header: delta-seconds or an HTTP date. Null when absent or unreadable;
        /// a date in the past is zero.
        /// </summary>
        public static TimeSpan? ParseRetryAfter(string value, DateTimeOffset now)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var t = value.Trim();
            if (double.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds))
            {
                return TimeSpan.FromSeconds(Math.Max(0, seconds));
            }

            if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
            {
                var wait = at - now;
                return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
            }

            return null;
        }
    }
}
