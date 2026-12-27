using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Indicators;

namespace Bytex.Documents.Tests;

// Why: ind.cmf exposes the Chaikin money flow to strategy documents. What is worth pinning beyond the indicator's own
// tests is that the node really runs the engine indicator - publishes the same number on the same bars - says it is
// not ready while its window is still filling instead of publishing zeroes, and tells a chart its value is a bounded
// ratio (-1 to 1) so the line lands in the right pane.
public sealed class ChaikinMoneyFlowNodeTests
{
    private const string Subject = "cmf";

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void The_catalog_describes_the_node_its_parameters_and_its_bounded_output()
    {
        NodeTypeDescriptor descriptor = NodeCatalog.Default.Find("ind.cmf")!;

        Assert.Equal(NodeKind.Indicator, descriptor.Kind);
        Assert.Equal("CMF", descriptor.DisplayName);
        Assert.Equal("bars", descriptor.Input("bars")!.Name);
        Assert.True(descriptor.Input("bars")!.Required);
        Assert.Equal(ParamType.Int, descriptor.Param("period")!.Type);
        Assert.Equal("20", descriptor.Param("period")!.Default);

        PortSpec value = descriptor.Output("value")!;
        Assert.Equal(PortUnit.Ratio, value.Unit);
        Assert.Equal(-1m, value.Min);
        Assert.Equal(1m, value.Max);
        Assert.Equal(ValueKind.Bool, descriptor.Output("ready")!.Kind);
    }

    // Bars used by the run tests: the same five that walk the indicator through its worked example, a zero-range bar
    // that traded and a zero-range bar that did not.
    private static readonly (decimal High, decimal Low, decimal Close, decimal Volume)[] Given =
    [
        (12m, 8m, 11m, 3m),     // ((11-8)-(12-11))/4 = +0.5, x3 = +1.5
        (12m, 8m, 8m, 1m),      // -1, x1 = -1
        (10m, 6m, 10m, 2m),     // +1, x2 = +2
        (9m, 9m, 9m, 4m),       // zero range: signed volume 0, volume 4 still counts
        (9m, 9m, 9m, 0m),       // zero range and no volume
    ];

    private static StrategyDocument Document(int period) => new()
    {
        Id = "cmf-node",
        Name = "Chaikin money flow node",
        Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
        CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
        Nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = Subject, Type = "ind.cmf", Params = Json($$"""{ "period": {{period}} }""") },
            new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
            new NodeDef { Id = "entry", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
        ],
        Edges =
        [
            new EdgeDef { From = "bars:bars", To = $"{Subject}:bars" },
            new EdgeDef { From = $"{Subject}:value", To = "gate:a" },
            new EdgeDef { From = "gate:out", To = "entry:trigger" },
        ],
    };

    private static IReadOnlyList<Bar> Bars(Instrument instrument, CandleSeries candleSeries, int count)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = candleSeries.Spec.IntervalNanos;
        List<Bar> bars = new(count);
        for (int i = 0; i < count; i++)
        {
            (decimal high, decimal low, decimal close, decimal volume) = Given[i];
            ts = ts.AddNanos(interval);
            bars.Add(new Bar(candleSeries, instrument.MakePrice(close), instrument.MakePrice(high), instrument.MakePrice(low),
                instrument.MakePrice(close), instrument.MakeQuantity(volume), ts, ts));
        }

        return bars;
    }

    private static DocumentStrategy Run(StrategyDocument document, IReadOnlyList<Bar> bars)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "cmf-node" });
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
        return strategy;
    }

    private static decimal? Published(DocumentStrategy strategy)
    {
        if (!strategy.LastValues.TryGetValue(Subject + ":value", out object? published))
        {
            return null;
        }

        return published switch
        {
            decimal value => value,
            Price price => price.Value,
            _ => null,
        };
    }

    [Fact]
    public void Before_the_window_is_full_the_node_says_it_is_not_ready_and_publishes_no_value()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        StrategyDocument document = Document(period: 3);
        Assert.True(new DocumentValidator().Validate(document).IsValid);

        DocumentStrategy strategy = Run(document, Bars(instrument, candleSeries, count: 2));

        Assert.Null(Published(strategy));
        Assert.False(Assert.IsType<bool>(strategy.LastValues[Subject + ":ready"]));
    }

    [Theory]
    [InlineData(3, "0.4166666666666666666666666667")]  // (1.5 - 1 + 2) / (3 + 1 + 2) = 5/12
    [InlineData(4, "0.1428571428571428571428571429")]  // (-1 + 2 + 0) / (1 + 2 + 4) = 1/7: the zero-range bar adds volume only
    [InlineData(5, "0.3333333333333333333333333333")]  // (2 + 0 + 0) / (2 + 4 + 0) = 1/3: the empty bar leaves the window
    public void The_node_publishes_the_hand_computed_value_on_each_bar_the_window_fills(int count, string expected)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> bars = Bars(instrument, candleSeries, count);

        DocumentStrategy strategy = Run(Document(period: 3), bars);

        Assert.True(Assert.IsType<bool>(strategy.LastValues[Subject + ":ready"]));
        decimal? published = Published(strategy);
        Assert.NotNull(published);
        Assert.True(Math.Abs(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture) - published.Value) <= 1e-24m,
            $"expected {expected} but the node published {published}");

        // And it is the engine indicator's own number, not a second implementation living in the node.
        ChaikinMoneyFlow indicator = new(3);
        foreach (Bar bar in bars)
        {
            indicator.Update(bar);
        }

        Assert.Equal(indicator.Value, published);
    }

    [Fact]
    public void A_zero_volume_window_publishes_zero_and_still_says_it_is_ready()
    {
        // Two bars with no volume: there is a value to publish (nothing was bought or sold -> 0), not a missing one.
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = candleSeries.Spec.IntervalNanos;
        List<Bar> bars = [];
        for (int i = 0; i < 2; i++)
        {
            ts = ts.AddNanos(interval);
            bars.Add(new Bar(candleSeries, instrument.MakePrice(9m), instrument.MakePrice(10m), instrument.MakePrice(8m),
                instrument.MakePrice(9m), instrument.MakeQuantity(0m), ts, ts));
        }

        DocumentStrategy strategy = Run(Document(period: 2), bars);

        Assert.True(Assert.IsType<bool>(strategy.LastValues[Subject + ":ready"]));
        Assert.Equal(0m, Published(strategy));
    }

    [Fact]
    public void On_a_random_walk_the_node_publishes_the_variables_the_engine_indicator_computes()
    {
        // Six periods over eighty seeded random-walk bars: varied ranges, volumes and close positions.
        const int period = 6;
        const int count = 80;
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        IReadOnlyList<Bar> bars = Fixtures.RandomWalkBars(instrument, candleSeries, count);

        DocumentStrategy strategy = Run(Document(period), bars);

        ChaikinMoneyFlow indicator = new(period);
        foreach (Bar bar in bars)
        {
            indicator.Update(bar);
        }

        Assert.True(indicator.IsInitialized);
        Assert.True(Assert.IsType<bool>(strategy.LastValues[Subject + ":ready"]));
        Assert.Equal(indicator.Value, Published(strategy));
    }
}
