using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: the sweep over every node type only asks that a node publishes something. The numbers a strategy document gets
// from ind.tema are pinned here against values worked out by hand, so a node wired to the wrong indicator, period or
// output cannot pass.
public sealed class TemaNodeTests
{
    /// <summary>The shipped EMA cross with its fast average swapped for a TEMA of period 3.</summary>
    private static StrategyDocument Document()
    {
        StrategyDocument example = Fixtures.Example("ema-cross");
        NodeDef tema = new() { Id = "fast", Type = "ind.tema", Params = JsonSerializer.SerializeToElement(new { period = 3 }) };
        return example with { Nodes = [.. example.Nodes.Select(n => n.Id == tema.Id ? tema : n)] };
    }

    [Fact]
    public void Each_bar_publishes_the_hand_computed_value_once_the_node_is_ready()
    {
        // N = 3, alpha = 0.5
        // close 8 (seven times)  16    16    16     16
        // EMA1  8                12    14    15     15.5
        // EMA2  8                10    12    13.5   14.5
        // EMA3  8                9     10.5  12     13.25
        // TEMA  8                15    16.5  16.5   16.25
        decimal[] closes = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m, 16m, 16m, 16m];
        decimal?[] want = [null, null, 8m, 8m, 8m, 8m, 8m, 15m, 16.5m, 16.5m, 16.25m];

        StrategyDocument document = Document();
        Assert.True(new DocumentValidator().Validate(document).IsValid);
        Assert.Equal("20", NodeCatalog.Default.Find("ind.tema")!.Param("period")!.Default);

        for (int bars = 1; bars <= closes.Length; bars++)
        {
            IReadOnlyDictionary<string, object?> values = After(document, closes[..bars]);

            // The value stays unpublished until the third bar, so nothing downstream can act on a warm-up number.
            Assert.Equal(want[bars - 1].HasValue, values["fast:ready"]);
            Assert.Equal(want[bars - 1], values.GetValueOrDefault("fast:value"));
        }
    }

    /// <summary>What the document's nodes hold after a backtest over these closes and no more.</summary>
    private static IReadOnlyDictionary<string, object?> After(StrategyDocument document, decimal[] closes)
    {
        using NodeHarness candles = new();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "tema-node" });
        engine.AddInstrument(candles.Market);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(closes.Select((close, i) => candles.Candle(i + 1, close)).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        Assert.Equal(closes.Length, strategy.BarFrames);
        return strategy.LastValues;
    }
}
