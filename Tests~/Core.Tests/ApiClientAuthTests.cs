using System.Threading.Tasks;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class ApiClientAuthTests
    {
        private const string Url = "https://api.example.com/game/npc-portraits";

        [Fact]
        public async Task Sends_the_bearer_token_accept_and_contract_headers()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "[]"));
            await FakeHttp.Client(http).GetJsonAsync(Url);
            var h = http.Requests[0].Headers;
            Assert.Equal("Bearer tok", h["Authorization"]);
            Assert.Equal("application/json", h["Accept"]);
            Assert.Equal(ContractVersion.Current, h[ContractVersion.HeaderName]);
        }

        [Fact]
        public async Task A_401_forces_one_refresh_and_one_retry()
        {
            var tokens = new StaticTokenProvider("stale", "uid-1", () => "fresh");
            var http = new FakeHttp(FakeHttp.Json(401, "{\"message\":\"Unauthorized\"}"), FakeHttp.Json(200, "{}"));
            var r = await FakeHttp.Client(http, tokens).GetJsonAsync(Url);
            Assert.True(r.Ok);
            Assert.Equal(1, tokens.RefreshCount);
            Assert.Equal("Bearer stale", http.Requests[0].Headers["Authorization"]);
            Assert.Equal("Bearer fresh", http.Requests[1].Headers["Authorization"]);
        }

        [Fact]
        public async Task A_second_401_is_reported_as_unauthorized()
        {
            var tokens = new StaticTokenProvider("stale", "uid-1", () => "still-bad");
            var http = new FakeHttp(FakeHttp.Json(401, "{}"), FakeHttp.Json(401, "{\"message\":\"Unauthorized\"}"));
            var r = await FakeHttp.Client(http, tokens).GetJsonAsync(Url);
            Assert.Equal(PlaifulErrorCode.Unauthorized, r.Error.Code);
            Assert.Equal(401, r.Status);
            Assert.Equal(1, tokens.RefreshCount);
            Assert.Equal(2, http.Requests.Count);
        }

        [Fact]
        public async Task Not_approved_is_a_forbidden_error_that_is_not_retried()
        {
            var http = new FakeHttp(FakeHttp.Json(403, "{\"error\":\"not_approved\",\"message\":\"Ask the studio.\"}"));
            var r = await FakeHttp.Client(http).GetJsonAsync(Url);
            Assert.True(r.Error.IsNotApproved);
            Assert.Equal("Ask the studio.", r.Error.Message);
            Assert.Single(http.Requests);
        }

        [Fact]
        public async Task Reads_each_error_body_shape()
        {
            var partner = new FakeHttp(FakeHttp.Json(401, "{\"success\":false,\"error\":\"your sign-in has expired\",\"code\":\"session_expired\"}"));
            var a = await FakeHttp.Client(partner, new StaticTokenProvider("t")).GetJsonAsync(Url, AuthMode.None);
            Assert.Equal("session_expired", a.Error.ServerCode);
            Assert.Equal("your sign-in has expired", a.Error.Message);

            var nested = new FakeHttp(FakeHttp.Json(409, "{\"error\":{\"code\":\"conflict\",\"message\":\"changed\"}}"));
            var b = await FakeHttp.Client(nested).GetJsonAsync(Url);
            Assert.Equal(PlaifulErrorCode.Conflict, b.Error.Code);
            Assert.Equal("changed", b.Error.Message);

            var text = new FakeHttp(FakeHttp.Json(404, "Not here"));
            var c = await FakeHttp.Client(text).GetJsonAsync(Url);
            Assert.Equal(PlaifulErrorCode.NotFound, c.Error.Code);
            Assert.Equal("Not here", c.Error.Message);
        }

        [Fact]
        public async Task Without_a_provider_or_a_player_nothing_is_sent()
        {
            var http = new FakeHttp();
            var noProvider = await new ApiClient(http).GetJsonAsync(Url);
            Assert.Equal(PlaifulErrorCode.NotConfigured, noProvider.Error.Code);

            var nobody = await new ApiClient(http, new StaticTokenProvider(null)).GetJsonAsync(Url);
            Assert.Equal(PlaifulErrorCode.Unauthorized, nobody.Error.Code);
            Assert.Equal("not_signed_in", nobody.Error.ServerCode);
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task Public_calls_send_no_token_and_bad_json_is_an_invalid_response()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "<html>"));
            var r = await new ApiClient(http).GetJsonAsync("https://cdn.example.net/x", AuthMode.None);
            Assert.False(http.Requests[0].Headers.ContainsKey("Authorization"));
            Assert.Equal(PlaifulErrorCode.InvalidResponse, r.Error.Code);
        }
    }
}
