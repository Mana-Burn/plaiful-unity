using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    /// <summary>A disk cache in a fresh temp folder, removed afterwards, with a clock the test moves.</summary>
    internal sealed class TempCache : IDisposable
    {
        public TempCache()
        {
            Dir = Path.Combine(Path.GetTempPath(), "plaiful-cache-tests", Guid.NewGuid().ToString("N"));
            Disk = new DiskCache(Dir, clock: () => Now);
        }

        public string Dir { get; }

        public DiskCache Disk { get; }

        public DateTime Now { get; set; } = new DateTime(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);

        public ContentCacheOptions Options(bool? ifNoneMatch = null)
        {
            return new ContentCacheOptions { Clock = () => Now, SendIfNoneMatch = ifNoneMatch };
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Dir, true);
            }
            catch (IOException)
            {
            }
        }
    }

    public class ContentCacheTests : IDisposable
    {
        private const string Api = "https://api.example.com";
        private readonly TempCache _cache = new TempCache();

        public void Dispose()
        {
            _cache.Dispose();
        }

        private ContentReader Reader(FakeHttp http, int pageSize = 2, bool? ifNoneMatch = null)
        {
            return new ContentReader(FakeHttp.Client(http, retry: RetryPolicy.None), Api,
                new ContentReaderOptions { PageSize = pageSize, Cache = _cache.Options(ifNoneMatch) }, _cache.Disk);
        }

        private static HttpResponse Page(string items, string lastKey = null, params (string, string)[] headers)
        {
            return FakeHttp.Json(200, "{\"items\":[" + items + "]" + (lastKey != null ? ",\"last_key\":\"" + lastKey + "\"" : string.Empty) + "}", headers);
        }

        private static HttpResponse NotModified(params (string, string)[] headers)
        {
            return FakeHttp.Json(304, null, headers);
        }

        private static string[] Uuids(IEnumerable<JObject> records)
        {
            return records.Select(r => (string)r["uuid"]).ToArray();
        }

        [Fact]
        public async Task A_list_is_kept_and_revalidated_with_its_etag_on_the_first_page_only()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"},{\"uuid\":\"b\"}", "b", ("ETag", "\"v7\""), ("X-Data-Version", "v7")),
                Page("{\"uuid\":\"c\"}", null, ("ETag", "\"v7\"")),
                NotModified(("ETag", "\"v7\"")));
            var reader = Reader(http);

            var first = await reader.ListAsync("monsters");
            Assert.True(first.Ok);
            Assert.Equal(new[] { "a", "b", "c" }, Uuids(first.Value));
            Assert.Equal(CacheSource.Network, first.Cache.Source);
            Assert.False(first.FromCache);
            Assert.Equal("\"v7\"", first.Cache.ETag);
            Assert.Equal("v7", first.Cache.Version);
            Assert.False(http.Requests[0].Headers.ContainsKey("If-None-Match"));

            var second = await reader.ListAsync("monsters");
            Assert.True(second.Ok);
            Assert.Equal(304, second.Status);
            Assert.True(second.FromCache);
            Assert.Equal(CacheSource.Revalidated, second.Cache.Source);
            Assert.False(second.Cache.IsStale);
            Assert.Equal(new[] { "a", "b", "c" }, Uuids(second.Value));
            Assert.Equal("\"v7\"", http.Requests[2].Headers["If-None-Match"]);
            Assert.Equal(Api + "/game/monsters?limit=2", http.Requests[2].Url);
            Assert.Equal(3, http.Requests.Count);
        }

        [Fact]
        public async Task A_weak_etag_goes_back_as_it_came_and_a_changed_list_is_downloaded_again()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"}", null, ("ETag", "W/\"x1\"")),
                Page("{\"uuid\":\"z\"}", null, ("ETag", "W/\"x2\"")),
                NotModified());
            var reader = Reader(http);
            await reader.ListAsync("lands");
            var changed = await reader.ListAsync("lands");
            Assert.Equal("W/\"x1\"", http.Requests[1].Headers["If-None-Match"]);
            Assert.Equal(CacheSource.Network, changed.Cache.Source);
            Assert.Equal(new[] { "z" }, Uuids(changed.Value));
            await reader.ListAsync("lands");
            Assert.Equal("W/\"x2\"", http.Requests[2].Headers["If-None-Match"]);
        }

        [Theory]
        [InlineData(0, "network")]
        [InlineData(401, "unauthorized")]
        [InlineData(403, "forbidden")]
        [InlineData(503, "server")]
        public async Task Offline_or_refused_serves_the_kept_copy_and_says_why(int status, string code)
        {
            var http = new FakeHttp((req, i) => i == 0
                ? Page("{\"uuid\":\"a\"}", null, ("ETag", "\"v1\""))
                : status == 0 ? HttpResponse.Failed("offline") : FakeHttp.Json(status, "{\"error\":\"nope\"}"));
            var reader = Reader(http);
            await reader.ListAsync("shops");
            var r = await reader.ListAsync("shops");
            Assert.True(r.Ok);
            Assert.Equal(new[] { "a" }, Uuids(r.Value));
            Assert.Equal(CacheSource.Cache, r.Cache.Source);
            Assert.True(r.Cache.IsStale);
            Assert.Equal(code, r.Cache.RefreshError.Code);
        }

        [Fact]
        public async Task With_nothing_kept_a_failure_is_a_failure()
        {
            var http = new FakeHttp(HttpResponse.Failed("offline"));
            var r = await Reader(http).ListAsync("shops");
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.Network, r.Error.Code);
        }

        [Fact]
        public async Task Without_an_etag_the_copy_is_used_until_it_is_old_then_refreshed()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"}"),
                Page("{\"uuid\":\"b\"}"));
            var reader = Reader(http);
            await reader.ListAsync("world-map");

            _cache.Now = _cache.Now.AddHours(17);
            var young = await reader.ListAsync("world-map");
            Assert.Single(http.Requests);
            Assert.Equal(CacheSource.Cache, young.Cache.Source);
            Assert.False(young.Cache.IsStale);
            Assert.Equal(0, young.Status);

            _cache.Now = _cache.Now.AddHours(2);
            var old = await reader.ListAsync("world-map");
            Assert.Equal(2, http.Requests.Count);
            Assert.False(http.Requests[1].Headers.ContainsKey("If-None-Match"));
            Assert.Equal(new[] { "b" }, Uuids(old.Value));
            Assert.Equal(CacheSource.Network, old.Cache.Source);
        }

        [Fact]
        public async Task A_version_without_an_etag_is_asked_about_as_a_strong_etag_once_old()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"}", null, ("X-Data-Version", "v3")),
                NotModified());
            var reader = Reader(http);
            var first = await reader.ListAsync("cities");
            Assert.Equal("v3", first.Cache.Version);
            Assert.Null(first.Cache.ETag);
            _cache.Now = _cache.Now.AddHours(19);
            var r = await reader.ListAsync("cities");
            Assert.Equal("\"v3\"", http.Requests[1].Headers["If-None-Match"]);
            Assert.Equal(CacheSource.Revalidated, r.Cache.Source);

            // Confirmed now: young again, so no request for another 18 hours.
            await reader.ListAsync("cities");
            Assert.Equal(2, http.Requests.Count);
        }

        [Fact]
        public async Task With_if_none_match_off_a_copy_with_an_etag_is_refreshed_by_age_too()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"}", null, ("ETag", "\"v1\"")),
                Page("{\"uuid\":\"b\"}", null, ("ETag", "\"v2\"")));
            var reader = Reader(http, ifNoneMatch: false);
            await reader.ListAsync("monsters");
            _cache.Now = _cache.Now.AddHours(10);
            var young = await reader.ListAsync("monsters");
            Assert.Single(http.Requests);
            Assert.Equal(CacheSource.Cache, young.Cache.Source);
            _cache.Now = _cache.Now.AddHours(9);
            var old = await reader.ListAsync("monsters");
            Assert.False(http.Requests[1].Headers.ContainsKey("If-None-Match"));
            Assert.Equal(new[] { "b" }, Uuids(old.Value));
        }

        [Fact]
        public async Task A_first_page_with_the_kept_version_ends_a_multi_page_list_early()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"}", "a", ("X-Data-Version", "v9")),
                Page("{\"uuid\":\"b\"}"),
                Page("{\"uuid\":\"a2\"}", "a2", ("X-Data-Version", "v9")));
            var reader = Reader(http, ifNoneMatch: false);
            await reader.ListAsync("weapons");
            _cache.Now = _cache.Now.AddHours(19);
            var r = await reader.ListAsync("weapons");
            Assert.Equal(3, http.Requests.Count);
            Assert.False(http.Requests[2].Headers.ContainsKey("If-None-Match"));
            Assert.Equal(CacheSource.Revalidated, r.Cache.Source);
            Assert.Equal(new[] { "a", "b" }, Uuids(r.Value));
        }

        [Fact]
        public async Task Refresh_asks_unconditionally_and_cache_only_never_asks()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"}", null, ("ETag", "\"e1\"")),
                Page("{\"uuid\":\"b\"}", null, ("ETag", "\"e2\"")));
            var reader = Reader(http);
            var none = await reader.ListAsync("armor", new ContentQuery { CacheOnly = true });
            Assert.False(none.Ok);
            Assert.Equal(PlaifulErrorCode.NotFound, none.Error.Code);
            Assert.Equal("not_cached", none.Error.ServerCode);
            Assert.Empty(http.Requests);

            await reader.ListAsync("armor");
            var refreshed = await reader.ListAsync("armor", new ContentQuery { Refresh = true });
            Assert.False(http.Requests[1].Headers.ContainsKey("If-None-Match"));
            Assert.Equal(new[] { "b" }, Uuids(refreshed.Value));

            var kept = await reader.ListAsync("armor", new ContentQuery { CacheOnly = true });
            Assert.Equal(new[] { "b" }, Uuids(kept.Value));
            Assert.Equal(2, http.Requests.Count);
        }

        [Fact]
        public async Task TryGetCached_reads_the_kept_list_with_no_network_per_query()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"s1\"}", null, ("ETag", "\"m1\"")),
                Page("{\"uuid\":\"r1\"}", null, ("ETag", "\"m2\"")));
            var reader = Reader(http);
            Assert.False(reader.TryGetCached("places", out _));
            await reader.ListAsync("places", ContentQuery.Where("location_type", "SETTLEMENT"));
            await reader.ListAsync("places", ContentQuery.Where("location_type", "RUIN"));
            Assert.True(reader.TryGetCached("places", out var settlements, ContentQuery.Where("location_type", "SETTLEMENT")));
            Assert.Equal(new[] { "s1" }, Uuids(settlements));
            Assert.True(reader.TryGetCached("places", out var ruins, ContentQuery.Where("location_type", "RUIN")));
            Assert.Equal(new[] { "r1" }, Uuids(ruins));
            Assert.False(reader.TryGetCached("places", out _));

            // A new reader on the same disk (the next launch) sees them too, whatever its page size.
            var next = new ContentReader(FakeHttp.Client(new FakeHttp()), Api, new ContentReaderOptions { PageSize = 1000 }, new DiskCache(_cache.Dir));
            Assert.True(next.TryGetCached("places", out var again, ContentQuery.Where("location_type", "RUIN")));
            Assert.Equal(new[] { "r1" }, Uuids(again));
        }

        [Fact]
        public async Task Another_gateway_never_sees_this_ones_copy()
        {
            var http = new FakeHttp(Page("{\"uuid\":\"a\"}", null, ("ETag", "\"m1\"")));
            await Reader(http).ListAsync("npc");
            var other = new ContentReader(FakeHttp.Client(new FakeHttp()), "https://other.example.com", null, _cache.Disk);
            Assert.False(other.TryGetCached("npc", out _));
        }

        [Fact]
        public async Task A_kept_file_that_cannot_be_read_is_dropped_never_thrown()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"}", null, ("ETag", "\"m1\"")),
                Page("{\"uuid\":\"b\"}", null, ("ETag", "\"m2\"")));
            var reader = Reader(http);
            await reader.ListAsync("chests");
            foreach (var file in Directory.GetFiles(_cache.Dir, "*.bin")) File.WriteAllText(file, "{ not json");
            Assert.False(reader.TryGetCached("chests", out _));
            var r = await reader.ListAsync("chests");
            Assert.True(r.Ok);
            Assert.False(http.Requests[1].Headers.ContainsKey("If-None-Match"));
            Assert.Equal(new[] { "b" }, Uuids(r.Value));
        }

        [Fact]
        public async Task Query_parameters_are_sorted_encoded_and_checked()
        {
            var http = new FakeHttp(Page("{\"uuid\":\"a\"}"));
            var reader = Reader(http, pageSize: 5000);
            var q = new ContentQuery().With("tier", "a b&c").With("biome", "north");
            await reader.ListAsync("lands", q);
            Assert.Equal(Api + "/game/lands?limit=1000&biome=north&tier=a%20b%26c", http.Requests[0].Url);

            await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync("lands", ContentQuery.Where("limit", "5")));
            await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync("lands", ContentQuery.Where("last_key", "x")));
            await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync("lands", ContentQuery.Where("a/b", "x")));
            await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync("lands", ContentQuery.Where("a", "x\ny")));
            await Assert.ThrowsAsync<ArgumentException>(() => reader.ListAsync("lands", ContentQuery.Where("a", null)));
            Assert.Single(http.Requests);
        }

        [Theory]
        [InlineData("monsters")]
        [InlineData("dungeonRoom")]
        [InlineData("profilePic")]
        [InlineData("randomItem")]
        [InlineData("world-map")]
        [InlineData("npc")]
        public void Mana_Burns_agents_are_bare_agent_names(string agent)
        {
            Assert.True(ContentReader.IsAgentName(agent));
        }

        [Fact]
        public async Task A_record_is_kept_by_uuid_and_offline_comes_from_the_kept_list_too()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"item\":{\"uuid\":\"m-1\",\"name\":\"Wolf\"}}", ("ETag", "\"r1\"")),
                NotModified(),
                FakeHttp.Json(404, "{\"error\":\"not_found\"}"),
                Page("{\"uuid\":\"m-2\",\"name\":\"Bear\"}", null, ("ETag", "\"l1\"")),
                HttpResponse.Failed("offline"));
            var reader = Reader(http);
            var first = await reader.GetAsync("monsters", "m-1");
            Assert.Equal("Wolf", (string)first.Value["name"]);
            var second = await reader.GetAsync("monsters", "m-1");
            Assert.Equal("\"r1\"", http.Requests[1].Headers["If-None-Match"]);
            Assert.Equal(CacheSource.Revalidated, second.Cache.Source);
            Assert.True(reader.TryGetCached("monsters", "m-1", out var kept));
            Assert.Equal("Wolf", (string)kept["name"]);

            var gone = await reader.GetAsync("monsters", "m-1");
            Assert.False(gone.Ok);
            Assert.Equal(PlaifulErrorCode.NotFound, gone.Error.Code);
            Assert.False(reader.TryGetCached("monsters", "m-1", out _));

            await reader.ListAsync("monsters");
            var offline = await reader.GetAsync("monsters", "m-2");
            Assert.True(offline.Ok);
            Assert.Equal("Bear", (string)offline.Value["name"]);
            Assert.True(offline.Cache.IsStale);
            Assert.Equal(PlaifulErrorCode.Network, offline.Cache.RefreshError.Code);
        }

        [Fact]
        public async Task A_304_under_a_new_etag_keeps_the_new_etag()
        {
            var http = new FakeHttp(
                Page("{\"uuid\":\"a\"}", null, ("ETag", "\"v1\"")),
                NotModified(("ETag", "W/\"v1\"")),
                NotModified());
            var reader = Reader(http);
            await reader.ListAsync("harvest");
            await reader.ListAsync("harvest");
            await reader.ListAsync("harvest");
            Assert.Equal("W/\"v1\"", http.Requests[2].Headers["If-None-Match"]);
        }

        [Fact]
        public async Task Typed_lists_carry_the_cache_information()
        {
            var http = new FakeHttp(Page("{\"uuid\":\"a\",\"name\":\"A\"}", null, ("ETag", "\"v1\"")), NotModified());
            var reader = Reader(http);
            await reader.ListAsync<Named>("resources", ContentQuery.Where("kind", "ore"));
            var r = await reader.ListAsync<Named>("resources", ContentQuery.Where("kind", "ore"));
            Assert.Equal("A", r.Value.Single().Name);
            Assert.True(r.FromCache);
        }

        [Fact]
        public async Task Without_a_disk_cache_every_read_goes_to_the_server()
        {
            var http = new FakeHttp(Page("{\"uuid\":\"a\"}", null, ("ETag", "\"v1\"")), Page("{\"uuid\":\"a\"}", null, ("ETag", "\"v1\"")));
            var reader = new ContentReader(FakeHttp.Client(http), Api);
            await reader.ListAsync("x");
            await reader.ListAsync("x");
            Assert.False(http.Requests[1].Headers.ContainsKey("If-None-Match"));
            Assert.False(reader.TryGetCached("x", out _));
        }

        [Fact]
        public void The_304_of_a_conditional_request_is_a_success_and_any_other_304_is_not()
        {
            var http = new FakeHttp((req, i) => FakeHttp.Json(304, null));
            var api = FakeHttp.Client(http, retry: RetryPolicy.None);
            var conditional = api.SendAsync(HttpRequest.Get(Api + "/x").WithHeader("If-None-Match", "\"a\"")).Result;
            Assert.True(conditional.Ok);
            Assert.Equal(304, conditional.Status);
            Assert.False(api.SendAsync(HttpRequest.Get(Api + "/x")).Result.Ok);
        }

        [Fact]
        public void Etags_unquote_and_versions_quote()
        {
            Assert.Equal("v7", JsonCache.UnquoteETag("W/\"v7\""));
            Assert.Equal("v7", JsonCache.UnquoteETag("\"v7\""));
            Assert.Null(JsonCache.UnquoteETag(null));
            Assert.Equal("\"v7\"", JsonCache.QuoteETag("v7"));
            Assert.Null(JsonCache.QuoteETag("a\"b"));
        }

        private sealed class Named
        {
            public string Name { get; set; }
        }
    }
}
