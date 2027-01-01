using System.Text.Json;
using Bytex.Adapters.Hyperliquid;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Adapters.Tests.Hyperliquid;

public sealed partial class HyperliquidExecutionClientTests
{
    private static readonly string _otherAccount = "0x" + new string('2', 40);

    // Why: a subaccount or a vault has no key of its own. The master signs and names it in vaultAddress; without that
    // field the venue applies the action to the signer's own account, while every read here is keyed by the other one.
    // https://hyperliquid.gitbook.io/hyperliquid-docs/for-developers/api/exchange-endpoint#subaccounts-and-vaults
    [Theory]
    [InlineData("""{"role":"subAccount","data":{"master":"0x3333333333333333333333333333333333333333"}}""")]
    [InlineData("""{"role":"vault"}""")]
    public async Task Writes_for_a_subaccount_or_vault_account_name_it_and_sign_over_it(string role)
    {
        await using Rig rig = await new Rig(leverage: 3m, accountAddress: _otherAccount, role: role).ConnectAsync();
        JsonElement leverage = rig.LastBody();
        await rig.SubmitAsync(rig.Track(rig.Orders.Limit(rig.Btc.Id, OrderSide.Buy, new Quantity(0.1m, 5), new Price(83000m, 1))));
        JsonElement order = rig.LastBody();

        Assert.Equal("order", order.GetProperty("action").GetProperty("type").GetString());
        Assert.Equal(_otherAccount, order.GetProperty("vaultAddress").GetString());
        Assert.Equal(_otherAccount, leverage.GetProperty("vaultAddress").GetString());

        JsonElement action = leverage.GetProperty("action");
        HyperliquidSignature expected = HyperliquidSigner.Sign(
            HyperliquidActions.UpdateLeverage(
                action.GetProperty("asset").GetInt32(),
                action.GetProperty("isCross").GetBoolean(),
                action.GetProperty("leverage").GetInt32()).Packed,
            leverage.GetProperty("nonce").GetInt64(),
            HyperliquidVenue.AddressBytes(_otherAccount),
            mainnet: false,
            Convert.FromHexString(ProbeKey[2..]));
        Assert.Equal(expected.R, leverage.GetProperty("signature").GetProperty("r").GetString());
    }

    [Fact]
    public async Task An_api_wallet_acting_for_a_master_account_names_no_vault()
    {
        await using Rig rig = await new Rig(leverage: 3m, accountAddress: _otherAccount, role: """{"role":"user"}""").ConnectAsync();

        Assert.False(rig.LastBody().TryGetProperty("vaultAddress", out _));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    public async Task A_role_that_cannot_be_read_fails_the_connection_before_anything_is_written(string role)
    {
        await using Rig rig = new(leverage: 3m, accountAddress: _otherAccount, role: role);

        await Assert.ThrowsAsync<HyperliquidApiException>(rig.ConnectAsync);

        Assert.Empty(rig.Actions());
    }
}
