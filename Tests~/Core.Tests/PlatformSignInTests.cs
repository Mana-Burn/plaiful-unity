using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    /// <summary>
    /// Apple and Play Games sign-in through Plaiful, for every game (PLAI-246): the platform's token goes to the product's
    /// gateway, which answers a Firebase custom token; the SDK signs in with it. A play-first player keeps their uid.
    /// </summary>
    public class PlatformSignInTests
    {
        private const string Api = "https://abc.execute-api.us-west-1.amazonaws.com";
        private const string Key = "AIza-test-key";
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);
        private static readonly FirebaseWebConfig Fb = new FirebaseWebConfig { projectId = "game-fb", webApiKey = Key, authDomain = "game-fb.firebaseapp.com" };

        public PlatformSignInTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        private static JObject Body(HttpRequest r)
        {
            return JObject.Parse(Encoding.UTF8.GetString(r.Body));
        }

        private static string Answer(string uid, string token = "custom-token-1", string provider = "apple.com", string previous = null, bool newUser = false, bool linked = true)
        {
            var o = new JObject { ["success"] = true, ["product"] = "siege", ["provider"] = provider, ["uid"] = uid, ["custom_token"] = token, ["new_user"] = newUser, ["linked"] = linked };
            if (previous != null) o["previous_uid"] = previous;
            return o.ToString();
        }

        [Fact]
        public async Task Apple_posts_the_identity_token_and_raw_nonce_with_the_players_token()
        {
            var http = new FakeHttp(FakeHttp.Json(200, Answer("uid-anon")));
            var client = new PlatformSignInClient(FakeHttp.Client(http, new StaticTokenProvider("anon-id-token", "uid-anon")), Api + "/");

            var r = await client.ExchangeAppleAsync("apple.jwt", "raw-nonce");

            Assert.True(r.Ok, r.ToString());
            Assert.Equal("uid-anon", r.Value.Uid);
            Assert.Equal("custom-token-1", r.Value.CustomToken);
            Assert.True(r.Value.Linked);
            Assert.Null(r.Value.PreviousUid);
            var req = http.Requests[0];
            Assert.Equal("POST", req.Method);
            Assert.Equal(Api + "/game/auth/apple", req.Url);
            Assert.Equal("Bearer anon-id-token", req.Headers["Authorization"]);
            Assert.Equal("apple.jwt", (string)Body(req)["identity_token"]);
            Assert.Equal("raw-nonce", (string)Body(req)["nonce"]);
        }

        [Fact]
        public async Task Play_Games_posts_the_server_auth_code_and_is_never_retried()
        {
            var http = new FakeHttp(FakeHttp.Json(503, "{\"success\":false,\"code\":\"sign_in_not_configured\",\"error\":\"siege can't take Apple or Play Games sign-in yet\"}"));
            var client = new PlatformSignInClient(FakeHttp.Client(http, new StaticTokenProvider(null)), Api);

            var r = await client.ExchangePlayGamesAsync("play-code");

            Assert.False(r.Ok);
            Assert.Equal("sign_in_not_configured", r.Error.ServerCode);
            Assert.Equal(503, r.Error.Status);
            Assert.Single(http.Requests);
            Assert.Equal(Api + "/game/auth/play-games", http.Requests[0].Url);
            Assert.False(http.Requests[0].Headers.ContainsKey("Authorization"), "nobody signed in: no token");
            Assert.Equal("play-code", (string)Body(http.Requests[0])["server_auth_code"]);
        }

        [Fact]
        public async Task An_answer_without_a_custom_token_is_an_invalid_response()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"success\":true,\"uid\":\"u\"}"));
            var r = await new PlatformSignInClient(FakeHttp.Client(http), Api).ExchangeAppleAsync("t", null);
            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.InvalidResponse, r.Error.Code);
            Assert.Null(Body(http.Requests[0])["nonce"]);
        }

        [Fact]
        public async Task No_gateway_in_the_config_is_not_configured()
        {
            var r = await new PlatformSignInClient(FakeHttp.Client(new FakeHttp()), null).ExchangePlayGamesAsync("c");
            Assert.Equal(PlaifulErrorCode.NotConfigured, r.Error.Code);
        }

        [Fact]
        public async Task The_REST_provider_signs_in_with_the_custom_token_and_keeps_the_anonymous_uid()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp((req, i) =>
            {
                if (req.Url.Contains("accounts:signUp")) return FakeHttp.Json(200, new JObject { ["idToken"] = TestJwt.Make("uid-anon", T0.AddHours(1)), ["refreshToken"] = "R1", ["expiresIn"] = "3600", ["localId"] = "uid-anon" }.ToString());
                if (req.Url.Contains("accounts:signInWithCustomToken"))
                {
                    return FakeHttp.Json(200, new JObject { ["idToken"] = TestJwt.Make("uid-anon", T0.AddHours(1), "custom", null, "apple.com"), ["refreshToken"] = "R2", ["expiresIn"] = "3600", ["isNewUser"] = false }.ToString());
                }

                if (req.Url == Api + "/game/auth/apple") return FakeHttp.Json(200, Answer("uid-anon"));
                throw new InvalidOperationException("unexpected " + req.Url);
            });
            var auth = new FirebaseRestAuth(Fb, http, new MemorySessionStore(), new FirebaseRestAuthOptions { Clock = () => clock.Now });
            Assert.True((await auth.SignInAnonymouslyAsync()).Ok);
            var changes = new List<string>();
            auth.UserChanged += u => changes.Add(u?.Uid + (u != null && u.IsAnonymous ? " anon" : string.Empty));
            var client = new PlatformSignInClient(FakeHttp.Client(http, auth), Api);

            var r = await PlatformSignIn.RunAsync(auth, ct => client.ExchangeAppleAsync("apple.jwt", "n", ct), IdpCredential.AppleProviderId);

            Assert.True(r.Ok, r.ToString());
            Assert.Equal("uid-anon", r.Value.Uid);
            Assert.False(r.Value.IsAnonymous);
            Assert.Contains("apple.com", r.Value.Providers);
            Assert.Equal(new[] { "uid-anon" }, changes);
            var platform = http.Requests.Find(q => q.Url == Api + "/game/auth/apple");
            Assert.StartsWith("Bearer ", platform.Headers["Authorization"]);
            var exchange = http.Requests.Find(q => q.Url.Contains("accounts:signInWithCustomToken"));
            Assert.Equal("https://identitytoolkit.googleapis.com/v1/accounts:signInWithCustomToken?key=" + Key, exchange.Url);
            Assert.Equal("custom-token-1", (string)Body(exchange)["token"]);
            Assert.True((bool)Body(exchange)["returnSecureToken"]);
        }

        [Fact]
        public async Task An_identity_that_is_another_players_switches_to_them_and_says_who_was_left()
        {
            var fake = new FakeCustomAuth();
            PlatformSignInResult seen = null;
            var r = await PlatformSignIn.RunAsync(fake, ct => Task.FromResult(PlaifulResult<PlatformSignInResult>.Success(
                new PlatformSignInResult { Uid = "uid-anna", CustomToken = "ct", Provider = "playgames.google.com", PreviousUid = "uid-anon" }, 200)),
                PlatformSignIn.PlayGamesProviderId, x => seen = x);

            Assert.True(r.Ok);
            Assert.Equal("uid-anna", r.Value.Uid);
            Assert.Equal("uid-anon", seen.PreviousUid);
            Assert.Equal(("ct", "playgames.google.com"), fake.Calls[0]);
        }

        [Fact]
        public async Task A_failed_exchange_signs_nobody_in_and_a_uid_mismatch_is_an_error()
        {
            var fake = new FakeCustomAuth();
            var failed = await PlatformSignIn.RunAsync(fake, ct => Task.FromResult(PlaifulResult<PlatformSignInResult>.Failure(PlaifulError.Network("offline"))), "apple.com");
            Assert.False(failed.Ok);
            Assert.Empty(fake.Calls);

            fake.SignsIn = "uid-other";
            var odd = await PlatformSignIn.RunAsync(fake, ct => Task.FromResult(PlaifulResult<PlatformSignInResult>.Success(new PlatformSignInResult { Uid = "uid-anna", CustomToken = "ct" }, 200)), "apple.com");
            Assert.Equal(PlaifulErrorCode.InvalidResponse, odd.Error.Code);
        }

        private sealed class FakeCustomAuth : ICustomTokenAuth
        {
            public List<(string Token, string Provider)> Calls { get; } = new List<(string, string)>();

            public string SignsIn { get; set; }

            public Task<PlaifulResult<PlaifulUser>> SignInWithCustomTokenAsync(string customToken, string providerId, CancellationToken cancellationToken = default)
            {
                Calls.Add((customToken, providerId));
                return Task.FromResult(PlaifulResult<PlaifulUser>.Success(new PlaifulUser(SignsIn ?? "uid-anna", false, null, false, null, new[] { providerId }), 200));
            }
        }
    }
}
