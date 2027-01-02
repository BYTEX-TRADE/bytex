using System.Text.Json;
using Bytex.Cli.Tests.Support;

namespace Bytex.Cli.Tests;

public sealed partial class VerifyKeysCommandTests
{
    [Theory]
    [InlineData("stor,coor,cpor,smor,ttor,wtor,taxr,chor,p2pr", false, false, false)]
    [InlineData("stow,wwow", true, false, true)]
    [InlineData("coow,cpow", false, true, false)]
    [InlineData("cpow,wtow,smow,ttow,chow", false, false, false)]
    [InlineData("stow,COOW", true, true, false)]
    [InlineData("wwow", false, false, true)]
    [InlineData("unknown", null, null, null)]
    [InlineData("wwow,new-code", null, null, true)]
    [InlineData("stow,new-code", true, null, null)]
    [InlineData("", null, null, null)]
    public async Task Issue5427_Only_documented_authorities_are_decisive(
        string codes, bool? spot, bool? futures, bool? withdraw)
    {
        const string fake = $"BITGET_API_KEY={Key}\nBITGET_API_SECRET={Secret}\nBITGET_API_PASSPHRASE=fixture\n";
        var info = JsonSerializer.Serialize(new
        {
            code = "00000",
            data = new { userId = "12", authorities = codes.Split(',', StringSplitOptions.RemoveEmptyEntries) },
        });
        var run = await VerifyAsync("BITGET", fake, req => req.Path == "/api/v2/spot/account/info"
            ? StubResponse.Json(info) : StubResponse.Json("""{"code":"00000","data":[]}"""));

        Assert.Equal(0, run.Cli.ExitCode);
        Assert.True(Fact(run.Json, "keyAccepted"));
        Assert.Equal(spot, Fact(run.Json, "markets", "spot"));
        Assert.Equal(futures, Fact(run.Json, "markets", "futures"));
        Assert.Equal(spot | futures, Fact(run.Json, "canTrade"));
        Assert.Equal(withdraw, Fact(run.Json, "canWithdraw"));
        string checks = run.Json.GetProperty("checks").GetRawText();
        if (withdraw is true) { Assert.Contains("withdrawal permission PRESENT", checks, StringComparison.Ordinal); }
        if (withdraw is null) { Assert.Contains("withdrawal permission unknown", checks, StringComparison.Ordinal); }
        if ((spot | futures) is null) { Assert.DoesNotContain("read-only", checks, StringComparison.Ordinal); }
    }
}
