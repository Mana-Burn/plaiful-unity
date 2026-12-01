using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace PlaifulSdk.Tests
{
    /// <summary>
    /// The contract version (ENGINE_SDK_PLAN.md §4, game-client-integration.md "Contract version"): the server's answer
    /// is compared with the SDK's, and the developer is warned once when the SDK should be updated.
    /// </summary>
    public class ContractVersionTests
    {
        [Theory]
        [InlineData("0.1", null, ContractStatus.Current)]
        [InlineData("0.2", null, ContractStatus.ServerNewer)]
        [InlineData("1.0", null, ContractStatus.MajorAhead)]
        [InlineData("1.3", "0.1", ContractStatus.Deprecated)]
        [InlineData("0.1", "0.0, 0.1", ContractStatus.Deprecated)]
        [InlineData("0.0", null, ContractStatus.ServerOlder)]
        [InlineData(null, null, ContractStatus.Unknown)]
        [InlineData("v1", null, ContractStatus.Unknown)]
        [InlineData("1.0.2", null, ContractStatus.Unknown)]
        public void The_servers_version_compares_with_the_sdks(string server, string deprecated, ContractStatus expected)
        {
            var c = ContractVersion.Check(server, deprecated, "0.1");
            Assert.Equal(expected, c.Status);
            Assert.Equal(expected == ContractStatus.MajorAhead || expected == ContractStatus.Deprecated, c.NeedsUpdate);
            Assert.Equal(c.NeedsUpdate, c.Message != null);
        }

        [Fact]
        public void A_major_ahead_or_a_deprecated_version_warns_once_each_and_a_newer_minor_not_at_all()
        {
            var warnings = new List<string>();
            var watch = new ContractWatch(warnings.Add, "0.1");
            Assert.Null(watch.Observe(null, null));
            Assert.Null(watch.Last);
            Assert.Equal(ContractStatus.ServerNewer, watch.Observe("0.4").Status);
            Assert.Empty(warnings);
            watch.Observe("1.0");
            watch.Observe("1.0");
            watch.Observe("1.1");
            Assert.Single(warnings);
            Assert.Contains("newer major", warnings[0]);
            Assert.Contains(ContractVersion.SdkVersion, warnings[0]);
            Assert.Equal(ContractStatus.Deprecated, watch.Observe("1.1", "0.1").Status);
            watch.Observe("1.2", "0.1");
            Assert.Equal(2, warnings.Count);
            Assert.Contains("deprecated", warnings[1]);
            Assert.Equal(2, watch.Warnings);
            Assert.Equal("1.2", watch.Last.Server);
            Assert.Equal(new[] { "0.1" }, watch.Last.DeprecatedVersions);
        }

        [Fact]
        public void A_broken_logger_never_breaks_a_call()
        {
            var watch = new ContractWatch(_ => throw new System.InvalidOperationException("boom"), "0.1");
            ContractCheck seen = null;
            watch.Warned += c => seen = c;
            Assert.Equal(ContractStatus.MajorAhead, watch.Observe("2.0").Status);
            Assert.NotNull(seen);
        }

        [Fact]
        public async Task Every_answer_goes_to_the_clients_watch_errors_included_and_the_header_is_sent()
        {
            var warnings = new List<string>();
            var watch = new ContractWatch(warnings.Add);
            var http = new FakeHttp(
                FakeHttp.Json(200, "{}", (ContractVersion.HeaderName, "0.1")),
                FakeHttp.Json(404, "{\"error\":\"not_found\"}", ("x-plaiful-contract", "1.0")),
                HttpResponse.Failed("offline"));
            var api = new ApiClient(http, new StaticTokenProvider("tok", "uid-1"), new ApiClientOptions { Contract = watch, Retry = RetryPolicy.None });
            Assert.Same(watch, api.Contract);
            Assert.True((await api.GetJsonAsync("https://api.example.com/game/npc")).Ok);
            Assert.Equal(ContractStatus.Current, watch.Last.Status);
            Assert.Equal(ContractVersion.Current, http.Requests[0].Headers[ContractVersion.HeaderName]);
            Assert.False((await api.GetJsonAsync("https://api.example.com/game/npc/x")).Ok);
            Assert.Equal(ContractStatus.MajorAhead, watch.Last.Status);
            Assert.Single(warnings);
            Assert.False((await api.GetJsonAsync("https://api.example.com/game/npc")).Ok);
            Assert.Equal("1.0", watch.Last.Server); // a failed transport says nothing
        }
    }
}
