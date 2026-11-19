using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class ContentReaderTests
    {
        private const string Api = "https://api.example.com";

        private static ContentReader Reader(FakeHttp http, string api = Api, int maxPages = 100)
        {
            return new ContentReader(FakeHttp.Client(http), api, new ContentReaderOptions { PageSize = 2, MaxPages = maxPages });
        }

        [Fact]
        public async Task Walks_last_key_through_every_page()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"items\":[{\"uuid\":\"a\"},{\"uuid\":\"b\"}],\"count\":2,\"last_key\":\"b\"}"),
                FakeHttp.Json(200, "{\"items\":[{\"uuid\":\"c\"}],\"count\":1,\"last_key\":\"c d\"}"),
                FakeHttp.Json(200, "{\"items\":[{\"uuid\":\"e\"}],\"count\":1}"));
            var r = await Reader(http).ListAsync("npc-portraits");
            Assert.True(r.Ok);
            Assert.Equal(new[] { "a", "b", "c", "e" }, r.Value.Select(x => (string)x["uuid"]));
            Assert.Equal(Api + "/game/npc-portraits?limit=2", http.Requests[0].Url);
            Assert.Equal(Api + "/game/npc-portraits?limit=2&last_key=b", http.Requests[1].Url);
            Assert.Equal(Api + "/game/npc-portraits?limit=2&last_key=c%20d", http.Requests[2].Url);
            Assert.DoesNotContain("product=", http.Requests[0].Url);
        }

        [Fact]
        public async Task Stops_when_the_cursor_does_not_advance()
        {
            var page = "{\"items\":[{\"uuid\":\"a\"}],\"last_key\":\"a\"}";
            var http = new FakeHttp((req, i) => FakeHttp.Json(200, page));
            var r = await Reader(http).ListAsync("crew-portraits");
            Assert.True(r.Ok);
            Assert.Equal(2, http.Requests.Count);
            Assert.Equal(2, r.Value.Count);
        }

        [Fact]
        public async Task Stops_at_the_page_cap()
        {
            var http = new FakeHttp((req, i) => FakeHttp.Json(200, "{\"items\":[{\"uuid\":\"x" + i + "\"}],\"last_key\":\"k" + i + "\"}"));
            var r = await Reader(http, maxPages: 3).ListAsync("crew-portraits");
            Assert.True(r.Ok);
            Assert.Equal(3, http.Requests.Count);
            Assert.Equal(3, r.Value.Count);
        }

        [Fact]
        public async Task Accepts_a_bare_array_and_ignores_null_or_empty_last_key()
        {
            var bare = new FakeHttp(FakeHttp.Json(200, "[{\"uuid\":\"a\"},{\"uuid\":\"b\"},7]"));
            var a = await Reader(bare).ListAsync("legacy");
            Assert.Equal(2, a.Value.Count);

            var nullKey = new FakeHttp(FakeHttp.Json(200, "{\"items\":[],\"count\":0,\"last_key\":null}"));
            Assert.Empty((await Reader(nullKey).ListAsync("x")).Value);
            var emptyKey = new FakeHttp(FakeHttp.Json(200, "{\"items\":[],\"last_key\":\"\"}"));
            Assert.Empty((await Reader(emptyKey).ListAsync("x")).Value);
        }

        [Fact]
        public async Task A_failed_page_fails_the_list_instead_of_returning_part_of_it()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"items\":[{\"uuid\":\"a\"}],\"last_key\":\"a\"}"),
                FakeHttp.Json(404, "{\"error\":\"not_found\"}"));
            var r = await Reader(http).ListAsync("x");
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.NotFound, r.Error.Code);
        }

        [Fact]
        public async Task An_unexpected_shape_is_an_invalid_response()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"rows\":[]}"));
            var r = await Reader(http).ListAsync("x");
            Assert.Equal(PlaifulErrorCode.InvalidResponse, r.Error.Code);
        }

        [Fact]
        public async Task Converts_records_to_the_callers_type()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"items\":[{\"uuid\":\"a\",\"name\":\"Ada\",\"level\":3}]}"));
            var r = await Reader(http).ListAsync<Crew>("crew");
            Assert.Equal("Ada", r.Value[0].Name);
            Assert.Equal(3, r.Value[0].Level);

            var bad = new FakeHttp(FakeHttp.Json(200, "{\"items\":[{\"uuid\":\"a\",\"level\":\"lots\"}]}"));
            var b = await Reader(bad).ListAsync<Crew>("crew");
            Assert.Equal(PlaifulErrorCode.InvalidResponse, b.Error.Code);
        }

        [Fact]
        public async Task Get_reads_item_wrappers_bare_records_and_reports_404()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"item\":{\"uuid\":\"a\"}}"),
                FakeHttp.Json(200, "{\"uuid\":\"b\"}"),
                FakeHttp.Json(404, "{\"error\":\"not_found\"}"));
            var reader = Reader(http);
            Assert.Equal("a", (string)(await reader.GetAsync("x", "a")).Value["uuid"]);
            Assert.Equal("b", (string)(await reader.GetAsync("x", "b")).Value["uuid"]);
            Assert.Equal(PlaifulErrorCode.NotFound, (await reader.GetAsync("x", "c")).Error.Code);
            Assert.Equal(Api + "/game/x/a", http.Requests[0].Url);
        }

        [Fact]
        public async Task Without_a_gateway_calls_are_not_configured()
        {
            var http = new FakeHttp();
            var r = await Reader(http, api: "(pending)").ListAsync("x");
            Assert.Equal(PlaifulErrorCode.NotConfigured, r.Error.Code);
            Assert.Empty(http.Requests);
        }

        [Fact]
        public async Task Agent_names_must_be_bare()
        {
            var reader = Reader(new FakeHttp());
            await Assert.ThrowsAsync<ArgumentNullException>(() => reader.ListAsync(null));
            await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync("../admin"));
            await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync("ironheads/npc"));
            Assert.True(ContentReader.IsAgentName("profilePic"));
        }

        private sealed class Crew
        {
            public string Uuid { get; set; }
            public string Name { get; set; }
            public int Level { get; set; }
        }
    }
}
