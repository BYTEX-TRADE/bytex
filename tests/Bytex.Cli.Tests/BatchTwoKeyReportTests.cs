using System.Text.Json;
using Bytex.Cli.Tests.Support;

namespace Bytex.Cli.Tests;

public sealed partial class VerifyKeysCommandTests
{
    // All probes use the synthetic venue credentials and in-process loopback fixture.
    public sealed class BatchTwoKeyReportTests
    {
        private const string OkxFile = $"OKX_API_KEY={Key}\nOKX_API_SECRET={Secret}\nOKX_API_PASSPHRASE=demo\n";
        private const string BitgetFile = $"BITGET_API_KEY={Key}\nBITGET_API_SECRET={Secret}\nBITGET_API_PASSPHRASE=demo\n";
        private const string GateFile = $"GATE_API_KEY={Key}\nGATE_API_SECRET={Secret}\n";

        private static StubResponse Refusal => new(403, "secondary unavailable", "text/plain");
        private static StubResponse Config(string rows) => StubResponse.Json("""{"code":"0","msg":"","data":""" + rows + "}");
        private static StubResponse Okx(RecordedRequest request, string rows) => request.Path == "/api/v5/account/config" ? Config(rows) : Config("[{}]");

        private static void Warns(Run run, string name)
        {
            Assert.True(Fact(run.Json, "keyAccepted"));
            Assert.Contains(run.Json.GetProperty("checks").EnumerateArray(),
                check => check.GetProperty("name").GetString() == name && check.GetProperty("status").GetString() == "warn");
            Assert.Equal(0, run.Cli.ExitCode);
        }

        [Fact]
        public async Task Gate_missing_allow_list_is_unknown_not_unrestricted()
        {
            var run = await VerifyAsync("GATE", GateFile, r => r.Path.EndsWith("/account/detail", StringComparison.Ordinal)
                ? StubResponse.Json("""{"user_id":1234}""") : StubResponse.Json("{}"));
            Assert.Null(Fact(run.Json, "ipRestricted"));
        }

        [Fact]
        public async Task Bitget_missing_allow_list_is_unknown_not_unrestricted()
        {
            var run = await VerifyAsync("BITGET", BitgetFile, r => StubResponse.Json(r.Path == "/api/v2/spot/account/info"
                ? """{"code":"00000","msg":"success","data":{"userId":"1234","authorities":["trade"]}}"""
                : """{"code":"00000","msg":"success","data":[]}"""));
            Assert.Null(Fact(run.Json, "ipRestricted"));
        }

        [Theory]
        [InlineData("KUCOIN")]
        [InlineData("OKX")]
        public async Task Issue4408_OnlyAnEffectiveAddressListRestrictsTheKey(string venue)
        {
            foreach (string? addresses in new string?[] { "", "203.0.113.1", "203.0.113.1, * ", null })
            {
                string key = addresses is null ? """{"code":"200000","data":{"permission":"Spot","apiVersion":3}}""" : KucoinKeyInfo(ipWhitelist: addresses);
                string rows = addresses is null ? """[{"uid":"1234","perm":"trade"}]""" : JsonSerializer.Serialize(new[] { new { uid = "1234", perm = "trade", ip = addresses } });
                Run run = venue == "KUCOIN" ? await VerifyAsync("KUCOIN", KucoinEnv, r => Kucoin(r, key))
                    : await VerifyAsync("OKX", OkxFile, r => Okx(r, rows));
                Assert.Equal(0, run.Cli.ExitCode);
                bool? expected = addresses is null ? null : addresses == "203.0.113.1";
                Assert.Equal(expected, Fact(run.Json, "ipRestricted"));
            }
        }

        [Theory]
        [InlineData(" * ", false)]
        [InlineData("203.0.113.7, *", false)]
        [InlineData("203.0.113.7", true)]
        public async Task Issue4834_BybitHandlesPaddedAndCombinedWildcards(string entry, bool expected)
        {
            var info = BybitKeyInfo(ips: JsonSerializer.Serialize(new[] { entry }));
            var run = await VerifyAsync("BYBIT", BybitEnv, r => Bybit(r, info));
            Assert.Equal(expected, Fact(run.Json, "ipRestricted"));
        }

        [Theory]
        [InlineData("KUCOIN")]
        [InlineData("BITGET")]
        [InlineData("GATE")]
        public async Task Issue4952_InvalidKeyMetadataCannotYieldCleanPermissions(string venue)
        {
            var run = venue switch
            {
                "KUCOIN" => await VerifyAsync(venue, KucoinEnv, r => Kucoin(r, """{"code":"200000","data":[]}""")),
                "BITGET" => await VerifyAsync(venue, BitgetFile, _ => StubResponse.Json("""{"code":"00000","msg":"success","data":[]}""")),
                _ => await VerifyAsync(venue, GateFile, _ => StubResponse.Json("[]")),
            };
            Assert.NotEmpty(run.Requests);
            Assert.Equal(1, run.Cli.ExitCode);
            Assert.Equal("invalid_metadata", run.Json.GetProperty("failure").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, run.Json.GetProperty("facts").ValueKind);
        }

        [Fact]
        public async Task Issue4954_KrakenTokenFailureDoesNotEraseConfirmedSpotAccess()
        {
            var run = await VerifyAsync("KRAKEN", KrakenEnv, r => r.Path.EndsWith("GetWebSocketsToken", StringComparison.Ordinal)
                ? Refusal : Kraken(r, true, false));
            Warns(run, "stream");
            Assert.True(Fact(run.Json, "markets", "spot"));
        }

        [Theory]
        [InlineData("BYBIT")]
        [InlineData("KUCOIN")]
        [InlineData("OKX")]
        public async Task Issue5209_OnlyTheSecondaryCheckIsUnavailable(string venue)
        {
            var run = venue switch
            {
                "BYBIT" => await VerifyAsync(venue, BybitEnv, r => r.Path == "/v5/account/wallet-balance" ? Refusal : Bybit(r, BybitKeyInfo())),
                "KUCOIN" => await VerifyAsync(venue, KucoinEnv, r => r.Path == "/api/v1/accounts" ? Refusal : Kucoin(r, KucoinKeyInfo())),
                _ => await VerifyAsync(venue, OkxFile, r => r.Path == "/api/v5/account/balance" ? Refusal : Okx(r, """[{"uid":"1234","perm":"trade","ip":""}]""")),
            };
            Warns(run, "account");
            Assert.True(Fact(run.Json, "canTrade"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Issue5211_SecondaryFeesAndMissingAccountDataHaveScopedDiagnostics(bool absent)
        {
            string fake = "HYPERLIQUID_PRIVATE_KEY=" + "1".PadLeft(64, '0') + "\n";
            var run = await VerifyAsync("HYPERLIQUID", fake, r => r.Body.Contains("userFees", StringComparison.Ordinal) ? Refusal :
                StubResponse.Json(absent ? "null" : """{"marginSummary":{"accountValue":"10"},"assetPositions":[]}"""));
            if (absent)
            {
                Assert.Equal("invalid_account_state", run.Json.GetProperty("failure").GetProperty("code").GetString());
                Assert.Null(Fact(run.Json, "canTrade"));
                Assert.Single(run.Requests);
            }
            else
            {
                Warns(run, "fees");
                Assert.True(Fact(run.Json, "canTrade"));
            }
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("[null]")]
        public async Task Issue5220_OkxRequiresAConfigurationRecordBeforeReportingAcceptance(string rows)
        {
            var bad = await VerifyAsync("OKX", OkxFile, r => Okx(r, rows));
            Assert.Equal(1, bad.Cli.ExitCode);
            Assert.Single(bad.Requests);
            Assert.Equal("invalid_metadata", bad.Json.GetProperty("failure").GetProperty("code").GetString());
            Assert.Equal(JsonValueKind.Null, bad.Json.GetProperty("facts").ValueKind);
            var valid = await VerifyAsync("OKX", OkxFile, r => Okx(r, """[{"uid":"1234","perm":"trade","ip":""}]"""));
            Assert.Equal(0, valid.Cli.ExitCode);
            Assert.True(Fact(valid.Json, "keyAccepted"));
        }
    }
}
