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

public sealed class MultiTimeframeNodeTests
{
    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static DocumentStrategy RunMultiTimeframe(
        string documentJson,
        int primaryMinutes,
        IReadOnlyList<(int Minute, decimal Close, decimal Volume)> secondaryBars)
    {
        StrategyDocument document = DocumentJson.Deserialize(documentJson);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries primary = Fixtures.MinuteBars(instrument);
        CandleSeries secondary = new(instrument.Id, new SamplingRule(5, SamplingMethod.Minute, PriceType.Last));

        List<IData> data = new();
        Dictionary<int, (decimal Close, decimal Volume)> htfByMinute = secondaryBars.ToDictionary(b => b.Minute, b => (b.Close, b.Volume));
        for (int minute = 1; minute <= primaryMinutes; minute++)
        {
            UnixNanos ts = Start.AddNanos(minute * UnixNanos.NanosPerMinute);
            if (htfByMinute.TryGetValue(minute, out (decimal Close, decimal Volume) htf))
            {
                Price p = instrument.MakePrice(htf.Close);
                data.Add(new Bar(secondary, p, p, p, p, instrument.MakeQuantity(htf.Volume), ts, ts));
            }

            Price m1Price = instrument.MakePrice(100m);
            data.Add(new Bar(primary, m1Price, m1Price, m1Price, m1Price, instrument.MakeQuantity(1m), ts, ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "mtf-nodes" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(data);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Mtf-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return strategy;
    }

    [Fact]
    public void Slope_on_secondary_series_samples_once_per_secondary_bar()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "mtf-slope",
              "name": "MTF Slope",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [
                { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
                { "ref": "htf", "instrument": "primary", "step": 5, "aggregation": "minute", "priceType": "last", "source": "provider" }
              ],
              "nodes": [
                { "id": "htfBars", "type": "data.bars", "params": { "candleSeries": "htf" } },
                { "id": "slope", "type": "ind.slope", "params": { "lookback": 2, "percent": false } },
                { "id": "cond", "type": "cond.compare", "params": { "op": "gt", "value": "5" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
              ],
              "edges": [
                { "from": "htfBars:close", "to": "slope:value" },
                { "from": "slope:value", "to": "cond:a" },
                { "from": "cond:out", "to": "buy:trigger" }
              ]
            }
            """;

        (int Minute, decimal Close, decimal Volume)[] htf = [(5, 100m, 1m), (10, 110m, 1m), (15, 120m, 1m)];

        // After 1 five-minute bar (8 one-minute bars), lookback=2 requires 3 five-minute bars so slope must not be ready.
        DocumentStrategy early = RunMultiTimeframe(json, primaryMinutes: 8, htf);
        Assert.False((bool)early.LastValues["slope:ready"]!);
        Assert.False(early.LastValues.ContainsKey("slope:value"));

        // After 3 five-minute bars [100, 110, 120] and two intervening 1m bars (minute 17),
        // slope = (120 - 100) / 2 = 10.
        DocumentStrategy settled = RunMultiTimeframe(json, primaryMinutes: 17, htf);
        Assert.True((bool)settled.LastValues["slope:ready"]!);
        Assert.Equal(10m, (decimal)settled.LastValues["slope:value"]!);
    }

    [Fact]
    public void ZScore_on_secondary_series_computes_over_secondary_bar_window()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "mtf-zscore",
              "name": "MTF ZScore",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [
                { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
                { "ref": "htf", "instrument": "primary", "step": 5, "aggregation": "minute", "priceType": "last", "source": "provider" }
              ],
              "nodes": [
                { "id": "htfBars", "type": "data.bars", "params": { "candleSeries": "htf" } },
                { "id": "zs", "type": "ind.zscore", "params": { "period": 3 } },
                { "id": "cond", "type": "cond.compare", "params": { "op": "gt", "value": "1" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
              ],
              "edges": [
                { "from": "htfBars:close", "to": "zs:value" },
                { "from": "zs:value", "to": "cond:a" },
                { "from": "cond:out", "to": "buy:trigger" }
              ]
            }
            """;

        (int Minute, decimal Close, decimal Volume)[] htf = [(5, 100m, 1m), (10, 110m, 1m), (15, 120m, 1m)];

        // After only 1 five-minute bar (8 one-minute bars), period=3 must not be ready.
        DocumentStrategy early = RunMultiTimeframe(json, primaryMinutes: 8, htf);
        Assert.False((bool)early.LastValues["zs:ready"]!);
        Assert.False(early.LastValues.ContainsKey("zs:value"));

        // Over [100, 110, 120]: mean = 110, population variance = 200 / 3, z = 10 / sqrt(200 / 3) = sqrt(1.5) ≈ 1.22474487.
        DocumentStrategy settled = RunMultiTimeframe(json, primaryMinutes: 17, htf);
        Assert.True((bool)settled.LastValues["zs:ready"]!);
        decimal actual = (decimal)settled.LastValues["zs:value"]!;
        Assert.InRange(actual, 1.2247m, 1.2248m);
    }

    [Fact]
    public void Divergence_on_secondary_series_detects_higher_timeframe_bullish_divergence()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "mtf-divergence",
              "name": "MTF Divergence",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [
                { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
                { "ref": "htf", "instrument": "primary", "step": 5, "aggregation": "minute", "priceType": "last", "source": "provider" }
              ],
              "nodes": [
                { "id": "htfBars", "type": "data.bars", "params": { "candleSeries": "htf" } },
                { "id": "div", "type": "cond.pattern.divergence", "params": { "type": "bullish", "lookback": 3 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
              ],
              "edges": [
                { "from": "htfBars:close", "to": "div:price" },
                { "from": "htfBars:volume", "to": "div:oscillator" },
                { "from": "div:out", "to": "buy:trigger" }
              ]
            }
            """;

        // 5m closes [100, 95, 90] -> 85 (< min 90); 5m oscillator [10, 15, 20] -> 12 (> min 10): bullish divergence on 4th 5m bar.
        (int Minute, decimal Close, decimal Volume)[] htf = [(5, 100m, 10m), (10, 95m, 15m), (15, 90m, 20m), (20, 85m, 12m)];

        DocumentStrategy atClose = RunMultiTimeframe(json, primaryMinutes: 20, htf);
        Assert.True((bool)atClose.LastValues["div:out"]!);

        DocumentStrategy heldInBar = RunMultiTimeframe(json, primaryMinutes: 22, htf);
        Assert.True((bool)heldInBar.LastValues["div:out"]!);
    }

    [Fact]
    public void HoldFor_on_secondary_series_counts_secondary_bars_not_primary_bars()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "mtf-holdfor",
              "name": "MTF HoldFor",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [
                { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" },
                { "ref": "htf", "instrument": "primary", "step": 5, "aggregation": "minute", "priceType": "last", "source": "provider" }
              ],
              "nodes": [
                { "id": "htfBars", "type": "data.bars", "params": { "candleSeries": "htf" } },
                { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": "100" } },
                { "id": "hold", "type": "cond.holdFor", "params": { "bars": 3 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
              ],
              "edges": [
                { "from": "htfBars:close", "to": "above:a" },
                { "from": "above:out", "to": "hold:in" },
                { "from": "hold:out", "to": "buy:trigger" }
              ]
            }
            """;

        (int Minute, decimal Close, decimal Volume)[] htf = [(5, 120m, 1m), (10, 125m, 1m), (15, 130m, 1m)];

        // After 1 five-minute bar (8 one-minute bars), count must be 1, not 4.
        DocumentStrategy afterOne = RunMultiTimeframe(json, primaryMinutes: 8, htf);
        Assert.Equal(1m, (decimal)afterOne.LastValues["hold:count"]!);
        Assert.False((bool)afterOne.LastValues["hold:out"]!);

        // After 3 five-minute bars (17 one-minute bars), count must be 3 and hold:out true.
        DocumentStrategy afterThree = RunMultiTimeframe(json, primaryMinutes: 17, htf);
        Assert.Equal(3m, (decimal)afterThree.LastValues["hold:count"]!);
        Assert.True((bool)afterThree.LastValues["hold:out"]!);
    }
}
