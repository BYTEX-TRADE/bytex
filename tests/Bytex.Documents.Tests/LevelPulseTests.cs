using Bytex.Backtest;
using Bytex.Core.TradingRuntime;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: level.swing's newHigh/newLow and level.session's sessionStart are pulses - true on the bar that raised them.
// Both nodes raise the pulse when a bar arrives and only drop it when the node is next evaluated. A node that is not
// evaluated on the bar that raised it - a restored strategy replaying its warm-up, or a node in a phase that is not
// active - kept the pulse and published it on whatever later bar it was next evaluated on, firing whatever it fed.
public sealed class LevelPulseTests
{
    // A buy on a new swing high, with a strength of one bar on each side.
    private const string BuyOnNewSwingHigh = """
        {
          "schemaVersion": "2.0",
          "id": "swing-pulse",
          "name": "Buy a new swing high",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "swing", "type": "level.swing", "params": { "strength": 1 } },
            { "id": "session", "type": "level.session", "params": { "boundary": "00:00" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 } } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "swing:bars" },
            { "from": "bars:bars", "to": "session:bars" },
            { "from": "swing:newHigh", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    // The same buy, but the swing node only joins in once a five-bar timer has moved the strategy into "watch".
    private const string SwingInALaterPhase = """
        {
          "schemaVersion": "2.0",
          "id": "swing-pulse-phase",
          "name": "Watch for a new swing high later",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "timer", "type": "flow.timer", "params": { "everyBars": 5 } },
            { "id": "swing", "type": "level.swing", "params": { "strength": 1 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 } } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "swing:bars" },
            { "from": "swing:newHigh", "to": "buy:trigger" }
          ],
          "phases": [
            { "id": "wait", "name": "Wait", "nodes": [ "timer" ], "initial": true },
            { "id": "watch", "name": "Watch", "nodes": [ "swing" ] }
          ],
          "transitions": [
            { "from": "wait", "to": "watch", "on": "timer:tick" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static readonly Instrument _instrument = Fixtures.BtcUsdt();
    private static readonly CandleSeries _candleSeries = Fixtures.MinuteBars(_instrument);
    private static readonly UnixNanos _start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 2, 0, 0, 0, TimeSpan.Zero));

    /// <summary>One minute bar per high, closing a minute apart; each bar's low is ten under its high.</summary>
    private static List<Bar> Bars(int firstMinute, params decimal[] highs)
    {
        List<Bar> bars = [];
        for (int i = 0; i < highs.Length; i++)
        {
            UnixNanos ts = _start.AddNanos((firstMinute + i) * 60_000_000_000L);
            decimal high = highs[i];
            bars.Add(new Bar(_candleSeries, _instrument.MakePrice(high - 5m), _instrument.MakePrice(high), _instrument.MakePrice(high - 10m), _instrument.MakePrice(high - 5m), _instrument.MakeQuantity(1m), ts, ts));
        }

        return bars;
    }

    private static (BacktestResult Result, DocumentStrategy Strategy) Run(string document, IEnumerable<Bar> data, Func<DocumentStrategyConfig, DocumentStrategyConfig>? configure = null, IDictionary<string, byte[]>? state = null)
    {
        StrategyDocument doc = DocumentJson.Deserialize(document);
        Assert.True(new DocumentValidator().Validate(doc).IsValid);
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "pulse",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = state is not null, SaveState = false },
        });
        engine.AddInstrument(_instrument);
        engine.AddVenue(new SimulatedVenueConfig { Venue = Fixtures.Sim, AccountType = AccountType.Cash, StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)] });
        engine.AddData(data.Cast<IData>());
        DocumentStrategyConfig config = new() { Document = doc, StrategyId = new StrategyId("Doc-001") };
        DocumentStrategy strategy = new(configure?.Invoke(config) ?? config);
        engine.AddStrategy(strategy);
        if (state is not null)
        {
            engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, state);
        }

        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact(Skip = "BUG: #980 level.swing and level.session publish a pulse raised on a bar the node was not evaluated on")]
    public void A_restored_strategy_does_not_fire_on_pulses_its_warm_up_raised()
    {
        // The first run sees two rising bars: no pivot, no order. Its state is what the restart loads.
        (BacktestResult first, DocumentStrategy before) = Run(BuyOnNewSwingHigh, Bars(-600, 100m, 101m));
        Assert.Empty(first.Orders);

        // The warm-up history confirms a swing high of 110 on its last bar, and crosses a session boundary. The live bar
        // after it is lower than the bar before it, so it confirms no pivot, and it is in the same session as that bar.
        List<Bar> history = [.. Bars(-2, 90m, 91m), .. Bars(0, 100m, 110m, 105m)];
        List<Bar> live = Bars(3, 104m);
        (BacktestResult result, DocumentStrategy restarted) = Run(BuyOnNewSwingHigh, live, c => c with { WarmupBars = 5, WarmupHistory = history }, before.Save());

        Assert.Equal(5, restarted.Warmup[0].FromHistory);
        Assert.Equal(false, restarted.LastValues["swing:newHigh"]);
        Assert.Equal(false, restarted.LastValues["session:sessionStart"]);
        Assert.Empty(result.Orders);
    }

    [Fact(Skip = "BUG: #980 level.swing and level.session publish a pulse raised on a bar the node was not evaluated on")]
    public void A_swing_node_entering_its_phase_does_not_fire_on_a_pivot_from_before()
    {
        // A swing high of 110 is confirmed on the third bar; every bar after it is lower than the one before, so no pivot
        // follows. The timer moves the strategy into "watch" on the fifth bar, long after the pivot.
        List<Bar> bars = Bars(0, 100m, 110m, 105m, 104m, 103m, 102m, 101m, 100m, 99m);
        (BacktestResult result, DocumentStrategy strategy) = Run(SwingInALaterPhase, bars);

        Assert.Equal("watch", strategy.CurrentPhase);
        Assert.Equal(110m, strategy.LastValues["swing:high"]);
        Assert.Empty(result.Orders);
    }
}
