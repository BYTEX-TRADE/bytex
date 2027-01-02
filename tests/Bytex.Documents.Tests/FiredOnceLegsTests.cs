using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

public sealed class FiredOnceLegsTests
{
    private static NodeDef Node(string id, string type, object? settings = null) =>
        new() { Id = id, Type = type, Params = JsonSerializer.SerializeToElement(settings) };

    private static EdgeDef Edge(string from, string to) => new() { From = from, To = to };

    private static CurrencyPair EthUsdt() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("ETHUSDT"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.ETH,
        PricePrecision = 2,
        SizePrecision = 4,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.0001m, 4),
        MinQuantity = new Quantity(0.001m, 4),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    [Fact]
    public void Fired_once_run_is_not_complete_while_another_leg_is_still_open()
    {
        // The BTC leg opens on bar 1 and the ETH leg on bar 2. The BTC leg closes on bar 5, the ETH leg on bar 10. A fired-once run is
        // complete once its trade is over, which is when both legs are flat, not when the first of them closes.
        CurrencyPair btc = Fixtures.BtcUsdt();
        CurrencyPair eth = EthUsdt();
        StrategyDocument template = Fixtures.Example("ema-cross");
        var document = template with
        {
            Instruments = [template.Instruments[0], new InstrumentRef { Ref = "second", MarketKey = eth.Id.Value }],
            CandleSeriesDefinitions = [template.CandleSeriesDefinitions[0], template.CandleSeriesDefinitions[0] with { Ref = "eth", Instrument = "second" }],
            Parameters = [],
            Nodes =
            [
                Node("bars", "data.bars", new { candleSeries = "main" }),
                Node("ethBars", "data.bars", new { candleSeries = "eth" }),
                Node("ethPriced", "cond.compare", new { op = "gt", value = 0m }),
                Node("open", "flow.timer", new { fireImmediately = true, everyBars = 1000 }),
                Node("buyBtc", "act.order", new { side = "buy", orderType = "market", sizing = new { mode = "fixed", value = .01m } }),
                Node("ethOpen", "flow.timer", new { everyBars = 2 }),
                Node("openEth", "flow.gate"),
                Node("buyEth", "act.order", new { side = "buy", orderType = "market", sizing = new { mode = "fixed", value = .1m }, onlyWhenFlat = true }),
                Node("btcExit", "flow.timer", new { everyBars = 5 }),
                Node("closeBtc", "act.close"),
                Node("ethExit", "flow.timer", new { everyBars = 10 }),
                Node("closeEthGate", "flow.gate"),
                Node("closeEth", "act.close"),
            ],
            Edges =
            [
                Edge("ethBars:close", "ethPriced:a"),
                Edge("open:tick", "buyBtc:trigger"),
                Edge("ethOpen:tick", "openEth:in"), Edge("ethPriced:out", "openEth:enable"), Edge("openEth:out", "buyEth:trigger"),
                Edge("btcExit:tick", "closeBtc:trigger"),
                Edge("ethExit:tick", "closeEthGate:in"), Edge("ethPriced:out", "closeEthGate:enable"), Edge("closeEthGate:out", "closeEth:trigger"),
            ],
            Repeat = new RepeatSettings { Enabled = false },
        };

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "legs" });
        engine.AddInstrument(btc);
        engine.AddInstrument(eth);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        var btcBars = Fixtures.RandomWalkBars(btc, Fixtures.MinuteBars(btc), 20);
        var ethBars = Fixtures.RandomWalkBars(eth, Fixtures.MinuteBars(eth), 20, startPrice: 3_000m, seed: 11);
        engine.AddData(btcBars.Concat(ethBars).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }, NodeCatalog.Default);
        engine.AddStrategy(strategy);
        engine.Run();
        var result = engine.GetResult();

        Assert.Contains(result.Orders, o => o.MarketKey == eth.Id && o.Side == OrderSide.Buy && o.Status == OrderStatus.Filled);
        Assert.Contains(result.Orders, o => o.MarketKey == btc.Id && o.Side == OrderSide.Sell && o.Status == OrderStatus.Filled);
        Assert.Contains(result.Orders, o => o.MarketKey == eth.Id && o.Side == OrderSide.Sell && o.Status == OrderStatus.Filled);
        Assert.Equal("finished", strategy.StopReason);
    }
}
