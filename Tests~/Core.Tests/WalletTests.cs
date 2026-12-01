using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;

namespace PlaifulSdk.Tests
{
    public class WalletRequestTests
    {
        [Fact]
        public void A_claim_names_the_quest_and_its_bonus_steps_once()
        {
            var r = WalletRequests.Claim(" q-12 ", "run-3", new[] { "n4", "n4", "n7", "" });
            Assert.True(r.Ok, r.ToString());
            Assert.Equal("q-12", (string)r.Value["quest_id"]);
            Assert.Equal("run-3", (string)r.Value["instance_id"]);
            Assert.Equal(new[] { "n4", "n7" }, r.Value["bonus"].ToObject<string[]>());
            Assert.Null(WalletRequests.Claim("q-12").Value["bonus"]);
            // No instance_id given: one is made per claim body, so its retries are one completion (a repeatable quest
            // pays it once, in any window).
            var made = (string)WalletRequests.Claim("q-12").Value["instance_id"];
            Assert.Matches("^c_[A-Za-z0-9_.:-]{1,62}$", made);
            Assert.NotEqual(made, (string)WalletRequests.Claim("q-12").Value["instance_id"]);
            Assert.False(WalletRequests.Claim("").Ok);
            Assert.False(WalletRequests.Claim("q 12").Ok);
            Assert.False(WalletRequests.Claim("q-12", "bad instance!").Ok);
            Assert.Equal(WalletErrors.InvalidRequest, WalletRequests.Claim(null).Error.ServerCode);
        }

        [Fact]
        public void A_spend_has_a_key_per_purchase_and_its_reason_without_the_prefix()
        {
            var a = new WalletSpendRequest("scrap", 30, "shop");
            var b = new WalletSpendRequest("scrap", 30, "shop");
            Assert.NotEqual(a.IdempotencyKey, b.IdempotencyKey);
            Assert.StartsWith("sp_", a.IdempotencyKey);
            Assert.Matches("^[A-Za-z0-9:_.#-]{1,100}$", a.IdempotencyKey);
            var body = WalletRequests.Spend(a).Value;
            Assert.Equal("scrap", (string)body["kind"]);
            Assert.Equal(30, (long)body["amount"]);
            Assert.Equal("shop", (string)body["reason"]);
            Assert.Equal(a.IdempotencyKey, (string)body["idempotency_key"]);
            Assert.Equal("craft.tools", (string)WalletRequests.Spend(new WalletSpendRequest("scrap", 1, "spend.craft.tools", "k1")).Value["reason"]);
            Assert.Null(WalletRequests.Spend(new WalletSpendRequest("scrap", 1, null, "k1")).Value["reason"]);
            Assert.False(WalletRequests.Spend(new WalletSpendRequest("scrap", 0)).Ok);
            Assert.False(WalletRequests.Spend(new WalletSpendRequest("Scrap", 1)).Ok);
            Assert.False(WalletRequests.Spend(new WalletSpendRequest("scrap", 1, "Shop!")).Ok);
            Assert.False(WalletRequests.Spend(new WalletSpendRequest("scrap", 1, null, new string('k', 101))).Ok);
        }

        [Fact]
        public void A_report_is_checked_entry_by_entry_with_the_servers_rules()
        {
            var ok = WalletRequests.Report(new[] { new WalletReportEntry("scrap", 40, "grant.quest", "e1", "q-12"), new WalletReportEntry("ore", -2.5, "spend.shop", "e2") });
            Assert.True(ok.Ok, ok.ToString());
            var entries = (JArray)ok.Value["entries"];
            Assert.Equal(2, entries.Count);
            Assert.Equal("q-12", (string)entries[0]["source_id"]);
            Assert.Equal(-2.5, (double)entries[1]["delta"]);
            Assert.Null(entries[1]["source_id"]);

            Assert.Contains("reason", WalletRequests.Report(new[] { new WalletReportEntry("scrap", 1, "quest") }).Error.Message);
            Assert.Contains("delta", WalletRequests.Report(new[] { new WalletReportEntry("scrap", 0, "grant.quest") }).Error.Message);
            Assert.Contains("idempotency", WalletRequests.Report(new[] { new WalletReportEntry("scrap", 1, "grant.quest", "e1"), new WalletReportEntry("ore", 1, "grant.quest", "e1") }).Error.Message);
            Assert.False(WalletRequests.Report(new WalletReportEntry[0]).Ok);
            Assert.False(WalletRequests.Report(Enumerable.Range(0, 101).Select(i => new WalletReportEntry("scrap", 1, "grant.quest"))).Ok);
        }
    }

    public class WalletRestClientTests
    {
        private static WalletRestClient Client(FakeHttp http)
        {
            return new WalletRestClient(FakeHttp.Client(http), "https://api.example.com/dev/");
        }

        [Fact]
        public async Task Balances_and_kinds_come_from_the_wallet_with_the_players_token()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"kinds\":[{\"id\":\"scrap\",\"label\":\"Scrap\",\"spendable\":true},{\"id\":\"rep\",\"label\":\"Reputation\",\"spendable\":false}],\"balances\":{\"scrap\":120,\"rep\":7}}"));
            var r = await Client(http).GetAsync();
            Assert.True(r.Ok, r.ToString());
            Assert.Equal(120, r.Value["scrap"]);
            Assert.Equal(0, r.Value["ore"]);
            Assert.False(r.Value.Kinds[1].Spendable);
            Assert.Equal("Reputation", r.Value.Kinds[1].Label);
            Assert.Equal("https://api.example.com/dev/game/wallet", http.Requests[0].Url);
            Assert.Equal("GET", http.Requests[0].Method);
            Assert.Equal("Bearer tok", http.Requests[0].Headers["Authorization"]);
        }

        [Fact]
        public async Task History_is_newest_first_and_its_limit_is_kept_to_the_servers_range()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"entries\":[{\"kind\":\"scrap\",\"delta\":-30,\"reason\":\"spend.shop\",\"ts\":\"2026-11-18T12:00:00Z\",\"source_type\":\"item\",\"source_id\":\"sword\"},{\"kind\":\"scrap\",\"delta\":40,\"reason\":\"grant.quest\",\"ts\":\"2026-11-18T11:00:00Z\",\"source_type\":\"quest\",\"source_id\":\"q-12\"}]}"));
            var r = await Client(http).GetHistoryAsync(500);
            Assert.Equal("https://api.example.com/dev/game/wallet/history?limit=200", http.Requests[0].Url);
            Assert.Equal(-30, r.Value[0].Delta);
            Assert.Equal("sword", r.Value[0].SourceId);
            Assert.Equal("grant.quest", r.Value[1].Reason);
        }

        [Fact]
        public async Task A_claim_reads_the_grant_and_a_second_claim_pays_nothing()
        {
            var http = new FakeHttp(
                FakeHttp.Json(200, "{\"granted\":{\"scrap\":40,\"ore\":8},\"already_claimed\":false,\"balances\":{\"scrap\":160,\"ore\":8}}"),
                FakeHttp.Json(200, "{\"granted\":{},\"already_claimed\":true,\"next_after_s\":42,\"balances\":{\"scrap\":160,\"ore\":8}}"));
            var c = Client(http);
            var first = await c.ClaimAsync("q-12", null, new[] { "n4" });
            Assert.Equal(40, first.Value.Granted["scrap"]);
            Assert.False(first.Value.AlreadyClaimed);
            Assert.Equal(160, first.Value.Balances["scrap"]);
            var sent = JObject.Parse(Encoding.UTF8.GetString(http.Requests[0].Body));
            Assert.Equal("q-12", (string)sent["quest_id"]);
            Assert.Equal(new[] { "n4" }, sent["bonus"].ToObject<string[]>());
            Assert.StartsWith("c_", (string)sent["instance_id"]); // made for this completion
            Assert.Equal("https://api.example.com/dev/game/wallet/claim", http.Requests[0].Url);
            var second = await c.ClaimAsync("q-12");
            Assert.True(second.Value.AlreadyClaimed);
            Assert.Empty(second.Value.Granted);
            Assert.Equal(TimeSpan.FromSeconds(42), second.Value.NextAfter);
        }

        [Fact]
        public async Task Claims_spends_and_reports_are_retried_on_5xx_because_the_server_records_each_once()
        {
            var http = new FakeHttp(FakeHttp.Json(503, "{\"message\":\"Service Unavailable\"}"), FakeHttp.Json(200, "{\"spent\":{\"scrap\":30},\"already_recorded\":false,\"balances\":{\"scrap\":90}}"));
            var spend = new WalletSpendRequest("scrap", 30, "shop");
            var r = await Client(http).SpendAsync(spend);
            Assert.True(r.Ok, r.ToString());
            Assert.Equal(2, http.Requests.Count);
            Assert.Equal(Encoding.UTF8.GetString(http.Requests[0].Body), Encoding.UTF8.GetString(http.Requests[1].Body));
            Assert.Equal(spend.IdempotencyKey, r.Value.IdempotencyKey);
            Assert.Equal(30, r.Value.Spent["scrap"]);
            Assert.Equal(90, r.Value.Balances["scrap"]);
        }

        [Fact]
        public async Task Short_wrong_option_and_bad_entries_map_to_errors_a_game_can_act_on()
        {
            var http = new FakeHttp(
                FakeHttp.Json(402, "{\"error\":\"insufficient\",\"message\":\"not enough scrap\"}"),
                FakeHttp.Json(409, "{\"error\":\"wallet_not_platform\",\"message\":\"marooned's MIDAS declaration says wallet \\\"none\\\": Plaiful keeps balances only for wallet \\\"platform\\\"\"}"),
                FakeHttp.Json(400, "{\"error\":\"bad_entries\",\"problems\":[\"entries[0].kind: one of scrap, ore\"]}"),
                FakeHttp.Json(409, "{\"error\":\"not_live\",\"message\":\"quest q-1 isn't live\"}"));
            var c = Client(http);
            var shortOf = await c.SpendAsync(new WalletSpendRequest("scrap", 999));
            Assert.Equal(PlaifulErrorCode.Insufficient, shortOf.Error.Code);
            Assert.Equal(402, shortOf.Error.Status);
            Assert.True(WalletErrors.IsInsufficient(shortOf.Error));
            Assert.Equal("not enough scrap", shortOf.Error.Message);
            Assert.Single(http.Requests); // a 402 isn't retried

            var wrong = await c.GetAsync();
            Assert.Equal(PlaifulErrorCode.Conflict, wrong.Error.Code);
            Assert.True(WalletErrors.IsWrongWalletOption(wrong.Error));
            Assert.Contains("wallet \"none\"", wrong.Error.Message);

            var bad = await c.ReportAsync(new[] { new WalletReportEntry("gold", 5, "grant.quest") });
            Assert.Equal(WalletErrors.BadEntries, bad.Error.ServerCode);
            Assert.Equal(new[] { "entries[0].kind: one of scrap, ore" }, WalletErrors.Problems(bad.Error));

            var notLive = await c.ClaimAsync("q-1");
            Assert.Equal(WalletErrors.NotLive, notLive.Error.ServerCode);
            Assert.False(WalletErrors.IsWrongWalletOption(notLive.Error));
        }

        [Fact]
        public async Task A_report_counts_what_was_recorded_and_without_a_gateway_nothing_is_sent()
        {
            var http = new FakeHttp(FakeHttp.Json(200, "{\"recorded\":1,\"duplicates\":1}"));
            var r = await Client(http).ReportAsync(new[] { new WalletReportEntry("scrap", 40, "grant.quest", "e1"), new WalletReportEntry("scrap", -10, "spend.shop", "e2") });
            Assert.Equal(1, r.Value.Recorded);
            Assert.Equal(1, r.Value.Duplicates);
            Assert.Equal("https://api.example.com/dev/game/wallet/report", http.Requests[0].Url);

            var none = new FakeHttp();
            var nc = await new WalletRestClient(FakeHttp.Client(none), null).GetAsync();
            Assert.Equal(PlaifulErrorCode.NotConfigured, nc.Error.Code);
            Assert.Empty(none.Requests);
        }
    }

    public class WalletOutboxTests
    {
        private static WalletOutbox Outbox(FakeHttp http, IWalletOutboxStore store = null, Func<string> uid = null)
        {
            return new WalletOutbox(new WalletRestClient(FakeHttp.Client(http, retry: RetryPolicy.None), "https://api.example.com"), store ?? new MemoryWalletOutboxStore(), uid ?? (() => "uid-1"));
        }

        private const string Paid = "{\"granted\":{\"scrap\":40},\"already_claimed\":false,\"balances\":{\"scrap\":40}}";

        [Fact]
        public async Task A_claim_kept_offline_is_paid_on_the_next_flush_and_survives_a_restart()
        {
            var dir = Path.Combine(Path.GetTempPath(), "plaiful-wallet-" + Guid.NewGuid().ToString("N"));
            try
            {
                var path = Path.Combine(dir, "dev-game.json");
                var offline = new FakeHttp(HttpResponse.Failed("offline"));
                var box = Outbox(offline, new FileWalletOutboxStore(path));
                Assert.True(box.QueueClaim("q-12").Ok);
                var first = await box.FlushAsync();
                var instance = (string)JObject.Parse(Encoding.UTF8.GetString(offline.Requests[0].Body))["instance_id"];
                Assert.Equal(0, first.Sent);
                Assert.Equal(1, first.Remaining);
                Assert.Equal(PlaifulErrorCode.Network, first.StoppedBy.Code);
                Assert.True(File.Exists(path));

                // Next launch: the claim is read back and paid.
                var online = new FakeHttp(FakeHttp.Json(200, Paid));
                var again = Outbox(online, new FileWalletOutboxStore(path));
                Assert.Equal(1, again.Count);
                Assert.Equal(1, again.Items[0].Attempts);
                WalletClaim paid = null;
                again.Claimed += (item, claim) => paid = claim;
                var second = await again.FlushAsync();
                Assert.Equal(1, second.Sent);
                Assert.Equal(0, second.Remaining);
                Assert.Equal(40, paid.Granted["scrap"]);
                // The same completion after the restart: its instance_id was kept, so the server pays it once.
                Assert.Equal("{\"quest_id\":\"q-12\",\"instance_id\":\"" + instance + "\"}", Encoding.UTF8.GetString(online.Requests[0].Body));
                Assert.False(File.Exists(path));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task Items_are_only_sent_for_the_player_they_belong_to()
        {
            var uid = "uid-1";
            var http = new FakeHttp(FakeHttp.Json(200, Paid));
            var box = Outbox(http, null, () => uid);
            box.QueueClaim("q-1");
            uid = "uid-2";
            var r = await box.FlushAsync();
            Assert.Equal(0, r.Sent);
            Assert.Equal(1, r.Remaining);
            Assert.Empty(http.Requests);
            uid = null;
            Assert.Equal(PlaifulErrorCode.Unauthorized, box.QueueClaim("q-2").Error.Code);
        }

        [Fact]
        public async Task A_refusal_about_the_item_drops_it_and_one_about_the_wallet_keeps_everything()
        {
            var http = new FakeHttp(
                FakeHttp.Json(409, "{\"error\":\"not_live\"}"),
                FakeHttp.Json(200, Paid),
                FakeHttp.Json(409, "{\"error\":\"wallet_not_platform\"}"));
            var box = Outbox(http);
            box.QueueClaim("q-dead");
            box.QueueClaim("q-ok");
            box.QueueClaim("q-later");
            var dropped = new List<string>();
            box.Dropped += (item, e) => dropped.Add((string)item.Body["quest_id"] + ":" + e.ServerCode);
            var r = await box.FlushAsync();
            Assert.Equal(1, r.Sent);
            Assert.Equal(1, r.Dropped);
            Assert.Equal(1, r.Remaining);
            Assert.True(WalletErrors.IsWrongWalletOption(r.StoppedBy));
            Assert.Equal(new[] { "q-dead:not_live" }, dropped);
            Assert.Equal("q-later", (string)box.Items.Single().Body["quest_id"]);
        }

        [Fact]
        public async Task Reports_go_together_up_to_100_entries_and_a_refused_batch_is_split_to_find_the_bad_one()
        {
            var http = new FakeHttp((req, i) =>
            {
                var entries = (JArray)JObject.Parse(Encoding.UTF8.GetString(req.Body))["entries"];
                if (entries.Any(e => (string)e["kind"] == "gold")) return FakeHttp.Json(400, "{\"error\":\"bad_entries\",\"problems\":[\"entries[0].kind: one of scrap\"]}");
                return FakeHttp.Json(200, "{\"recorded\":" + entries.Count + ",\"duplicates\":0}");
            });
            var box = Outbox(http);
            box.QueueReport(Enumerable.Range(0, 60).Select(i => new WalletReportEntry("scrap", 1, "grant.quest", "a" + i)));
            box.QueueReport(Enumerable.Range(0, 30).Select(i => new WalletReportEntry("scrap", 1, "grant.quest", "b" + i)));
            box.QueueReport(Enumerable.Range(0, 30).Select(i => new WalletReportEntry("scrap", 1, "grant.quest", "c" + i)));
            var r = await box.FlushAsync();
            Assert.Equal(3, r.Sent);
            Assert.Equal(2, http.Requests.Count); // 60 + 30 together, then 30
            Assert.Equal(90, ((JArray)JObject.Parse(Encoding.UTF8.GetString(http.Requests[0].Body))["entries"]).Count);

            box.QueueReport(new[] { new WalletReportEntry("scrap", 1, "grant.quest", "d1") });
            box.QueueReport(new[] { new WalletReportEntry("gold", 1, "grant.quest", "d2") });
            box.QueueReport(new[] { new WalletReportEntry("scrap", 1, "grant.quest", "d3") });
            IReadOnlyList<WalletOutboxItem> lastBatch = null;
            box.Reported += (items, report) => lastBatch = items;
            var split = await box.FlushAsync();
            Assert.Equal(2, split.Sent);
            Assert.Equal(1, split.Dropped);
            Assert.Equal(0, split.Remaining);
            Assert.Single(lastBatch);
        }

        [Fact]
        public void The_outbox_refuses_past_its_cap_and_reads_a_damaged_file_as_empty()
        {
            var box = new WalletOutbox(new WalletRestClient(FakeHttp.Client(new FakeHttp()), "https://x"), new MemoryWalletOutboxStore(), () => "u", new WalletOutboxOptions { MaxItems = 1 });
            Assert.True(box.QueueClaim("q-1").Ok);
            Assert.Equal("outbox_full", box.QueueClaim("q-2").Error.ServerCode);
            Assert.Equal(WalletErrors.InvalidRequest, box.QueueReport(new[] { new WalletReportEntry("scrap", 1, "nope") }).Error.ServerCode);
            Assert.Empty(FileWalletOutboxStore.Parse("{not json"));
            Assert.Empty(FileWalletOutboxStore.Parse("{\"items\":[{\"type\":\"other\",\"uid\":\"u\",\"body\":{}}]}"));
        }
    }
}
