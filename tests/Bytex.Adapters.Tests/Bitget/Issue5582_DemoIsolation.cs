using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetExecutionClientTests
{
    [Theory]
    [InlineData(BitgetTradingMode.Demo, "1", "wss://wspap.bitget.com/v2/ws/private")]
    [InlineData(BitgetTradingMode.Live, null, "wss://ws.bitget.com/v2/ws/private")]
    public async Task Issue5582_Signed_trading_and_account_calls_use_the_same_environment(
        BitgetTradingMode mode, string? header, string privateSocket)
    {
        const string accounts = "/api/v2/mix/account/accounts";
        const string orders = "/api/v2/mix/order/place-order";
        await using LoopbackServer server = new(req => StubResponse.Json(BitgetPayloads.Envelope(
            req.Path == BitgetVenue.TimePath ? """{"serverTime":"1760000000000"}""" : "{}")));
        BitgetExecutionClientConfig config = new()
        {
            ProductType = BitgetProductType.UsdtFutures,
            TradingMode = mode,
            ApiKey = Key,
            ApiSecret = Secret,
            ApiPassphrase = Passphrase,
            BaseUrlHttp = server.HttpBase,
        };
        using BitgetHttp http = new(config, requireCredentials: true);
        await http.GetSignedAsync(accounts, null);
        await http.PostSignedAsync(orders, new { side = "buy" });
        foreach (var path in new[] { accounts, orders })
        {
            RecordedRequest sent = Assert.Single(server.RequestsTo(path));
            Assert.Equal(Key, sent.Header("ACCESS-KEY"));
            Assert.Equal(header, sent.Header("paptrading"));
        }

        const string publicMarket = "/api/v2/mix/market/contracts";
        await http.GetPublicAsync(publicMarket, null);
        Assert.Null(Assert.Single(server.RequestsTo(publicMarket)).Header("paptrading"));
        Assert.Equal(privateSocket, BitgetVenue.WsPrivate(config));
    }

    [Fact]
    public void Issue5582_An_invalid_mode_cannot_fall_back_to_the_real_account()
    {
        BitgetExecutionClientConfig invalid = new() { ProductType = BitgetProductType.UsdtFutures, TradingMode = (BitgetTradingMode)17 };
        Assert.Throws<ArgumentOutOfRangeException>(() => new BitgetHttp(invalid));
        Assert.Throws<ArgumentOutOfRangeException>(() => BitgetVenue.WsPrivate(invalid));
    }

    [Theory]
    [InlineData(BitgetTradingMode.Demo, "wss://ws.bitget.com")]
    [InlineData(BitgetTradingMode.Live, "wss://wspap.bitget.com")]
    public void Issue5582_Reject_a_conflicting_private_socket_before_authentication(BitgetTradingMode mode, string socket)
    {
        BitgetExecutionClientConfig config = new() { TradingMode = mode, BaseUrlWs = socket, ProductType = BitgetProductType.UsdtFutures };
        Assert.Throws<ArgumentException>(() => BitgetVenue.WsPrivate(config));
        using TestTradingRuntime runtime = new();
        Assert.Throws<ArgumentException>(() => new BitgetExecutionClient(new ClientId("BITGET"), config, runtime.Services));
    }
}
