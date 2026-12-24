using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: warm-up replays history so that indicators are ready, and places nothing. A one-shot condition that was true
// anywhere in that history was spent there, on a bar no order could come from, so the strategy ran for ever without
// taking its one entry. The shot belongs to the live run; a level already up when it starts is still not chased.
public sealed class OnceAfterWarmupTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "once-after-warmup",
          "name": "One entry above 100",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": 100 } },
            { "id": "once", "type": "cond.once" },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 }, "onlyWhenFlat": false } }
          ],
          "edges": [
            { "from": "bars:close", "to": "above:a" },
            { "from": "above:out", "to": "once:in" },
            { "from": "once:out", "to": "buy:trigger" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static readonly Instrument _instrument = Fixtures.BtcUsdt();
    private static readonly CandleSeries _candleSeries = Fixtures.MinuteBars(_instrument);

    [Fact]
    public void A_signal_seen_only_in_the_warm_up_does_not_use_up_the_live_shot()
    {
        // Up and down again before the start, then a fresh rise on the second live bar and another on the fourth.
        Assert.Equal([2], EntryBars(history: [99m, 101m, 99m], live: [99m, 101m, 99m, 101m]));
    }

    [Fact]
    public void A_signal_already_on_at_the_start_is_not_chased_and_the_next_rise_is_the_one_taken()
    {
        Assert.Equal([3], EntryBars(history: [99m, 101m, 101m], live: [101m, 99m, 101m, 99m, 101m]));
        Assert.Equal([3], EntryBars(history: [99m, 99m, 101m], live: [101m, 99m, 101m, 99m, 101m]));
    }

    [Fact]
    public void Without_a_warm_up_the_first_true_is_taken_and_no_other()
    {
        Assert.Equal([1], EntryBars(history: [], live: [101m, 99m, 101m]));
    }

    /// <summary>The live bars, counted from one, on which the document sent an order.</summary>
    private static IReadOnlyList<int> EntryBars(decimal[] history, decimal[] live)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        Assert.True(new DocumentValidator().Validate(document).IsValid);
        Bar[] bars = [.. history.Concat(live).Select((close, i) => Candle(i + 1, close))];
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "once" });
        engine.AddInstrument(_instrument);
        engine.AddVenue(new SimulatedVenueConfig { Venue = Fixtures.Sim, AccountType = AccountType.Cash, StartingBalances = [new Money(1_000_000m, Currencies.USDT)] });
        engine.AddData(bars.Skip(history.Length).Cast<IData>());
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig
        {
            Document = document,
            StrategyId = new StrategyId("Doc-001"),
            WarmupBars = history.Length,
            WarmupHistory = history.Length == 0 ? null : bars.Take(history.Length).ToList(),
        }));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return [.. result.Orders.Select(o => Array.FindIndex(bars, b => b.EventTime == o.CreatedTime) - history.Length + 1)];
    }

    private static Bar Candle(int minute, decimal close)
    {
        UnixNanos time = UnixNanos.FromSeconds(1_735_689_600L + (60L * minute));
        Price price = _instrument.MakePrice(close);
        return new Bar(_candleSeries, price, price, price, price, _instrument.MakeQuantity(100m), time, time);
    }
}
