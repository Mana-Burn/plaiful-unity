using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests.Conformance
{
    /// <summary>
    /// Runs every fixture in <c>Tests~/Conformance/v0.1</c> (ENGINE_SDK_PLAN.md phase 1): the client must send exactly
    /// what the fixture says, in order, and end up with what it expects.
    /// </summary>
    public class ConformanceTests
    {
        public ConformanceTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        public static IEnumerable<object[]> Fixtures => Fixture.All().Select(n => new object[] { n });

        [Theory]
        [MemberData(nameof(Fixtures))]
        public async Task Conforms(string name)
        {
            var fixture = Fixture.Load(name);
            Assert.Equal(ContractVersion.Current, (string)fixture.Root["contract"]);
            using (var rig = new Rig(fixture))
            {
                var observed = await Drivers.RunAsync(rig);
                var problems = new List<string>(rig.Server.Problems);
                problems.AddRange(rig.Server.Unused.Select(u => "never sent: " + u));
                problems.AddRange(Match.Subset(fixture.Expect, observed, "expect"));
                Assert.True(problems.Count == 0, name + ":\n  " + string.Join("\n  ", problems) + "\nobserved: " + observed.ToString(Newtonsoft.Json.Formatting.None));
            }
        }

        [Fact]
        public void The_sdk_version_is_the_packages()
        {
            var package = JObject.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(Fixture.Folder, "..", "..", "..", "package.json")));
            Assert.Equal((string)package["version"], ContractVersion.SdkVersion);
        }

        [Fact]
        public void The_suite_has_its_fixtures()
        {
            var names = Fixture.All().ToList();
            Assert.True(names.Count >= 10, "fixtures: " + string.Join(", ", names));
        }

        [Fact]
        public void The_matcher_allows_extra_fields_and_checks_absent_and_any()
        {
            var actual = JObject.Parse("{\"a\":1,\"b\":{\"c\":[1,2]},\"d\":null,\"e\":\"x\"}");
            Assert.Empty(Match.Subset(JObject.Parse("{\"a\":1.0,\"b\":{\"c\":[1,2]},\"d\":\"$absent\",\"z\":\"$absent\",\"e\":\"$any\"}"), actual));
            Assert.NotEmpty(Match.Subset(JObject.Parse("{\"b\":{\"c\":[1]}}"), actual));
            Assert.NotEmpty(Match.Subset(JObject.Parse("{\"e\":\"$absent\"}"), actual));
            Assert.NotEmpty(Match.Subset(JObject.Parse("{\"q\":\"$any\"}"), actual));
        }
    }
}
