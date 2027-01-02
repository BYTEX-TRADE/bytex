using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Bytex.Cli.Tests.Support;

namespace Bytex.Cli.Tests;

public sealed partial class VerifyKeysCommandTests
{
    [Fact]
    public async Task Issue4406_File_scoped_optional_values_do_not_come_from_the_ambient_environment()
    {
        using TempDirectory temp = new();
        await using LoopbackServer server = new(r => Kucoin(r, KucoinKeyInfo()));
        string file = temp.File("scope.env", KucoinEnv);
        var result = await CliRunner.RunAsync(["verify-keys", "--venue", "KUCOIN", "--env-file", file, "--json", "--base-url", server.HttpBase],
            environment: new Dictionary<string, string> { ["KUCOIN_API_KEY_VERSION"] = "9" });
        Assert.Equal(0, result.ExitCode);
        Assert.All(server.Requests.Where(r => r.Header("KC-API-KEY-VERSION") is not null), r => Assert.Equal("3", r.Header("KC-API-KEY-VERSION")));
    }

    [Fact]
    public async Task Issue4406_Omitted_account_uses_the_file_key_for_wallet_classification()
    {
        using TempDirectory temp = new();
        await using LoopbackServer server = new(_ => StubResponse.Json("""{"marginSummary":{"accountValue":"10"}}"""));
        string file = temp.File("wallet.env", "HYPERLIQUID_PRIVATE_KEY=" + "1".PadLeft(64, '0') + "\n");
        string other = "0x" + new string('2', 40);
        var result = await CliRunner.RunAsync(["verify-keys", "--venue", "HYPERLIQUID", "--env-file", file, "--json", "--base-url", server.HttpBase],
            environment: new Dictionary<string, string> { ["HYPERLIQUID_ACCOUNT_ADDRESS"] = other });
        Assert.Equal(0, result.ExitCode);
        using JsonDocument resultJson = JsonDocument.Parse(result.StdOut);
        Assert.True(Fact(resultJson.RootElement, "canWithdraw"));
        Assert.NotEmpty(server.Requests);
        Assert.DoesNotContain(server.Requests, r => r.Body.Contains(other, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("""{"role":"user"}""", true)]
    [InlineData("""{"role":"agent","data":{"user":"0x2222222222222222222222222222222222222222"}}""", false)]
    [InlineData("""{"role":"missing"}""", null)]
    public async Task A_Hyperliquid_key_signing_for_another_address_is_classified_by_the_role_of_its_own_address(string role, bool? canWithdraw)
    {
        using TempDirectory temp = new();
        await using LoopbackServer server = new(r => StubResponse.Json(
            r.Body.Contains("userRole", StringComparison.Ordinal) ? role : """{"marginSummary":{"accountValue":"10"}}"""));

        // A subaccount address beside a private key: the key may be the master wallet's own, which can withdraw.
        string file = temp.File("sub.env", "HYPERLIQUID_PRIVATE_KEY=" + "1".PadLeft(64, '0') + "\nHYPERLIQUID_ACCOUNT_ADDRESS=0x" + new string('2', 40) + "\n");
        var result = await CliRunner.RunAsync(["verify-keys", "--venue", "HYPERLIQUID", "--env-file", file, "--json", "--base-url", server.HttpBase]);

        Assert.Equal(0, result.ExitCode);
        using JsonDocument resultJson = JsonDocument.Parse(result.StdOut);
        Assert.Equal(canWithdraw, Fact(resultJson.RootElement, "canWithdraw"));

        // The role asked about is the signing key's own address, not the account it trades.
        Assert.Contains(server.Requests, r => r.Body.Contains("userRole", StringComparison.Ordinal)
            && r.Body.Contains("0x7E5F4552091A69125d5DfCb7b8C2659029395Bdf", StringComparison.OrdinalIgnoreCase));
    }
}
