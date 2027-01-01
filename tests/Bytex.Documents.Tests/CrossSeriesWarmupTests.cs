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

// Why: warm-up asked for history per node, on the one series that node takes its clock from. A node that combines two
// series left the second one cold, and a primary series that no windowed node reads was never replayed at all.
public sealed class CrossSeriesWarmupTests
{
    private static readonly Instrument _btc = Fixtures.BtcUsdt();
    private static readonly Instrument _eth = new CurrencyPair(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("ETHUSDT"), Fixtures.Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.ETH,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
    });

    private static DocumentStrategy RunSandbox(string document, IReadOnlyList<Bar> primary, IReadOnlyList<Bar> other, UnixNanos start, UnixNanos end, out BacktestResult result)
    {
        StrategyDocument doc = DocumentJson.Deserialize(document);
        Assert.True(new DocumentValidator().Validate(doc).IsValid);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "cross-series" });
        engine.AddInstrument(_btc);
        engine.AddInstrument(_eth);
        engine.AddVenue(new SimulatedVenueConfig { Venue = Fixtures.Sim, AccountType = AccountType.Cash, StartingBalances = [new Money(1_000_000m, Currencies.USDT)] });
        engine.AddData(primary.Concat(other).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc, StrategyId = new StrategyId("Doc-001"), Environment = TradingEnvironment.Sandbox });
        engine.AddStrategy(strategy);
        engine.Run(start, end);
        result = engine.GetResult();
        return strategy;
    }

    [Theory]
    [InlineData("first", "second")]
    [InlineData("second", "first")]
    public void Every_series_a_windowed_node_reads_is_warmed(string left, string right)
    {
        CandleSeries btc = Fixtures.MinuteBars(_btc);
        CandleSeries eth = Fixtures.MinuteBars(_eth);
        IReadOnlyList<Bar> primary = Fixtures.RandomWalkBars(_btc, btc, 100);
        IReadOnlyList<Bar> other = Fixtures.RandomWalkBars(_eth, eth, 100, 3_000m, seed: 11);
        string document = $$"""
            {
              "schemaVersion": "2.0",
              "id": "spread",
              "name": "Spread",
              "instruments": [ { "ref": "a", "marketKey": "bx-market:v2/SIM/BTCUSDT" }, { "ref": "b", "marketKey": "bx-market:v2/SIM/ETHUSDT" } ],
              "candleSeriesDefinitions": [
                { "ref": "first", "instrument": "a", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
                { "ref": "second", "instrument": "b", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" }
              ],
              "nodes": [
                { "id": "first", "type": "data.bars", "params": { "candleSeries": "first" } },
                { "id": "second", "type": "data.bars", "params": { "candleSeries": "second" } },
                { "id": "spread", "type": "ind.math", "params": { "op": "subtract" } },
                { "id": "z", "type": "ind.zscore", "params": { "period": 20 } },
                { "id": "cheap", "type": "cond.compare", "params": { "op": "lt", "value": -100 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 } } }
              ],
              "edges": [
                { "from": "{{left}}:close", "to": "spread:a" },
                { "from": "{{right}}:close", "to": "spread:b" },
                { "from": "spread:value", "to": "z:value" },
                { "from": "z:value", "to": "cheap:a" },
                { "from": "cheap:out", "to": "buy:trigger" }
              ],
              "repeat": { "enabled": true }
            }
            """;

        // One live bar of each series: the z-score has to be there on it.
        DocumentStrategy strategy = RunSandbox(document, primary, other, primary[60].EventTime, primary[60].EventTime, out BacktestResult result);

        Assert.Empty(result.FaultedStrategies);
        Assert.All(strategy.Warmup, w => Assert.True(w.FromHistory >= 21, $"{w.CandleSeries}: {w.FromHistory}"));
        Assert.Equal(true, strategy.LastValues["z:ready"]);
    }

    // Twenty hourly samples of a difference with a minute series need twenty hours of minutes, more than one request's usual cap.
    [Fact]
    public void A_faster_series_is_warmed_over_the_whole_window()
    {
        CandleSeries hour = new(_btc.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        CandleSeries minute = Fixtures.MinuteBars(_eth);
        IReadOnlyList<Bar> primary = Fixtures.RandomWalkBars(_btc, hour, 30);
        IReadOnlyList<Bar> other = Fixtures.RandomWalkBars(_eth, minute, 1_800, 3_000m, seed: 11);
        const string document = """
            {
              "schemaVersion": "2.0",
              "id": "spread-mixed",
              "name": "Spread on two clocks",
              "instruments": [ { "ref": "a", "marketKey": "bx-market:v2/SIM/BTCUSDT" }, { "ref": "b", "marketKey": "bx-market:v2/SIM/ETHUSDT" } ],
              "candleSeriesDefinitions": [
                { "ref": "first", "instrument": "a", "step": 1, "aggregation": "hour", "priceType": "last", "source": "provider" },
                { "ref": "second", "instrument": "b", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" }
              ],
              "nodes": [
                { "id": "first", "type": "data.bars", "params": { "candleSeries": "first" } },
                { "id": "second", "type": "data.bars", "params": { "candleSeries": "second" } },
                { "id": "spread", "type": "ind.math", "params": { "op": "subtract" } },
                { "id": "z", "type": "ind.zscore", "params": { "period": 20 } },
                { "id": "cheap", "type": "cond.compare", "params": { "op": "lt", "value": -100 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 } } }
              ],
              "edges": [
                { "from": "first:close", "to": "spread:a" },
                { "from": "second:close", "to": "spread:b" },
                { "from": "spread:value", "to": "z:value" },
                { "from": "z:value", "to": "cheap:a" },
                { "from": "cheap:out", "to": "buy:trigger" }
              ],
              "repeat": { "enabled": true }
            }
            """;

        DocumentStrategy strategy = RunSandbox(document, primary, other, primary[25].EventTime, primary[25].EventTime, out BacktestResult result);

        Assert.Empty(result.FaultedStrategies);
        Assert.Equal(true, strategy.LastValues["z:ready"]);
    }

    [Fact]
    public void A_primary_series_that_no_window_reads_still_primes_the_conditions()
    {
        CandleSeries minute = Fixtures.MinuteBars(_btc);
        CandleSeries five = new(_btc.Id, new SamplingRule(5, SamplingMethod.Minute, PriceType.Last));
        IReadOnlyList<Bar> primary = Fixtures.RandomWalkBars(_btc, minute, 200);
        IReadOnlyList<Bar> slow = Fixtures.RandomWalkBars(_btc, five, 40);
        const string document = """
            {
              "schemaVersion": "2.0",
              "id": "trend-filter",
              "name": "Trend filter",
              "instruments": [ { "ref": "a", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [
                { "ref": "main", "instrument": "a", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
                { "ref": "slow", "instrument": "a", "step": 5, "aggregation": "minute", "priceType": "last", "source": "provider" }
              ],
              "nodes": [
                { "id": "slow", "type": "data.bars", "params": { "candleSeries": "slow" } },
                { "id": "ema", "type": "ind.ema", "params": { "period": 5 } },
                { "id": "trend", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.05 } } }
              ],
              "edges": [
                { "from": "slow:bars", "to": "ema:bars" },
                { "from": "ema:value", "to": "trend:a" },
                { "from": "trend:out", "to": "buy:trigger" }
              ],
              "repeat": { "enabled": true }
            }
            """;

        DocumentStrategy strategy = RunSandbox(document, primary, slow, primary[152].EventTime, primary[162].EventTime, out BacktestResult result);

        // The condition was already true before the start, so it is not an edge to trade on.
        Assert.Empty(result.FaultedStrategies);
        Assert.Empty(result.Orders);
        Assert.True(strategy.Warmup[0].FromHistory > 0);
    }
}
