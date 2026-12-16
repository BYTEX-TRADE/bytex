using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: the bands are meant to say how far price usually strays from VWAP, so that "price is two bands above VWAP"
// means something. Measured as the spread of the deviations around their own average instead, a market that sits
// steadily on one side of VWAP has bands of almost no width, and every bar of it reads as an extreme.
public sealed class VwapBandsNodeTests
{
    private const string Nodes = """
        { "id": "bands", "type": "level.vwapBands", "params": { "k": "1", "period": 4 } },
        { "id": "never", "type": "cond.compare", "params": { "op": "lt", "value": "0" } },
        { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
        """;

    private const string Edges = """
        { "from": "bars:bars", "to": "bands:bars" },
        { "from": "bars:close", "to": "never:a" }, { "from": "never:out", "to": "buy:trigger" }
        """;

    private static readonly UnixNanos _start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private const long Minute = 60_000_000_000L;

    private static Bar Bar(int minute, decimal open, decimal high, decimal low, decimal close, decimal volume = 10m)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        UnixNanos ts = _start.AddNanos((minute + 1) * Minute);
        return new Bar(Fixtures.MinuteBars(instrument), instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close),
            instrument.MakeQuantity(volume), ts, ts);
    }

    private static Bar Flat(int minute, decimal price, decimal volume = 10m) => Bar(minute, price, price, price, price, volume);

    /// <summary>The document runs over exactly the bars given, so every number a test expects can be worked out by hand.</summary>
    private static (BacktestResult Result, DocumentStrategy Strategy) Run(string nodes, string edges, IEnumerable<Bar> bars)
    {
        StrategyDocument document = DocumentJson.Deserialize("""
            {
              "schemaVersion": "2.0",
              "id": "vwap-bands",
              "name": "vwap-bands",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [ { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } }, NODES ],
              "edges": [ EDGES ],
              "repeat": { "enabled": true }
            }
            """.Replace("NODES", nodes, StringComparison.Ordinal).Replace("EDGES", edges, StringComparison.Ordinal));
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Blocks.Select(b => b.ToString())));

        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "vwap-bands" });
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
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void A_band_is_the_deviation_of_price_from_vwap()
    {
        // One heavy bar at 100 anchors the day's VWAP; four light bars at 110 then sit about 10 above it. All five
        // bars have high = low = close, so each bar's typical price is its close.
        (_, DocumentStrategy strategy) = Run(Nodes, Edges, [Flat(0, 100m, 1000m), Flat(1, 110m, 1m), Flat(2, 110m, 1m), Flat(3, 110m, 1m), Flat(4, 110m, 1m)]);

        // By hand: after the i-th light bar VWAP is (100 x 1000 + 110 x i) / (1000 + i), and that bar sits 110 minus
        // that above it. One standard deviation of price around VWAP over the four-bar window is the root of the mean
        // of the squared deviations - about 9.975 here, as every one of the four is within 0.04 of 9.97.
        decimal meanSquare = 0m;
        for (int i = 1; i <= 4; i++)
        {
            decimal deviation = 110m - ((100m * 1000m) + (110m * i)) / (1000m + i);
            meanSquare += deviation * deviation / 4m;
        }

        decimal vwap = (decimal)strategy.LastValues["bands:vwap"]!;
        decimal upper = (decimal)strategy.LastValues["bands:upper"]!;
        decimal lower = (decimal)strategy.LastValues["bands:lower"]!;

        Assert.Equal(((100m * 1000m) + (110m * 4m)) / 1004m, vwap, 20);
        Assert.Equal(meanSquare, (upper - vwap) * (upper - vwap), 10);
        Assert.Equal(meanSquare, (vwap - lower) * (vwap - lower), 10);
        Assert.True(upper > 109m, $"a price that has sat about 10 above VWAP for the whole window is outside a one-band channel of {upper - vwap:0.####}");
    }
}
