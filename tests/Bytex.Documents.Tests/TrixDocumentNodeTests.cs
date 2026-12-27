using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

public class TrixDocumentNodeTests
{
    [Fact]
    public void Ind_trix_node_matches_the_official_numerical_spec_inside_a_document_run()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        StrategyDocument document = new()
        {
            Id = "trix-parity-check",
            Name = "TRIX parity check",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = instrument.Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "trix", Type = "ind.trix", Params = Json("""{ "period": 3 }""") },
                new NodeDef { Id = "gate", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "10" }""") },
                new NodeDef { Id = "buy", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true }""") },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "trix:bars" },
                new EdgeDef { From = "trix:value", To = "gate:a" },
                new EdgeDef { From = "gate:out", To = "buy:trigger" },
            ],
        };

        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));

        CandleSeries series = Fixtures.MinuteBars(instrument);
        decimal[] closes = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m];
        List<IData> bars = [];
        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 1, 0, TimeSpan.Zero));
        for (int i = 0; i < closes.Length; i++)
        {
            Price px = instrument.MakePrice(closes[i]);
            UnixNanos ts = start.AddNanos(i * UnixNanos.NanosPerMinute);
            bars.Add(new Bar(series, px, px, px, px, instrument.MakeQuantity(10m), ts, ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Id.Venue,
            AccountType = Bytex.Core.Model.AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(bars);
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            StrategyId = new Bytex.Core.Model.Identifiers.StrategyId("TrixDoc-001"),
            Document = document,
        });
        engine.AddStrategy(strategy);
        engine.Run();

        Assert.True(strategy.LastValues.TryGetValue("trix:value", out object? rawValue));
        Assert.Equal(12.5m, Assert.IsType<decimal>(rawValue));
        Assert.True(strategy.LastValues.TryGetValue("trix:ready", out object? rawReady));
        Assert.True(Assert.IsType<bool>(rawReady));
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
