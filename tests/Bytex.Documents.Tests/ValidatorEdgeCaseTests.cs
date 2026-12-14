using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class ValidatorEdgeCaseTests
{
    private static readonly DocumentValidator Validator = new();

    private sealed class OneInstrument : IValidationContext
    {
        private readonly Instrument _instrument;

        public OneInstrument(Instrument instrument) => _instrument = instrument;

        public TradingEnvironment TargetEnvironment => TradingEnvironment.Backtest;

        public bool ProvidesInstruments => true;

        public Instrument? Instrument(MarketKey id) => id == _instrument.Id ? _instrument : null;

        public (UnixNanos Start, UnixNanos End)? DataRange(CandleSeries candleSeries) => null;
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static CurrencyPair LargeMinQtySpot() => new(new InstrumentSpec
    {
        Id = MarketKey.Parse("bx-market:v2/SIM/DOGEUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currency.FromCode("DOGE"),
        PricePrecision = 4,
        SizePrecision = 0,
        PriceIncrement = new Price(0.0001m, 4),
        SizeIncrement = new Quantity(10m, 0),
        MinQuantity = new Quantity(100m, 0),
        MinNotional = new Money(10m, Currencies.USDT),
    });

    [Fact]
    public void Inclusive_equal_bounds_under_cond_all_are_not_a_contradiction()
    {
        // x >= 50 AND x <= 50 is satisfied by x == 50; it must not be blocked as a contradiction.
        StrategyDocument doc = new()
        {
            Name = "Inclusive equality bounds",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = "bx-market:v2/SIM/BTCUSDT" }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "rsi", Type = "ind.rsi", Params = Json("""{ "period": 14 }""") },
                new NodeDef { Id = "ge50", Type = "cond.compare", Params = Json("""{ "op": "gte", "value": "50" }""") },
                new NodeDef { Id = "le50", Type = "cond.compare", Params = Json("""{ "op": "lte", "value": "50" }""") },
                new NodeDef { Id = "both", Type = "cond.all" },
                new NodeDef { Id = "buy", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" } }""") },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "rsi:bars" },
                new EdgeDef { From = "rsi:value", To = "ge50:a" },
                new EdgeDef { From = "rsi:value", To = "le50:a" },
                new EdgeDef { From = "ge50:out", To = "both:a" },
                new EdgeDef { From = "le50:out", To = "both:b" },
                new EdgeDef { From = "both:out", To = "buy:trigger" },
            ],
        };

        ValidationReport report = Validator.Validate(doc);

        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));
        Assert.DoesNotContain(report.Findings, f => f.Code == Codes.Contradiction);
    }

    [Theory]
    [InlineData("gt", "lte")]
    [InlineData("gte", "lt")]
    [InlineData("gt", "lt")]
    public void Strict_equal_bounds_under_cond_all_remain_a_contradiction(string lowerOp, string upperOp)
    {
        StrategyDocument doc = new()
        {
            Name = "Strict equal bounds",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = "bx-market:v2/SIM/BTCUSDT" }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "rsi", Type = "ind.rsi", Params = Json("""{ "period": 14 }""") },
                new NodeDef { Id = "lo", Type = "cond.compare", Params = Json($$"""{ "op": "{{lowerOp}}", "value": "50" }""") },
                new NodeDef { Id = "hi", Type = "cond.compare", Params = Json($$"""{ "op": "{{upperOp}}", "value": "50" }""") },
                new NodeDef { Id = "both", Type = "cond.all" },
                new NodeDef { Id = "buy", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" } }""") },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "rsi:bars" },
                new EdgeDef { From = "rsi:value", To = "lo:a" },
                new EdgeDef { From = "rsi:value", To = "hi:a" },
                new EdgeDef { From = "lo:out", To = "both:a" },
                new EdgeDef { From = "hi:out", To = "both:b" },
                new EdgeDef { From = "both:out", To = "buy:trigger" },
            ],
        };

        ValidationReport report = Validator.Validate(doc);

        Assert.Contains(report.Blocks, f => f.Code == Codes.Contradiction);
    }

    [Fact]
    public void Context_validation_skips_unused_sizing_param_when_quantity_port_is_wired()
    {
        // DOGEUSDT has MinQuantity = 100 and SizeIncrement = 10.
        // risk.sizing produces 500 DOGE and wires into buy:quantity, so buy's unused default sizing (fixed 1)
        // must NOT trigger a blocking MIN_QUANTITY error.
        Instrument doge = LargeMinQtySpot();
        StrategyDocument doc = new()
        {
            Name = "Wired quantity overrides sizing",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = doge.Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "above", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
                new NodeDef { Id = "size", Type = "risk.sizing", Params = Json("""{ "sizing": { "mode": "fixed", "value": "500" } }""") },
                new NodeDef { Id = "buy", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market" }""") },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:close", To = "above:a" },
                new EdgeDef { From = "above:out", To = "buy:trigger" },
                new EdgeDef { From = "size:quantity", To = "buy:quantity" },
            ],
        };

        ValidationReport report = Validator.Validate(doc, new OneInstrument(doge));

        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));
        Assert.DoesNotContain(report.Findings, f => f.Code == Codes.MinQuantity);
    }

    [Fact]
    public void A_sell_grid_on_a_spot_instrument_still_blocks_even_when_a_buy_node_exists()
    {
        // A sell grid always opens short positions at its levels; having an unrelated buy order on the
        // same spot instrument must not suppress SHORT_ON_SPOT.
        StrategyDocument doc = new()
        {
            Name = "Spot buy order alongside sell grid",
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = Fixtures.BtcUsdt().Id.Value }],
            CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
            Nodes =
            [
                new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
                new NodeDef { Id = "above", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "0" }""") },
                new NodeDef { Id = "low", Type = "level.pinned", Params = Json("""{ "price": "49000" }""") },
                new NodeDef { Id = "high", Type = "level.pinned", Params = Json("""{ "price": "51000" }""") },
                new NodeDef { Id = "buy", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } }""") },
                new NodeDef { Id = "shortGrid", Type = "act.grid", Params = Json("""{ "side": "sell", "levels": 4, "sizePerLevel": "0.01", "profitPerGrid": "0.5" }""") },
            ],
            Edges =
            [
                new EdgeDef { From = "bars:close", To = "above:a" },
                new EdgeDef { From = "above:out", To = "buy:trigger" },
                new EdgeDef { From = "above:out", To = "shortGrid:enable" },
                new EdgeDef { From = "low:price", To = "shortGrid:from" },
                new EdgeDef { From = "high:price", To = "shortGrid:to" },
            ],
        };

        ValidationReport report = Validator.Validate(doc, new OneInstrument(Fixtures.BtcUsdt()));

        Finding finding = Assert.Single(report.Blocks, f => f.Code == Codes.ShortOnSpot);
        Assert.Equal("shortGrid", finding.NodeId);
    }
}
