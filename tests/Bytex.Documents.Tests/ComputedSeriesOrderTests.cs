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

// Why: bars built from ticks that close at the same moment were delivered in the order the series were declared, so
// the primary series, declared first, ran the frame before the slower series had closed and read its previous bar.
public sealed class ComputedSeriesOrderTests
{
    [Theory]
    [InlineData(5, "minute")]
    [InlineData(5, "tick")]
    public void A_frame_reads_the_slower_series_bar_that_closes_with_it(int step, string aggregation)
    {
        CurrencyPair instrument = Fixtures.BtcUsdt();
        string document = $$"""
            {
              "schemaVersion": "2.0",
              "id": "computed-order",
              "name": "Two computed series",
              "instruments": [ { "ref": "primary", "marketKey": "{{instrument.Id}}" } ],
              "candleSeriesDefinitions": [
                { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "{{aggregation}}", "priceType": "last", "source": "computed" },
                { "ref": "slow", "instrument": "primary", "step": {{step}}, "aggregation": "{{aggregation}}", "priceType": "last", "source": "computed" }
              ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "slow", "type": "data.bars", "params": { "candleSeries": "slow" } },
                { "id": "up", "type": "cond.compare", "params": { "op": "gt", "value": "100" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": true, "sizing": { "mode": "fixed", "value": 0.01 } } }
              ],
              "edges": [
                { "from": "slow:close", "to": "up:a" },
                { "from": "up:out", "to": "buy:trigger" }
              ]
            }
            """;

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "computed-order" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
        });

        // One trade a minute, on the half minute: 95 for the first ten minutes and 105 after. The slow bar covering
        // minutes 10 to 15 (or trades 11 to 15) is the first to close above 100.
        engine.AddData(Enumerable.Range(0, 20).Select(minute =>
        {
            UnixNanos time = UnixNanos.FromSeconds((60L * minute) + 30L);
            return (IData)new TradeTick(instrument.Id, instrument.MakePrice(minute < 10 ? 95m : 105m), instrument.MakeQuantity(1m),
                AggressorSide.Buyer, new TradeId($"T-{minute}"), time, time);
        }));
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = DocumentJson.Deserialize(document), StrategyId = new StrategyId("Doc-001") }));
        engine.Run();

        UnixNanos fifthSlowTradeClose = aggregation == "minute" ? UnixNanos.FromSeconds(15 * 60) : UnixNanos.FromSeconds((60L * 14) + 30L);
        Assert.Equal(fifthSlowTradeClose, Assert.Single(engine.TradingRuntime.Cache.Orders()).CreatedTime);
    }
}
