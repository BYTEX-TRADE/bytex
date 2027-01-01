using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: a stop the venue refuses makes risk.exit close the position instead. The close is sized to what had filled by
// then, and an entry that is still working can fill more behind it. What arrives afterwards has neither a stop nor a
// close unless the node asks for one, and the rest of the entry should not go on buying into a position being closed.
public sealed class ExitRefusedStopPartialEntryTests
{
    // The stop sits half a point under the fill, and the market is a point wide, so the venue refuses it as already
    // through the market.
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "refused-stop-partial-entry",
          "name": "Refused stop on a partial entry",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "clock", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "limit", "offset": { "unit": "price", "value": "0" }, "sizing": { "mode": "fixed", "value": "1" } } },
            { "id": "protect", "type": "risk.exit", "params": {
                "stop": { "anchor": "entry", "offset": { "unit": "price", "value": "0.5" } },
                "target": { "unit": "none" },
                "trail": { "enabled": false }
              } }
          ],
          "edges": [
            { "from": "clock:tick", "to": "buy:trigger" },
            { "from": "bars:close", "to": "buy:price" },
            { "from": "buy:position", "to": "protect:position" }
          ]
        }
        """;

    [Theory]
    [InlineData(122.5, 1.0)] // offered before the entry's cancel can arrive: it fills, and has to be closed too
    [InlineData(126.0, 0.4)] // offered after: the entry has been cancelled
    public void Nothing_the_entry_buys_is_left_open_after_the_stop_was_refused(double second, double bought)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));

        Instrument instrument = Fixtures.BtcUsdt();
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "refused-stop" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            // Orders take a second and a half to arrive, which is what leaves a close working while the entry fills.
            LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(1500)),
        });
        CandleSeries minutes = Fixtures.MinuteBars(instrument);
        engine.AddData(
        [
            Frame(minutes, instrument, 60, 100m), // the entry is placed
            Quote(instrument, 62, ask: 101m, askSize: 1m), // it arrives above the market
            Quote(instrument, 63, ask: 100m, askSize: 0.4m), // part of it fills
            Frame(minutes, instrument, 120, 99m), // the stop at 99.50 is sent into a market already at 99
            Quote(instrument, 122, ask: 101m, askSize: 1m), // it is refused, and a close is sent for what has filled
            Quote(instrument, second, ask: second == 122.5 ? 100m : 101m, askSize: 0.6m),
            Quote(instrument, 126.5, ask: 100m, askSize: 0.6m),
            Quote(instrument, 128, ask: 101m, askSize: 1m),
            Frame(minutes, instrument, 180, 99m),
            Quote(instrument, 182, ask: 101m, askSize: 1m),
            Frame(minutes, instrument, 240, 99m),
            Quote(instrument, 242, ask: 101m, askSize: 1m),
        ]);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);

        engine.Run(streaming: true);

        var orders = engine.Cache.Orders();
        Assert.Contains(orders.SelectMany(o => o.Events), e => e is OrderRejected);
        Assert.Equal((decimal)bought, orders.Single(o => !o.IsReduceOnly).FilledQuantity.Value);
        Assert.Equal((decimal)bought, orders.Where(o => o.IsReduceOnly).Sum(o => o.FilledQuantity.Value));
        Assert.Empty(engine.Cache.PositionsOpen());
        Assert.DoesNotContain(orders, o => !o.IsClosed);
        engine.End();
    }

    private static Bar Frame(CandleSeries minutes, Instrument instrument, long second, decimal price) =>
        new(minutes, instrument.MakePrice(price), instrument.MakePrice(price), instrument.MakePrice(price), instrument.MakePrice(price),
            instrument.MakeQuantity(0m), Seconds(second), Seconds(second));

    private static UnixNanos Seconds(double second) => new(1_735_689_600_000_000_000L + (long)(second * 1_000) * 1_000_000L);

    private static QuoteTick Quote(Instrument instrument, double second, decimal ask, decimal askSize) =>
        new(instrument.Id, instrument.MakePrice(99m), instrument.MakePrice(ask), instrument.MakeQuantity(5m), instrument.MakeQuantity(askSize),
            Seconds(second), Seconds(second));
}
