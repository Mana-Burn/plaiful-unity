using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class FirebaseRestAuthTests
    {
        private const string Key = "AIza-test-key";
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);
        private static readonly FirebaseWebConfig Fb = new FirebaseWebConfig { projectId = "game-fb", webApiKey = Key, authDomain = "game-fb.firebaseapp.com" };

        public FirebaseRestAuthTests()
        {
            SynchronizationContext.SetSynchronizationContext(null);
        }

        private static string SignUpReply(string uid, string idToken, string refresh = "R1")
        {
            return new JObject { ["kind"] = "identitytoolkit#SignupNewUserResponse", ["idToken"] = idToken, ["refreshToken"] = refresh, ["expiresIn"] = "3600", ["localId"] = uid }.ToString();
        }

        private static string RefreshReply(string uid, string idToken, string refresh)
        {
            return new JObject { ["id_token"] = idToken, ["refresh_token"] = refresh, ["expires_in"] = "3600", ["user_id"] = uid, ["token_type"] = "Bearer" }.ToString();
        }

        private static string Saved(string uid, string refresh, bool anonymous = true)
        {
            return new JObject { ["v"] = 1, ["uid"] = uid, ["refresh_token"] = refresh, ["anonymous"] = anonymous }.ToString();
        }

        private static FirebaseRestAuth Auth(IHttp http, FakeClock clock, ISessionStore store = null, FirebaseAuthApiOptions api = null)
        {
            return new FirebaseRestAuth(Fb, http, store ?? new MemorySessionStore(), new FirebaseRestAuthOptions { Clock = () => clock.Now, Api = api });
        }

        private static JObject Body(HttpRequest r)
        {
            return JObject.Parse(Encoding.UTF8.GetString(r.Body));
        }

        [Fact]
        public async Task Anonymous_sign_in_posts_signUp_and_keeps_the_session_on_the_device()
        {
            var clock = new FakeClock(T0);
            var store = new MemorySessionStore();
            var http = new FakeHttp(FakeHttp.Json(200, SignUpReply("uid-a", TestJwt.Make("uid-a", T0.AddHours(1)))));
            var auth = Auth(http, clock, store);
            var events = new List<string>();
            auth.SignedIn += u => events.Add("in:" + u.Uid);
            auth.UserChanged += u => events.Add("changed:" + u?.Uid);

            var r = await auth.SignInAnonymouslyAsync();

            Assert.True(r.Ok, r.ToString());
            Assert.Equal("uid-a", auth.Uid);
            Assert.True(auth.IsAnonymous);
            var req = http.Requests[0];
            Assert.Equal("POST", req.Method);
            Assert.Equal("https://identitytoolkit.googleapis.com/v1/accounts:signUp?key=" + Key, req.Url);
            Assert.True((bool)Body(req)["returnSecureToken"]);
            Assert.False(req.Headers.ContainsKey("Referer"));
            var saved = JObject.Parse(store.Values["plaiful.auth.game-fb"]);
            Assert.Equal("uid-a", (string)saved["uid"]);
            Assert.Equal("R1", (string)saved["refresh_token"]);
            Assert.Equal(new[] { "in:uid-a", "changed:uid-a" }, events);
        }

        [Fact]
        public async Task A_second_anonymous_sign_in_keeps_the_same_player()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp(FakeHttp.Json(200, SignUpReply("uid-a", TestJwt.Make("uid-a", T0.AddHours(1)))));
            var auth = Auth(http, clock);
            await auth.SignInAnonymouslyAsync();
            var again = await auth.SignInAnonymouslyAsync();
            Assert.Equal("uid-a", again.Value.Uid);
            Assert.Single(http.Requests);
        }

        [Fact]
        public async Task The_token_is_reused_until_five_minutes_before_expiry_then_refreshed()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp((req, i) => i == 0
                ? FakeHttp.Json(200, SignUpReply("uid-a", TestJwt.Make("uid-a", T0.AddHours(1)), "R1"))
                : FakeHttp.Json(200, RefreshReply("uid-a", "fresh-" + i, "R2")));
            var auth = Auth(http, clock);
            await auth.SignInAnonymouslyAsync();
            var first = await auth.GetTokenAsync(false);

            clock.Advance(TimeSpan.FromMinutes(54)); // 6 minutes left
            Assert.Equal(first, await auth.GetTokenAsync(false));
            Assert.Single(http.Requests);

            clock.Advance(TimeSpan.FromMinutes(2)); // 4 minutes left: inside the margin
            Assert.Equal("fresh-1", await auth.GetTokenAsync(false));
            var refresh = http.Requests[1];
            Assert.Equal("https://securetoken.googleapis.com/v1/token?key=" + Key, refresh.Url);
            Assert.Equal("application/x-www-form-urlencoded", refresh.Headers["Content-Type"]);
            Assert.Equal("grant_type=refresh_token&refresh_token=R1", Encoding.UTF8.GetString(refresh.Body));
        }

        [Fact]
        public void Token_timing_refreshes_inside_the_margin_and_when_unknown()
        {
            var exp = T0.AddHours(1);
            Assert.False(TokenTiming.NeedsRefresh(T0, exp, TokenTiming.DefaultMargin));
            Assert.False(TokenTiming.NeedsRefresh(exp.AddMinutes(-5).AddSeconds(-1), exp, TokenTiming.DefaultMargin));
            Assert.True(TokenTiming.NeedsRefresh(exp.AddMinutes(-5), exp, TokenTiming.DefaultMargin));
            Assert.True(TokenTiming.NeedsRefresh(T0, null, TokenTiming.DefaultMargin));
            Assert.True(TokenTiming.IsUsable(exp.AddMinutes(-1), exp));
            Assert.False(TokenTiming.IsUsable(exp, exp));
        }

        [Fact]
        public async Task Concurrent_forced_refreshes_share_one_request()
        {
            var clock = new FakeClock(T0);
            var store = new MemorySessionStore();
            await store.SaveAsync("plaiful.auth.game-fb", Saved("uid-a", "R1"));
            var http = new GatedHttp();
            var auth = Auth(http, clock, store);
            var restore = auth.RestoreAsync();
            http.Release(FakeHttp.Json(200, RefreshReply("uid-a", "t1", "R2")));
            await restore;

            var a = auth.GetTokenAsync(true);
            var b = auth.GetTokenAsync(true);
            Assert.Equal(2, http.Requests.Count); // the restore's refresh, then one shared refresh
            http.Release(FakeHttp.Json(200, RefreshReply("uid-a", "t2", "R3")));
            Assert.Equal("t2", await a);
            Assert.Equal("t2", await b);
        }

        [Fact]
        public async Task Restore_refreshes_the_saved_player_and_never_signs_up()
        {
            var clock = new FakeClock(T0);
            var store = new MemorySessionStore();
            await store.SaveAsync("plaiful.auth.game-fb", Saved("uid-a", "R1"));
            var http = new FakeHttp(FakeHttp.Json(200, RefreshReply("uid-a", TestJwt.Make("uid-a", T0.AddHours(1)), "R2")));
            var auth = Auth(http, clock, store);
            string signedIn = null;
            auth.SignedIn += u => signedIn = u.Uid;

            var r = await PlaifulAuthStartup.RestoreOrSignInAnonymouslyAsync(auth, true);

            Assert.True(r.Ok, r.ToString());
            Assert.Equal("uid-a", r.Value.Uid);
            Assert.Equal("uid-a", signedIn);
            Assert.Single(http.Requests);
            Assert.Contains("securetoken", http.Requests[0].Url);
            Assert.Equal("R2", (string)JObject.Parse(store.Values["plaiful.auth.game-fb"])["refresh_token"]);
        }

        [Fact]
        public async Task Offline_at_launch_keeps_the_saved_player_and_makes_no_new_account()
        {
            var clock = new FakeClock(T0);
            var store = new MemorySessionStore();
            await store.SaveAsync("plaiful.auth.game-fb", Saved("uid-a", "R1"));
            var http = new FakeHttp((req, i) => HttpResponse.Failed("offline"));
            var auth = Auth(http, clock, store);

            var r = await PlaifulAuthStartup.RestoreOrSignInAnonymouslyAsync(auth, true);

            Assert.False(r.Ok);
            Assert.Equal(PlaifulErrorCode.Network, r.Error.Code);
            Assert.True(auth.IsSignedIn);
            Assert.Equal("uid-a", auth.Uid);
            Assert.DoesNotContain(http.Requests, q => q.Url.Contains("accounts:signUp"));
            var e = await Assert.ThrowsAsync<PlaifulTokenException>(() => auth.GetTokenAsync(false));
            Assert.Equal(PlaifulErrorCode.Network, e.Error.Code);
        }

        [Fact]
        public async Task With_no_saved_player_the_start_signs_up_an_anonymous_one()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp(FakeHttp.Json(200, SignUpReply("uid-new", TestJwt.Make("uid-new", T0.AddHours(1)))));
            var auth = Auth(http, clock);
            var r = await PlaifulAuthStartup.RestoreOrSignInAnonymouslyAsync(auth, true);
            Assert.True(r.Ok);
            Assert.Equal("uid-new", auth.Uid);

            var none = Auth(new FakeHttp(), clock);
            var restoreOnly = await PlaifulAuthStartup.RestoreOrSignInAnonymouslyAsync(none, false);
            Assert.Equal(PlaifulErrorCode.NotFound, restoreOnly.Error.Code);
        }

        [Fact]
        public async Task A_revoked_refresh_token_signs_the_player_out_and_forgets_them()
        {
            var clock = new FakeClock(T0);
            var store = new MemorySessionStore();
            await store.SaveAsync("plaiful.auth.game-fb", Saved("uid-a", "R1"));
            var http = new FakeHttp(FakeHttp.Json(400, "{\"error\":{\"code\":400,\"message\":\"TOKEN_EXPIRED\",\"status\":\"INVALID_ARGUMENT\"}}"));
            var auth = Auth(http, clock, store);
            var changed = new List<string>();
            auth.UserChanged += u => changed.Add(u?.Uid ?? "null");

            var r = await auth.RestoreAsync();

            Assert.Equal(PlaifulErrorCode.Unauthorized, r.Error.Code);
            Assert.Equal("TOKEN_EXPIRED", r.Error.ServerCode);
            Assert.False(auth.IsSignedIn);
            Assert.Empty(store.Values);
            Assert.Equal(new[] { "null" }, changed);
            Assert.Null(await auth.GetTokenAsync(false));
        }

        [Fact]
        public async Task A_transient_refresh_failure_still_sends_a_token_that_has_not_expired()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp((req, i) => i == 0
                ? FakeHttp.Json(200, SignUpReply("uid-a", "tok-1"))
                : HttpResponse.Failed("offline"));
            var auth = Auth(http, clock);
            await auth.SignInAnonymouslyAsync(); // "tok-1" isn't a JWT: expiry comes from expiresIn (1 h)
            clock.Advance(TimeSpan.FromMinutes(57));
            Assert.Equal("tok-1", await auth.GetTokenAsync(false));
            clock.Advance(TimeSpan.FromMinutes(5));
            await Assert.ThrowsAsync<PlaifulTokenException>(() => auth.GetTokenAsync(false));
        }

        [Fact]
        public async Task An_offline_token_failure_reaches_the_caller_as_a_network_error()
        {
            var clock = new FakeClock(T0);
            var store = new MemorySessionStore();
            await store.SaveAsync("plaiful.auth.game-fb", Saved("uid-a", "R1"));
            var http = new FakeHttp((req, i) => HttpResponse.Failed("offline"));
            var auth = Auth(http, clock, store);
            await auth.RestoreAsync();
            var api = FakeHttp.Client(new FakeHttp(), auth, RetryPolicy.None);
            var r = await api.GetJsonAsync("https://gw.example.com/game/player-profile");
            Assert.Equal(PlaifulErrorCode.Network, r.Error.Code);
        }

        [Fact]
        public async Task Linking_Google_sends_the_players_token_and_keeps_the_uid()
        {
            var clock = new FakeClock(T0);
            var store = new MemorySessionStore();
            var firebaseToken = TestJwt.Make("uid-a", T0.AddHours(1));
            var linked = TestJwt.Make("uid-a", T0.AddHours(1), "google.com", "p@example.com", "google.com", "email");
            var http = new FakeHttp((req, i) => i == 0
                ? FakeHttp.Json(200, SignUpReply("uid-a", firebaseToken))
                : FakeHttp.Json(200, new JObject
                {
                    ["federatedId"] = "https://accounts.google.com/123", ["providerId"] = "google.com", ["localId"] = "uid-a", ["email"] = "p@example.com",
                    ["emailVerified"] = true, ["idToken"] = linked, ["refreshToken"] = "R-linked", ["expiresIn"] = "3600", ["displayName"] = "Pat",
                }.ToString()));
            var auth = Auth(http, clock, store);
            await auth.SignInAnonymouslyAsync();
            PlaifulUser changed = null;
            auth.UserChanged += u => changed = u;

            var r = await auth.LinkAsync(IdpCredential.Google("google-id-token"));

            Assert.True(r.Ok, r.ToString());
            var req = http.Requests[1];
            Assert.Equal("https://identitytoolkit.googleapis.com/v1/accounts:signInWithIdp?key=" + Key, req.Url);
            var body = Body(req);
            Assert.Equal("id_token=google-id-token&providerId=google.com", (string)body["postBody"]);
            Assert.Equal(firebaseToken, (string)body["idToken"]);
            Assert.Equal("http://localhost", (string)body["requestUri"]);
            Assert.True((bool)body["returnSecureToken"]);
            Assert.True((bool)body["returnIdpCredential"]);
            Assert.Equal("uid-a", r.Value.Uid);
            Assert.False(r.Value.IsAnonymous);
            Assert.Equal("p@example.com", r.Value.Email);
            Assert.Contains("google.com", r.Value.Providers);
            Assert.Same(r.Value, changed);
            var saved = JObject.Parse(store.Values["plaiful.auth.game-fb"]);
            Assert.False((bool)saved["anonymous"]);
            Assert.Equal("R-linked", (string)saved["refresh_token"]);
        }

        [Fact]
        public void Apple_and_generic_credentials_build_the_idp_post_body()
        {
            Assert.Equal("id_token=apple.jwt&providerId=apple.com&nonce=raw%20nonce", IdpCredential.Apple("apple.jwt", "raw nonce").ToPostBody());
            Assert.Equal("access_token=at&providerId=github.com", new IdpCredential("github.com", null, "at").ToPostBody());
            var signIn = FirebaseAuthApi.BuildSignInWithIdpBody(IdpCredential.Google("g", "a"), null);
            Assert.Null(signIn["idToken"]);
            Assert.Equal("id_token=g&access_token=a&providerId=google.com", (string)signIn["postBody"]);
            Assert.Throws<ArgumentException>(() => new IdpCredential("google.com", null));
        }

        [Fact]
        public async Task A_credential_that_belongs_to_another_player_is_a_conflict_and_changes_nothing()
        {
            foreach (var reply in new[]
                     {
                         FakeHttp.Json(200, "{\"errorMessage\":\"FEDERATED_USER_ID_ALREADY_LINKED\",\"localId\":\"uid-other\"}"),
                         FakeHttp.Json(400, "{\"error\":{\"code\":400,\"message\":\"FEDERATED_USER_ID_ALREADY_LINKED\"}}"),
                     })
            {
                var clock = new FakeClock(T0);
                var http = new FakeHttp((req, i) => i == 0 ? FakeHttp.Json(200, SignUpReply("uid-a", TestJwt.Make("uid-a", T0.AddHours(1)))) : reply);
                var auth = Auth(http, clock);
                await auth.SignInAnonymouslyAsync();
                var r = await auth.LinkAsync(IdpCredential.Google("g"));
                Assert.Equal(PlaifulErrorCode.Conflict, r.Error.Code);
                Assert.Equal(FirebaseAuthErrors.CredentialInUse, r.Error.ServerCode);
                Assert.True(auth.IsAnonymous);
                Assert.Equal("uid-a", auth.Uid);
            }
        }

        [Fact]
        public async Task A_link_that_comes_back_for_another_uid_is_refused()
        {
            var clock = new FakeClock(T0);
            var http = new FakeHttp((req, i) => i == 0
                ? FakeHttp.Json(200, SignUpReply("uid-a", TestJwt.Make("uid-a", T0.AddHours(1))))
                : FakeHttp.Json(200, SignUpReply("uid-b", TestJwt.Make("uid-b", T0.AddHours(1), "google.com"))));
            var auth = Auth(http, clock);
            await auth.SignInAnonymouslyAsync();
            var r = await auth.LinkAsync(IdpCredential.Google("g"));
            Assert.Equal("link_changed_uid", r.Error.ServerCode);
            Assert.Equal("uid-a", auth.Uid);
        }

        [Fact]
        public async Task Linking_with_nobody_signed_in_is_unauthorized()
        {
            var auth = Auth(new FakeHttp(), new FakeClock(T0));
            var r = await auth.LinkAsync(IdpCredential.Google("g"));
            Assert.Equal(PlaifulErrorCode.Unauthorized, r.Error.Code);
        }

        [Fact]
        public async Task Anonymous_sign_in_turned_off_is_not_configured_with_the_console_step()
        {
            foreach (var code in new[] { "ADMIN_ONLY_OPERATION", "OPERATION_NOT_ALLOWED" })
            {
                var http = new FakeHttp(FakeHttp.Json(400, "{\"error\":{\"code\":400,\"message\":\"" + code + "\"}}"));
                var r = await Auth(http, new FakeClock(T0)).SignInAnonymouslyAsync();
                Assert.Equal(PlaifulErrorCode.NotConfigured, r.Error.Code);
                Assert.True(FirebaseAuthErrors.IsMethodDisabled(r.Error));
                Assert.Contains("Sign-in method", r.Error.Message);
            }
        }

        [Fact]
        public void Firebase_errors_map_to_plaiful_codes()
        {
            Assert.Equal(PlaifulErrorCode.Throttled, FirebaseAuthApi.FromFirebaseMessage(400, "TOO_MANY_ATTEMPTS_TRY_LATER : Too many").Code);
            var referer = FirebaseAuthApi.FromFirebaseMessage(403, "Requests from referer <empty> are blocked.");
            Assert.Equal(PlaifulErrorCode.Forbidden, referer.Code);
            Assert.Equal("referer_blocked", referer.ServerCode);
            var weak = FirebaseAuthApi.FromFirebaseMessage(400, "WEAK_PASSWORD : Password should be at least 6 characters");
            Assert.Equal("WEAK_PASSWORD", weak.ServerCode);
            Assert.Equal(PlaifulErrorCode.BadRequest, weak.Code);
            Assert.Equal(PlaifulErrorCode.Unauthorized, FirebaseAuthApi.FromFirebaseMessage(400, "INVALID_REFRESH_TOKEN").Code);
        }

        [Fact]
        public async Task A_referer_is_sent_only_when_configured()
        {
            var http = new FakeHttp(FakeHttp.Json(200, SignUpReply("uid-a", "t")));
            await Auth(http, new FakeClock(T0), api: new FirebaseAuthApiOptions { Referer = "https://game-fb.firebaseapp.com/" }).SignInAnonymouslyAsync();
            Assert.Equal("https://game-fb.firebaseapp.com/", http.Requests[0].Headers["Referer"]);
        }

        [Fact]
        public async Task Sign_out_forgets_the_player()
        {
            var store = new MemorySessionStore();
            var auth = Auth(new FakeHttp(FakeHttp.Json(200, SignUpReply("uid-a", "t"))), new FakeClock(T0), store);
            await auth.SignInAnonymouslyAsync();
            PlaifulUser changed = new PlaifulUser("x", true);
            auth.UserChanged += u => changed = u;
            await auth.SignOutAsync();
            Assert.False(auth.IsSignedIn);
            Assert.Null(changed);
            Assert.Empty(store.Values);
            Assert.Null(await auth.GetTokenAsync(false));
        }

        [Fact]
        public async Task A_corrupt_saved_session_is_no_player()
        {
            var store = new MemorySessionStore();
            await store.SaveAsync("plaiful.auth.game-fb", "{not json");
            var r = await Auth(new FakeHttp(), new FakeClock(T0), store).RestoreAsync();
            Assert.Equal(PlaifulErrorCode.NotFound, r.Error.Code);
        }
    }

    public class IdTokenAndGoogleOAuthTests
    {
        private static readonly DateTimeOffset T0 = new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

        [Fact]
        public void Reads_an_anonymous_and_a_linked_token()
        {
            var anon = IdTokenClaims.Parse(TestJwt.Make("uid-a", T0));
            Assert.Equal("uid-a", anon.Subject);
            Assert.Equal(T0, anon.ExpiresAt);
            Assert.True(anon.IsAnonymous);
            var google = IdTokenClaims.Parse(TestJwt.Make("uid-a", T0, "google.com", "p@example.com", "google.com", "email"));
            Assert.False(google.IsAnonymous);
            Assert.Equal("p@example.com", google.Email);
            Assert.True(google.EmailVerified);
            Assert.Contains("google.com", google.Identities);
            Assert.Null(IdTokenClaims.Parse("not.a.jwt"));
            Assert.Null(IdTokenClaims.Parse("only-one-part"));
        }

        [Fact]
        public void Pkce_matches_rfc_7636()
        {
            Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", GoogleOAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
            var v = GoogleOAuth.NewVerifier();
            Assert.Equal(43, v.Length);
            Assert.NotEqual(v, GoogleOAuth.NewVerifier());
        }

        [Fact]
        public void Builds_the_consent_url_and_the_code_exchange()
        {
            var url = GoogleOAuth.AuthorizationUrl("cid.apps.googleusercontent.com", "http://127.0.0.1:5000/", "chal", "st8");
            Assert.StartsWith(GoogleOAuth.AuthorizationEndpoint + "?client_id=cid.apps.googleusercontent.com&redirect_uri=http%3A%2F%2F127.0.0.1%3A5000%2F&response_type=code", url);
            Assert.Contains("code_challenge=chal&code_challenge_method=S256&state=st8", url);
            Assert.Contains("scope=openid%20email%20profile", url);
            var form = GoogleOAuth.TokenRequestBody("c/1", "cid", "sec", "http://127.0.0.1:5000/", "ver");
            Assert.Equal("code=c%2F1&client_id=cid&client_secret=sec&redirect_uri=http%3A%2F%2F127.0.0.1%3A5000%2F&grant_type=authorization_code&code_verifier=ver", form);
            Assert.DoesNotContain("client_secret", GoogleOAuth.TokenRequestBody("c", "cid", null, "r", "v"));
        }

        [Fact]
        public void Reads_the_redirect_and_refuses_a_wrong_state()
        {
            Assert.Equal("4/abc", GoogleOAuth.ReadRedirect("?state=s1&code=4%2Fabc&scope=email", "s1").Value);
            Assert.Equal("state_mismatch", GoogleOAuth.ReadRedirect("?state=other&code=x", "s1").Error.ServerCode);
            Assert.Equal(PlaifulErrorCode.Cancelled, GoogleOAuth.ReadRedirect("?error=access_denied&state=s1", "s1").Error.Code);
        }

        [Fact]
        public void Reads_the_token_reply()
        {
            var ok = GoogleOAuth.ReadTokenResponse(FakeHttp.Json(200, "{\"id_token\":\"gid\",\"access_token\":\"gat\"}"));
            Assert.Equal("gid", ok.Value.IdToken);
            Assert.Equal("google.com", ok.Value.ProviderId);
            var bad = GoogleOAuth.ReadTokenResponse(FakeHttp.Json(401, "{\"error\":\"invalid_client\",\"error_description\":\"Unauthorized\"}"));
            Assert.Equal("invalid_client", bad.Error.ServerCode);
            Assert.Contains("client id and secret", bad.Error.Message);
        }
    }
}
