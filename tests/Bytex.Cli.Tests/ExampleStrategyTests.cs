using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Examples;
using Bytex.Examples.Strategies;

namespace Bytex.Cli.Tests;

public sealed class ExampleStrategyTests
{
    private static BacktestResult RunSample(bool instrumentPresent)
    {
        var instrument = TestData.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        using BacktestEngine engine = new();
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(TestData.RandomWalkBars(instrument, series, 100).Cast<IData>());
        EmaCross sample = new(new EmaCrossConfig
        {
            StrategyId = new StrategyId("EmaCross-001"),
            MarketKey = instrumentPresent ? instrument.Id : MarketKey.Parse("bx-market:v2/SIM/ETHUSDT"),
            CandleSeries = series,
        });
        engine.AddStrategy(sample);
        engine.Run();
        Assert.Equal(ComponentState.Stopped, sample.State);
        var result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    private sealed record HolderConfig : StrategyConfig
    {
        public required CandleSeries CandleSeries { get; init; }

        public required OrderSide Side { get; init; }
    }

    // Takes one position on the first bar and keeps it for the rest of the run.
    private sealed class Holder(HolderConfig config) : Strategy<HolderConfig>(config)
    {
        private bool _entered;

        protected override void OnStart() => SubscribeBars(Config.CandleSeries);

        protected override void OnBar(Bar bar)
        {
            if (!_entered)
            {
                _entered = true;
                MarketKey market = Config.CandleSeries.MarketKey;
                SubmitOrder(OrderFactory.Market(market, Config.Side, Cache.Instrument(market)!.MakeQuantity(5m)));
            }
        }
    }

    private static (OrderSide Side, decimal Quantity)[] SampleOrders(OrderSide? otherStrategyHolds, string holder = "Holder-002")
    {
        var instrument = TestData.BtcUsdtPerp();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        using BacktestEngine engine = new();
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Margin,
            OmsType = OmsType.Hedging,
            StartingBalances = [new Money(10_000_000m, Currencies.USDT)],
        });
        engine.AddData(TestData.RandomWalkBars(instrument, series, 300).Cast<IData>());
        if (otherStrategyHolds is { } side)
        {
            engine.AddStrategy(new Holder(new HolderConfig
            {
                StrategyId = new StrategyId(holder),
                CandleSeries = series,
                Side = side,
            }));
        }

        engine.AddStrategy(new EmaCross(new EmaCrossConfig
        {
            StrategyId = new StrategyId("EmaCross-001"),
            MarketKey = instrument.Id,
            CandleSeries = series,
        }));
        engine.Run();
        var result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return [.. result.Orders.Where(o => o.StrategyId.Value == "EmaCross-001").Select(o => (o.Side, o.Quantity))];
    }

    [Theory]
    [InlineData(OrderSide.Buy)]
    [InlineData(OrderSide.Sell)]
    public void Sample_trades_its_own_position_whatever_another_strategy_holds(OrderSide held)
    {
        var alone = SampleOrders(null);
        Assert.Contains(alone, o => o.Side == OrderSide.Buy);
        Assert.Contains(alone, o => o.Side == OrderSide.Sell);

        Assert.Equal(alone, SampleOrders(held));
    }

    [Fact]
    public void Sample_does_not_add_to_a_position_no_strategy_claimed() =>
        Assert.Empty(SampleOrders(OrderSide.Buy, StrategyId.External.Value));

    [Fact]
    public void Missing_sample_market_stays_idle_until_normal_shutdown() =>
        Assert.Empty(RunSample(false).Orders);

    [Fact]
    public void Community_run_output_is_validated_as_a_report_only_at_the_result_path()
    {
        const string result = "community/sample/result.json";
        string json = ReportWriter.ToJson(RunSample(true));
        ShippedExampleTests.CheckExample(result, json);
        Assert.Throws<JsonException>(() => ShippedExampleTests.CheckExample(result, """{"runId":"incomplete"}"""));
        Assert.Throws<JsonException>(() => ShippedExampleTests.CheckExample(result, json.Replace("\"fills\"", "\"lost\"", StringComparison.Ordinal)));
        Assert.Throws<JsonException>(() => ShippedExampleTests.CheckExample("community/sample/document.json", json));
    }

    [Fact]
    public void Community_reports_require_run_metadata_trade_counts_and_typed_rows()
    {
        const string result = "community/sample/result.json";
        var sample = JsonNode.Parse(ReportWriter.ToJson(RunSample(true)))!.AsObject();

        void Refuse(Action<JsonObject> change)
        {
            var corrupted = sample.DeepClone().AsObject();
            change(corrupted);
            Assert.Throws<JsonException>(() => ShippedExampleTests.CheckExample(result, corrupted.ToJsonString()));
        }

        foreach (string field in new[] { "moduleHostId", "runStarted", "runFinished", "backtestStart", "backtestEnd", "elapsedSeconds" })
        {
            Refuse(obj => obj.Remove(field));
        }

        Refuse(obj => obj["trades"] = new JsonObject());
        Refuse(obj => obj["trades"]!["winners"] = -1);
        Refuse(obj => obj["trades"]!["openPositions"] = int.MaxValue);
        foreach (var (table, field) in new[] { ("orders", "quantity"), ("fills", "commission"), ("positions", "marketKey"), ("accounts", "total") })
        {
            Refuse(obj => obj[table] = new JsonArray(new JsonObject()));
            Refuse(obj => obj[table]![0]!.AsObject().Remove(field));
        }

        // An idle run still has a complete report, with no orders, positions or fills.
        ShippedExampleTests.CheckExample(result, ReportWriter.ToJson(RunSample(false)));
    }
}
