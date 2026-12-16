using System.Globalization;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: level.round computes the nearest round prices below and above an input price at a configured step.
// Dividing price by step in decimal arithmetic rounds quotients that sit just below an integer up to that integer,
// shifting both below and above up by a full step so below exceeds the input price itself.
public sealed class RoundNodeTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Num(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static (decimal Price, decimal Below, decimal Above, bool InBand) RunWithBars(
        IReadOnlyList<Bar> bars,
        IReadOnlyList<NodeDef> extraNodes,
        IReadOnlyList<EdgeDef> extraEdges,
        string pricePort,
        decimal step)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        List<NodeDef> nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
            new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
            .. extraNodes,
            new NodeDef { Id = "round", Type = "level.round", Params = Json($$"""{ "step": "{{Num(step)}}" }""") },
            new NodeDef { Id = "band", Type = "cond.inBand", Params = Json("""{ "inclusive": true }""") },
        ];
        List<EdgeDef> edges =
        [
            new EdgeDef { From = "bars:close", To = "gate:a" },
            new EdgeDef { From = "gate:out", To = "entry:trigger" },
            .. extraEdges,
            new EdgeDef { From = pricePort, To = "round:price" },
            new EdgeDef { From = pricePort, To = "band:value" },
            new EdgeDef { From = "round:below", To = "band:lower" },
            new EdgeDef { From = "round:above", To = "band:upper" },
        ];

        StrategyDocument document = new()
        {
            Id = "round-node-test",
            Name = "Round node arithmetic check",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = instrument.Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes = nodes,
            Edges = edges,
        };

        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "round-node" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        decimal ReadDec(string key) => strategy.LastValues[key] switch
        {
            decimal d => d,
            Price p => p.Value,
            object other => throw new InvalidOperationException($"Unexpected value type for {key}: {other.GetType().Name}"),
            null => throw new InvalidOperationException($"Missing value for {key}"),
        };

        return (
            ReadDec(pricePort),
            ReadDec("round:below"),
            ReadDec("round:above"),
            Assert.IsType<bool>(strategy.LastValues["band:out"]));
    }

    private static IReadOnlyList<Bar> ConstantBars(decimal open, decimal high, decimal low, decimal close, int count = 3)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = series.Spec.IntervalNanos;
        List<Bar> bars = new(count);
        for (int i = 0; i < count; i++)
        {
            ts = ts.AddNanos(interval);
            bars.Add(new Bar(
                series,
                instrument.MakePrice(open),
                instrument.MakePrice(high),
                instrument.MakePrice(low),
                instrument.MakePrice(close),
                instrument.MakeQuantity(1m),
                ts,
                ts));
        }

        return bars;
    }

    [Fact]
    public void Positive_price_just_below_a_step_multiple_stays_between_below_and_above()
    {
        // Typical price of (101 + 100 + 100) / 3 = 100.33333333333333333333333333;
        // multiplied by 3 in ind.math yields 300.99999999999999999999999999 < 301.
        // With step = 301, exact bounds are below = 0 and above = 301.
        IReadOnlyList<Bar> bars = ConstantBars(open: 100m, high: 101m, low: 100m, close: 100m);
        (decimal price, decimal below, decimal above, bool inBand) = RunWithBars(
            bars,
            [new NodeDef { Id = "scaled", Type = "ind.math", Params = Json("""{ "op": "multiply", "value": "3" }""") }],
            [new EdgeDef { From = "bars:typical", To = "scaled:a" }],
            "scaled:value",
            step: 301m);

        Assert.True(price < 301m, $"Expected price < 301, got {price}");
        Assert.Equal(0m, below);
        Assert.Equal(301m, above);
        Assert.True(inBand);
    }

    [Fact]
    public void Converging_ema_just_below_a_round_level_does_not_jump_past_the_level()
    {
        // Start at 490 then hold at 500 so EMA(2) converges to 499.99999999999999999999999998 < 500 on bar 57.
        // With step = 500, below must remain 0 and above must remain 500 while EMA < 500.
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = series.Spec.IntervalNanos;
        List<Bar> bars = new();
        for (int i = 0; i < 57; i++)
        {
            decimal px = i == 0 ? 490m : 500m;
            ts = ts.AddNanos(interval);
            bars.Add(new Bar(
                series,
                instrument.MakePrice(px),
                instrument.MakePrice(px),
                instrument.MakePrice(px),
                instrument.MakePrice(px),
                instrument.MakeQuantity(1m),
                ts,
                ts));
        }

        (decimal price, decimal below, decimal above, bool inBand) = RunWithBars(
            bars,
            [new NodeDef { Id = "ema", Type = "ind.ema", Params = Json("""{ "period": 2 }""") }],
            [new EdgeDef { From = "bars:bars", To = "ema:bars" }],
            "ema:value",
            step: 500m);

        Assert.True(price < 500m, $"Expected EMA < 500, got {price}");
        Assert.Equal(0m, below);
        Assert.Equal(500m, above);
        Assert.True(inBand);
    }

    [Fact]
    public void Positive_multi_step_price_just_below_a_round_number_brackets_accurately()
    {
        // (400 / 3) * 3 = 399.99999999999999999999999999 < 400.
        // At step = 50, exact brackets are below = 350 and above = 400.
        IReadOnlyList<Bar> bars = ConstantBars(open: 400m, high: 400m, low: 400m, close: 400m);
        (decimal price, decimal below, decimal above, bool inBand) = RunWithBars(
            bars,
            [
                new NodeDef { Id = "div", Type = "ind.math", Params = Json("""{ "op": "divide", "value": "3" }""") },
                new NodeDef { Id = "mul", Type = "ind.math", Params = Json("""{ "op": "multiply", "value": "3" }""") },
            ],
            [
                new EdgeDef { From = "bars:close", To = "div:a" },
                new EdgeDef { From = "div:value", To = "mul:a" },
            ],
            "mul:value",
            step: 50m);

        Assert.True(price < 400m, $"Expected price < 400, got {price}");
        Assert.Equal(350m, below);
        Assert.Equal(400m, above);
        Assert.True(inBand);
    }

    [Fact]
    public void Negative_price_just_below_a_step_multiple_brackets_accurately()
    {
        // Compute -400 - (400 - (400 / 3) * 3) = -400.00000000000000000000000001 < -400.
        // At step = 50, exact brackets are below = -450 and above = -400.
        IReadOnlyList<Bar> bars = ConstantBars(open: 400m, high: 400m, low: 400m, close: 400m);
        (decimal price, decimal below, decimal above, bool inBand) = RunWithBars(
            bars,
            [
                new NodeDef { Id = "div", Type = "ind.math", Params = Json("""{ "op": "divide", "value": "3" }""") },
                new NodeDef { Id = "mul", Type = "ind.math", Params = Json("""{ "op": "multiply", "value": "3" }""") },
                new NodeDef { Id = "neg400", Type = "ind.math", Params = Json("""{ "op": "multiply", "value": "-1" }""") },
                new NodeDef { Id = "eps", Type = "ind.math", Params = Json("""{ "op": "subtract" }""") },
                new NodeDef { Id = "negPrice", Type = "ind.math", Params = Json("""{ "op": "subtract" }""") },
            ],
            [
                new EdgeDef { From = "bars:close", To = "div:a" },
                new EdgeDef { From = "div:value", To = "mul:a" },
                new EdgeDef { From = "bars:close", To = "neg400:a" },
                new EdgeDef { From = "bars:close", To = "eps:a" },
                new EdgeDef { From = "mul:value", To = "eps:b" },
                new EdgeDef { From = "neg400:value", To = "negPrice:a" },
                new EdgeDef { From = "eps:value", To = "negPrice:b" },
            ],
            "negPrice:value",
            step: 50m);

        Assert.True(price < -400m, $"Expected price < -400, got {price}");
        Assert.Equal(-450m, below);
        Assert.Equal(-400m, above);
        Assert.True(inBand);
    }

    [Theory]
    [InlineData(50000, 1000, 50000, 51000)]
    [InlineData(50250, 1000, 50000, 51000)]
    [InlineData(10.35, 0.25, 10.25, 10.50)]
    [InlineData(-50, 50, -50, 0)]
    [InlineData(-75, 50, -100, -50)]
    public void Exact_multiples_and_interior_prices_keep_expected_round_bounds(decimal input, decimal step, decimal expectedBelow, decimal expectedAbove)
    {
        IReadOnlyList<Bar> bars = ConstantBars(open: 100m, high: 100m, low: 100m, close: 100m);
        (_, decimal below, decimal above, bool inBand) = RunWithBars(
            bars,
            [new NodeDef { Id = "val", Type = "ind.math", Params = Json($$"""{ "op": "add", "value": "{{Num(input - 100m)}}" }""") }],
            [new EdgeDef { From = "bars:close", To = "val:a" }],
            "val:value",
            step: step);

        Assert.Equal(expectedBelow, below);
        Assert.Equal(expectedAbove, above);
        Assert.True(inBand);
    }
}
