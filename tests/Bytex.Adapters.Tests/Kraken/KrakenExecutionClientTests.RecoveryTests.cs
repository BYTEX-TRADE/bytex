using System.Text.Json;
using Bytex.Adapters.Kraken;
using Bytex.Adapters.Tests.Fixtures;
using Bytex.Adapters.Tests.Support;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Trading;

namespace Bytex.Adapters.Tests.Kraken;

public sealed partial class KrakenExecutionClientTests
{
    [Fact]
    public async Task Issue4297_Cancel_all_targets_only_orders_of_the_requesting_strategy()
    {
        await using FuturesRig rig = await new FuturesRig().ConnectAsync();
        var runtime = rig.TradingRuntime;
        var owner = new StrategyId("First-001");
        foreach (var (strategy, client, venue) in new[] { (owner, "FirstOrder", "101"), (new StrategyId("Other-002"), "OtherOrder", "202") })
        {
            var factory = new OrderFactory(runtime.Services.ModuleHostId, strategy, runtime.Clock);
            var order = factory.Limit(rig.Instrument.Id, OrderSide.Buy, rig.Instrument.MakeQuantity(0.05m), rig.Instrument.MakePrice(85000m), clientOrderId: new ClientOrderId(client));
            TrackedOrders.Accept(order, rig.Client.AccountId, venue);
            runtime.TradingRuntime.Cache.AddOrder(order);
        }
        int before = rig.Server.Requests.Count;
        await rig.Client.CancelAllOrdersAsync(new CancelAllOrders(runtime.Services.ModuleHostId, owner, rig.Instrument.Id,
            null, null, Guid.NewGuid(), TestTradingRuntime.Now), CancellationToken.None);

        var request = Assert.Single(rig.Server.Requests.Skip(before));
        string transmitted = request.Path + request.Body + request.RawQuery;
        Assert.True(transmitted.Contains("FirstOrder", StringComparison.Ordinal) || transmitted.Contains("101", StringComparison.Ordinal));
        Assert.DoesNotContain("OtherOrder", transmitted, StringComparison.Ordinal);
        Assert.DoesNotContain("202", transmitted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Issue3354_Cached_only_contract_receives_configured_leverage()
    {
        await using FuturesRig rig = new(leverage: 2m);
        var contract = new CryptoPerpetual(new InstrumentSpec
        {
            Id = MarketKey.Parse("bx-market:v2/KRAKEN/PF_ALTUSD"), RawSymbol = new Symbol("PF_ALTUSD"),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Swap,
            QuoteCurrency = Currencies.USD, BaseCurrency = Currencies.BTC, SettlementCurrency = Currencies.USD,
            PricePrecision = 2, SizePrecision = 2, PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.01m, 2), MaxLeverage = 3,
        });
        rig.TradingRuntime.TradingRuntime.Cache.AddInstrument(contract);

        await rig.ConnectAsync();
        Assert.Single(rig.Server.RequestsTo("/derivatives/api/v3/leveragepreferences"), r => Form(r)["symbol"] == "PF_ALTUSD" && Form(r)["maxLeverage"] == "2");
    }

}
