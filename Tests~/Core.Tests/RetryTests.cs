using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class RetryTests
    {
        private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

        [Theory]
        [InlineData("GET", 0, true)]
        [InlineData("GET", 408, true)]
        [InlineData("GET", 429, true)]
        [InlineData("GET", 500, true)]
        [InlineData("GET", 503, true)]
        [InlineData("GET", 400, false)]
        [InlineData("GET", 401, false)]
        [InlineData("GET", 403, false)]
        [InlineData("GET", 404, false)]
        [InlineData("GET", 409, false)]
        [InlineData("POST", 503, false)]
        [InlineData("PATCH", 0, false)]
        [InlineData("PATCH", 429, false)]
        public void Retries_transient_failures_of_reads_only(string method, int status, bool retry)
        {
            var response = status == 0 ? HttpResponse.Failed("offline") : FakeHttp.Json(status, "{}");
            Assert.Equal(retry, RetryPolicy.Default.ShouldRetry(method, response, 0, Now));
        }

        [Fact]
        public void Stops_after_max_retries_and_can_opt_into_writes()
        {
            var policy = new RetryPolicy { MaxRetries = 2 };
            var r = FakeHttp.Json(503, "{}");
            Assert.True(policy.ShouldRetry("GET", r, 1, Now));
            Assert.False(policy.ShouldRetry("GET", r, 2, Now));
            Assert.True(new RetryPolicy { RetryWrites = true }.ShouldRetry("POST", r, 0, Now));
            Assert.False(RetryPolicy.None.ShouldRetry("GET", r, 0, Now));
        }

        [Fact]
        public void Backoff_doubles_from_the_base_and_is_capped()
        {
            var p = new RetryPolicy { BaseDelay = TimeSpan.FromMilliseconds(500), MaxDelay = TimeSpan.FromSeconds(3) };
            var r = FakeHttp.Json(503, "{}");
            Assert.Equal(500, p.GetDelay(0, r, Now, 0).TotalMilliseconds);
            Assert.Equal(1000, p.GetDelay(1, r, Now, 0).TotalMilliseconds);
            Assert.Equal(2250, p.GetDelay(2, r, Now, 0.5).TotalMilliseconds);
            Assert.Equal(3000, p.GetDelay(5, r, Now, 0).TotalMilliseconds);
        }

        [Fact]
        public void Retry_after_wins_when_longer_and_too_long_is_not_waited_for()
        {
            var p = RetryPolicy.Default;
            var seconds = FakeHttp.Json(429, "{}", ("Retry-After", "5"));
            Assert.Equal(TimeSpan.FromSeconds(5), p.GetDelay(0, seconds, Now, 0));
            var date = FakeHttp.Json(503, "{}", ("Retry-After", Now.AddSeconds(12).ToString("r")));
            Assert.Equal(TimeSpan.FromSeconds(12), p.GetDelay(0, date, Now, 0));
            var tooLong = FakeHttp.Json(429, "{}", ("Retry-After", "120"));
            Assert.False(p.ShouldRetry("GET", tooLong, 0, Now));
        }

        [Theory]
        [InlineData("3", 3000.0)]
        [InlineData("1.5", 1500.0)]
        [InlineData("Wed, 18 Nov 2026 11:59:00 GMT", 0.0)]
        [InlineData("Wed, 18 Nov 2026 12:00:30 GMT", 30000.0)]
        public void Parses_retry_after_seconds_and_dates(string header, double ms)
        {
            Assert.Equal(ms, RetryPolicy.ParseRetryAfter(header, Now).Value.TotalMilliseconds);
        }

        [Fact]
        public void Unreadable_retry_after_is_ignored()
        {
            Assert.Null(RetryPolicy.ParseRetryAfter(null, Now));
            Assert.Null(RetryPolicy.ParseRetryAfter("soon", Now));
        }

        [Fact]
        public async Task Api_client_retries_a_503_then_succeeds()
        {
            var delays = new List<TimeSpan>();
            var http = new FakeHttp(FakeHttp.Json(503, "{}"), FakeHttp.Json(200, "{\"ok\":true}"));
            var r = await FakeHttp.Client(http, delays: delays).GetJsonAsync("https://api.example.com/game/x");
            Assert.True(r.Ok);
            Assert.Equal(2, http.Requests.Count);
            Assert.Single(delays);
        }

        [Fact]
        public async Task Api_client_reports_a_write_failure_without_retrying()
        {
            var http = new FakeHttp(FakeHttp.Json(503, "{\"error\":\"busy\"}"));
            var r = await FakeHttp.Client(http).SendJsonAsync("POST", "https://api.example.com/x", null);
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.Server, r.Error.Code);
            Assert.Single(http.Requests);
        }

        [Fact]
        public async Task Api_client_maps_network_and_timeout_after_retries()
        {
            var offline = new FakeHttp((req, i) => HttpResponse.Failed("connection refused"));
            var r = await FakeHttp.Client(offline).GetJsonAsync("https://api.example.com/x");
            Assert.Equal(PlaifulErrorCode.Network, r.Error.Code);
            Assert.Equal(3, offline.Requests.Count);

            var slow = new FakeHttp((req, i) => HttpResponse.Failed("Request timeout", timedOut: true));
            var t = await FakeHttp.Client(slow, retry: RetryPolicy.None).GetJsonAsync("https://api.example.com/x");
            Assert.Equal(PlaifulErrorCode.Timeout, t.Error.Code);
        }

        [Fact]
        public async Task Api_client_turns_a_throwing_transport_into_a_network_error()
        {
            var http = new FakeHttp((req, i) => throw new InvalidOperationException("boom"));
            var r = await FakeHttp.Client(http, retry: RetryPolicy.None).GetJsonAsync("https://api.example.com/x");
            Assert.Equal(PlaifulErrorCode.Network, r.Error.Code);
        }
    }
}
