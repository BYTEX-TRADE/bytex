using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

// "Enter on the third signal" counts signals that an order could have followed. A counter that also counted the replayed
// history stood at its target before the first live bar, so its "reached" never rose again and nothing was ever bought.
public sealed class CounterWarmupTests
{
    private const string Schedule = """
        {
          "schemaVersion": "2.0",
          "id": "counter-warmup",
          "name": "Buy on the third rise",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "trend", "type": "ind.sma", "params": { "period": 20 } },
            { "id": "up", "type": "cond.compare", "params": { "op": "gt", "value": "100" } },
            { "id": "third", "type": "flow.counter", "params": { "target": 3 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": false } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "trend:bars" },
            { "from": "bars:close", "to": "up:a" },
            { "from": "up:out", "to": "third:increment" },
            { "from": "third:reached", "to": "buy:trigger" }
          ]
        }
        """;

    // Each "101, 99" pair is one rise of the condition.
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(5)]
    public void Only_the_rises_after_warmup_are_counted(int risesInHistory)
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        decimal[] closes = [.. Enumerable.Repeat(new[] { 101m, 99m }, risesInHistory + 3).SelectMany(pair => pair)];
        Bar[] all = [.. closes.Select((close, i) =>
        {
            UnixNanos time = UnixNanos.FromSeconds(60L * (i + 1));
            Price price = instrument.MakePrice(close);
            return new Bar(candleSeries, price, price, price, price, instrument.MakeQuantity(1m), time, time);
        })];
        int warmupBars = 2 * risesInHistory;

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "counter-warmup" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(all.Skip(warmupBars).Cast<IData>());
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig
        {
            Document = DocumentJson.Deserialize(Schedule),
            StrategyId = new StrategyId("Doc-001"),
            WarmupHistory = [.. all.Take(warmupBars)],
        }));
        engine.Run();

        var order = Assert.Single(engine.Cache.Orders());
        Assert.Equal(all[warmupBars + 4].EventTime, order.CreatedTime);
    }
}
