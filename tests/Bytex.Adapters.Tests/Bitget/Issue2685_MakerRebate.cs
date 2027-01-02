using Bytex.Adapters.Bitget;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Events;

namespace Bytex.Adapters.Tests.Bitget;

public sealed partial class BitgetExecutionClientTests
{
    [Theory]
    [InlineData("-0.02", 2)]
    [InlineData("0.02", -2)]
    [InlineData("0", 0)]
    public async Task Issue2685_V2_rebate_reduces_the_cost_of_a_buy_on_stream_and_history(string fee, int cents)
    {
        await using Rig spot = await new Rig().ConnectAsync();
        var order = await WorkingOrder(spot);
        await spot.Session.SendTextAsync(Fill(order.ClientOrderId.Value, "maker-1", "0.01")
            .Replace("-0.02", fee, StringComparison.Ordinal));
        var live = await spot.Sink.NextOrderEventAsync<OrderFilled>();

        spot.Routes.On("GET", SpotFills, BitgetPayloads.Envelope("""
            [{"symbol":"BTCUSDT","orderId":"1","tradeId":"maker-1","orderType":"limit","side":"buy","priceAvg":"50000",
              "size":"0.01","amount":"500","tradeScope":"maker","cTime":"1790358274804","uTime":"1790358274900",
              "feeDetail":{"feeCoin":"USDT","totalFee":"@fee"}}]
            """.Replace("@fee", fee, StringComparison.Ordinal)));
        var history = Assert.Single(await spot.Client.GenerateFillReportsAsync(null, null, null, null, CancellationToken.None));
        Assert.Equal(cents / 100m, live.Commission.Amount);
        Assert.Equal(live.Commission, history.Commission);
        var state = await spot.Sink.NextAccountStateAsync();
        var account = new CashAccount(state);
        var changes = account.CalculatePnls(spot.Definition, live, null);
        decimal paid = changes.Single(m => m.Currency == spot.Definition.QuoteCurrency).Amount;
        decimal before = Assert.Single(state.Balances).Total.Amount;
        Assert.Equal(0.01m, changes.Single(m => m.Currency == spot.Definition.BaseCurrency).Amount);
        Assert.Equal(510m - (cents / 100m), before + paid - live.Commission.Amount);

        await using Rig futures = await new Rig(BitgetProductType.UsdtFutures).ConnectAsync();
        futures.Routes.On("GET", FuturesFills, BitgetPayloads.Envelope("""
            {"fillList":[{"symbol":"BTCUSDT","tradeId":"maker-2","orderId":"2","price":"50000","baseVolume":"0.01",
              "side":"buy","quoteVolume":"500","tradeScope":"maker","cTime":"1790358274804",
              "feeDetail":[{"feeCoin":"USDT","fee":"@fee"}]}],"endId":"2"}
            """.Replace("@fee", fee, StringComparison.Ordinal)));
        var contract = Assert.Single(await futures.Client.GenerateFillReportsAsync(null, null, null, null, CancellationToken.None));
        Assert.Equal(live.Commission, contract.Commission);
    }
}
