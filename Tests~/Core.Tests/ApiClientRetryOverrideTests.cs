using System.Threading.Tasks;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class ApiClientRetryOverrideTests
    {
        [Fact]
        public async Task A_per_call_policy_can_retry_an_idempotent_post()
        {
            var http = new FakeHttp(FakeHttp.Json(429, "{}"), FakeHttp.Json(200, "{}"));
            var r = await FakeHttp.Client(http).SendJsonAsync("POST", "https://gw.example.com/x", null, AuthMode.Required, new RetryPolicy { RetryWrites = true }, default);
            Assert.True(r.Ok);
            Assert.Equal(2, http.Requests.Count);

            var plain = new FakeHttp(FakeHttp.Json(429, "{}"));
            var once = await FakeHttp.Client(plain).SendJsonAsync("POST", "https://gw.example.com/x");
            Assert.Equal(PlaifulErrorCode.Throttled, once.Error.Code);
            Assert.Single(plain.Requests);
        }

        [Fact]
        public async Task A_token_exception_becomes_its_error()
        {
            var tokens = new ThrowingTokens();
            var r = await FakeHttp.Client(new FakeHttp(), tokens).GetJsonAsync("https://gw.example.com/x");
            Assert.Equal(PlaifulErrorCode.Network, r.Error.Code);
            Assert.Equal("offline", r.Error.Message);
        }

        private sealed class ThrowingTokens : ITokenProvider
        {
            public string Uid => "u";

            public Task<string> GetTokenAsync(bool forceRefresh)
            {
                throw new PlaifulTokenException(PlaifulError.Network("offline"));
            }
        }
    }
}
