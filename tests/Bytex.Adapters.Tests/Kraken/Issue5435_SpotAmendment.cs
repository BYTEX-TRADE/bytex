using Bytex.Adapters.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;

namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenExecutionClientTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Issue5435_Only_a_maker_price_change_sets_the_amend_guard(bool maker, bool priceChange)
    {
        await using SpotRig rig = await new SpotRig().ConnectAsync();
        var order = rig.Orders.Limit(_btc, OrderSide.Buy, rig.Instrument.MakeQuantity(0.5m),
            rig.Instrument.MakePrice(49_000m), postOnly: maker);
        await rig.SubmitAsync(order);

        await rig.Client.ModifyOrderAsync(new ModifyOrder(
            rig.TradingRuntime.Services.ModuleHostId, _strategy, _btc, order.ClientOrderId, null,
            rig.Instrument.MakeQuantity(0.4m), priceChange ? rig.Instrument.MakePrice(51_000m) : null,
            null, null, Guid.NewGuid(), TestTradingRuntime.Now),
            CancellationToken.None).WaitAsync(Wait.Timeout);
        var form = Form(Assert.Single(rig.Server.RequestsTo("/0/private/AmendOrder")));
        Assert.Equal(priceChange, form.ContainsKey("limit_price"));
        if (maker && priceChange)
        {
            Assert.Equal("true", form["post_only"]);
        }
        else
        {
            Assert.False(form.ContainsKey("post_only"));
        }
    }
}
