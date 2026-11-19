using System;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class ResultAndErrorTests
    {
        [Theory]
        [InlineData(0, PlaifulErrorCode.Network)]
        [InlineData(400, PlaifulErrorCode.BadRequest)]
        [InlineData(401, PlaifulErrorCode.Unauthorized)]
        [InlineData(403, PlaifulErrorCode.Forbidden)]
        [InlineData(404, PlaifulErrorCode.NotFound)]
        [InlineData(408, PlaifulErrorCode.Timeout)]
        [InlineData(409, PlaifulErrorCode.Conflict)]
        [InlineData(422, PlaifulErrorCode.BadRequest)]
        [InlineData(429, PlaifulErrorCode.Throttled)]
        [InlineData(500, PlaifulErrorCode.Server)]
        [InlineData(503, PlaifulErrorCode.Server)]
        [InlineData(302, PlaifulErrorCode.InvalidResponse)]
        public void Maps_each_status_to_its_code(int status, string code)
        {
            var e = PlaifulError.FromStatus(status);
            Assert.Equal(code, e.Code);
            Assert.Equal(status, e.Status);
        }

        [Fact]
        public void Forbidden_with_not_approved_is_the_access_screen_case()
        {
            Assert.True(PlaifulError.FromStatus(403, "not_approved").IsNotApproved);
            Assert.False(PlaifulError.FromStatus(403, "wrong_firebase_project").IsNotApproved);
            Assert.False(PlaifulError.FromStatus(401, "not_approved").IsNotApproved);
        }

        [Fact]
        public void Transient_errors_are_network_timeout_throttled_and_server()
        {
            Assert.True(PlaifulError.Network("x").IsTransient);
            Assert.True(PlaifulError.Timeout().IsTransient);
            Assert.True(PlaifulError.FromStatus(429).IsTransient);
            Assert.True(PlaifulError.FromStatus(502).IsTransient);
            Assert.False(PlaifulError.FromStatus(404).IsTransient);
            Assert.False(PlaifulError.NotConfigured("x").IsTransient);
        }

        [Fact]
        public void Result_carries_value_or_error_and_status()
        {
            var ok = PlaifulResult.Success(41, 200);
            Assert.True(ok.Ok);
            Assert.Null(ok.Error);
            Assert.Equal(42, ok.Map(v => v + 1).Value);

            var failed = PlaifulResult.Failure<int>(PlaifulError.FromStatus(409, "profile_version_conflict"));
            Assert.False(failed.Ok);
            Assert.Equal(409, failed.Status);
            Assert.Equal(PlaifulErrorCode.Conflict, failed.Map(v => v.ToString()).Error.Code);
            Assert.Equal(7, failed.ValueOr(7));
            Assert.Throws<InvalidOperationException>(() => ok.AsFailure<string>());
            Assert.Throws<ArgumentNullException>(() => PlaifulResult.Failure<int>(null));
        }
    }
}
