using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Documents.Annotations;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Bytex.Examples.Nodes;

namespace Bytex.Documents.Tests;

public class DocumentInputTests
{
    private static StrategyDocument Document => Fixtures.Example("ema-cross");

    private sealed class Markets(long storedBars = 501) : IValidationContext
    {
        public TradingEnvironment TargetEnvironment => TradingEnvironment.Backtest;

        public bool ProvidesInstruments => true;

        public Instrument? Instrument(MarketKey id) => id == Fixtures.BtcUsdt().Id ? Fixtures.BtcUsdt() :
            new CryptoPerpetual(new InstrumentSpec
            {
                Id = id,
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Swap,
                QuoteCurrency = Currencies.USDT,
                BaseCurrency = Currencies.BTC,
                SettlementCurrency = Currencies.USDT,
                PricePrecision = 2,
                SizePrecision = 6,
                PriceIncrement = new Price(0.01m, 2),
                SizeIncrement = new Quantity(0.000001m, 6),
                MinQuantity = new Quantity(2m, 6),
            });

        // Catalog endpoints identify the first and last stored candle. N candles span N - 1 steps.
        public (UnixNanos Start, UnixNanos End)? DataRange(CandleSeries candleSeries) =>
            (UnixNanos.Zero, new UnixNanos((storedBars - 1) * candleSeries.Spec.IntervalNanos));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Repeated_reference_fails_before_graph_compilation(bool instrument)
    {
        StrategyDocument d = Document;
        StrategyDocument invalid = instrument
            ? d with { Instruments = [d.Instruments[0], d.Instruments[0]] }
            : d with { CandleSeriesDefinitions = [d.CandleSeriesDefinitions[0], d.CandleSeriesDefinitions[0]] };
        ValidationReport report = new DocumentValidator().Validate(invalid);
        Assert.Contains(report.Blocks, b => b.Message.Contains("twice", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("minute", "bid, ask", "provider")]
    [InlineData("minute", "999", "provider")]
    [InlineData("minute", "last", "provider, computed")]
    [InlineData("hour, minute", "last", "provider")]
    [InlineData("77", "last", "provider")]
    [InlineData("hour", "last", "77")]
    public void A_candle_has_one_defined_sampling_price_and_origin(string period, string price, string source)
    {
        CandleSeriesRef invalid = Document.CandleSeriesDefinitions[0] with { Aggregation = period, PriceType = price, Source = source };
        ValidationReport result = new DocumentValidator().Validate(Document with { CandleSeriesDefinitions = [invalid] });
        Assert.Contains(result.Blocks, b => b.Code == Codes.CandleSeriesInvalid);
    }

    [Theory]
    [InlineData("fast", 12, true)]
    [InlineData("fast", 1, false)]
    [InlineData("slow", 401, false)]
    [InlineData("slwo", 14, false)]
    public void Provider_validates_effective_parameter_values(string parameter, int value, bool valid)
    {
        JsonElement payload = JsonSerializer.SerializeToElement(new
        {
            document = Document,
            parameterOverrides = new Dictionary<string, decimal> { [parameter] = value },
        }, DocumentJson.Options);
        StrategyDefinition definition = new(DocumentStrategyProvider.ProviderId, "doc", payload);
        DocumentStrategyProvider provider = new();
        Assert.Equal(valid, provider.Validate(definition).IsValid);
        if (!valid)
        {
            Assert.Throws<InvalidOperationException>(() => provider.Create(definition));
        }
    }

    [Theory]
    [InlineData("1,4")]
    [InlineData("5-")]
    [InlineData("0,5")]
    public void Numeric_text_never_uses_group_separators_or_trailing_signs(string value)
    {
        JsonElement text = JsonSerializer.SerializeToElement(value);
        Assert.Null(DocumentJson.ReadParamValue(text));
        Assert.Throws<JsonException>(() => text.Deserialize<ParamValue>(DocumentJson.Options));
        StrategyDocument d = Document;
        d = d with { Parameters = d.Parameters.Select(p => p.Name == "size" ? p with { Value = value } : p).ToList() };
        Assert.Contains(new DocumentValidator().Validate(d).Blocks, b => b.Code == Codes.ParameterInvalid);
        Assert.False(DocumentValidator.ResolveParameters(d, null).ContainsKey("size"));
    }

    [Fact]
    public void Exported_enum_and_text_parameters_accept_named_references()
    {
        JsonObject schema = DocumentSchemaExporter.Export();
        Assert.Contains("string", schema["properties"]!["parameters"]!["items"]!["properties"]!["type"]!["enum"]!.AsArray()
            .Select(c => c!.GetValue<string>()));
        JsonNode nodes = schema["$defs"]!["nodeParams"]!;
        foreach (NodeTypeDescriptor node in NodeCatalog.Default.Types)
        {
            foreach (ParamSpec field in node.Params.Where(p => p.Type is ParamType.Enum or ParamType.String))
            {
                JsonNode reference = nodes[node.Type]!["properties"]![field.Name]!["oneOf"]![1]!;
                Assert.Equal("$param", reference["required"]![0]!.GetValue<string>());
                Assert.False(reference["additionalProperties"]!.GetValue<bool>());
            }
        }
    }

    [Fact]
    public void A_risk_sizing_source_must_receive_its_own_stop()
    {
        StrategyDocument d = Document;
        NodeDef sizing = new()
        {
            Id = "amount",
            Type = "risk.sizing",
            Params = JsonSerializer.SerializeToElement(new { sizing = new { mode = "riskPercent", value = 2 } }),
        };
        d = d with
        {
            Nodes = [.. d.Nodes, sizing],
            Edges = [.. d.Edges, new EdgeDef { From = "amount:quantity", To = "buy:quantity" }],
        };
        Assert.Contains(new DocumentValidator().Validate(d).Blocks,
            b => b.NodeId == "amount" && b.Code == Codes.SizingNeedsStop);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Entry_checks_follow_the_upstream_instrument(bool spotFirst)
    {
        StrategyDocument d = Document;
        InstrumentRef spot = d.Instruments[0];
        InstrumentRef swap = spot with { Ref = "perp", MarketKey = "bx-market:v2/SIM/BTC-PERP" };
        d = d with
        {
            Instruments = spotFirst ? [spot, swap] : [swap, spot],
            CandleSeriesDefinitions = [d.CandleSeriesDefinitions[0] with { Instrument = spotFirst ? swap.Ref : spot.Ref }],
            Nodes = d.Nodes.Select(n => n.Id != "buy" ? n : n with
            {
                Params = JsonSerializer.SerializeToElement(new { side = "sell", orderType = "market", sizing = new { mode = "fixed", value = 1 } }),
            }).ToList(),
        };
        ValidationReport report = new DocumentValidator().Validate(d, new Markets());
        Assert.Equal(!spotFirst, report.Blocks.Any(b => b.NodeId == "buy" && b.Code == Codes.ShortOnSpot));
        Assert.Equal(spotFirst, report.Blocks.Any(b => b.NodeId == "buy" && b.Code == Codes.MinQuantity));
    }

    [Theory]
    [InlineData("ind.ema", "{}", 21)]
    [InlineData("ind.ichimoku", "{}", 79)]
    [InlineData("level.range", "{}", 21)]
    [InlineData("level.swing", "{\"strength\": 4}", 10)]
    [InlineData("level.prevBar", "{\"back\": 4}", 5)]
    [InlineData("ind.keltner", "{\"atrPeriod\": 36}", 37)]
    [InlineData("ind.macd", "{\"signal\": 33}", 34)]
    [InlineData("ind.stoch", "{\"k\": 6, \"d\": 8}", 14)]
    [InlineData("ind.psar", "{}", 2)]
    [InlineData("cond.pattern.engulfing", "{}", 2)]
    public void Runtime_and_preflight_share_the_actual_lookback(string type, string json, int bars)
    {
        StrategyDocument d = Document;
        d = d with
        {
            Nodes = [d.Nodes[0], new NodeDef { Type = type, Id = "probe", Params = JsonDocument.Parse(json).RootElement.Clone() },
                new NodeDef { Type = "flow.timer", Id = "timer" }, d.Nodes.Single(n => n.Id == "buy")],
            Edges = [new EdgeDef { From = "bars:bars", To = "probe:bars" }, new EdgeDef { From = "timer:tick", To = "buy:trigger" }],
        };
        ValidationReport report = new DocumentValidator().Validate(d, new Markets(bars - 1));
        Assert.True(report.IsValid, string.Join("\n", report.Blocks));
        Assert.Contains(report.Findings, f => f.Code == Codes.DataRangeInsufficient);
        var exact = new DocumentValidator().Validate(d, new Markets(bars));
        Assert.True(exact.IsValid, string.Join("\n", exact.Blocks));
        Assert.DoesNotContain(exact.Findings, f => f.Code == Codes.DataRangeInsufficient);
        Assert.DoesNotContain(new DocumentValidator().Validate(d, new Markets(bars + 1)).Findings, f => f.Code == Codes.DataRangeInsufficient);
        Assert.Equal(bars, Assert.Single(Fixtures.RunBacktest(d, 1).Strategy.Warmup).Needed);
    }

    [Fact]
    public void Preflight_and_runtime_agree_on_chained_series_lookback()
    {
        StrategyDocument d = Document;
        d = d with
        {
            Nodes =
            [
                d.Nodes[0],
                new NodeDef { Type = "ind.rsi", Id = "rsi", Params = JsonDocument.Parse("{\"period\": 14}").RootElement.Clone() },
                new NodeDef { Type = "ind.zscore", Id = "zs", Params = JsonDocument.Parse("{\"period\": 20}").RootElement.Clone() },
                new NodeDef { Type = "flow.timer", Id = "timer" },
                d.Nodes.Single(n => n.Id == "buy"),
            ],
            Edges =
            [
                new EdgeDef { From = "bars:bars", To = "rsi:bars" },
                new EdgeDef { From = "rsi:value", To = "zs:value" },
                new EdgeDef { From = "timer:tick", To = "buy:trigger" },
            ],
        };

        const int expectedBars = 35;
        ValidationReport shortRange = new DocumentValidator().Validate(d, new Markets(expectedBars - 1));
        Assert.True(shortRange.IsValid, string.Join("\n", shortRange.Blocks));
        Assert.Contains(shortRange.Findings, f => f.Code == Codes.DataRangeInsufficient);

        ValidationReport exactRange = new DocumentValidator().Validate(d, new Markets(expectedBars));
        Assert.True(exactRange.IsValid, string.Join("\n", exactRange.Blocks));
        Assert.DoesNotContain(exactRange.Findings, f => f.Code == Codes.DataRangeInsufficient);
        Assert.Equal(expectedBars, Assert.Single(Fixtures.RunBacktest(d, 1).Strategy.Warmup).Needed);
    }

    [Fact]
    public void A_store_lookup_includes_all_matching_currency_roles()
    {
        var scopes = ScopeResolver.For(Fixtures.BtcUsdt());
        Assert.Contains(AnnotationScope.ForCurrency("BTC"), scopes);
        Assert.Contains(AnnotationScope.ForCurrency("USDT"), scopes);
        Assert.Equal(scopes.Count, scopes.Distinct().Count());
    }

    [Fact]
    public void Omitted_example_threshold_matches_the_catalog()
    {
        NodeCatalog catalog = NodeCatalogComposer.Compose([new ExampleNodesPlugin()]);
        StrategyDocument d = DocumentJson.Deserialize(ExampleNodesPlugin.ExampleDocumentJson());
        d = d with { Nodes = d.Nodes.Select(n => n.Id == "range" ? n with { Params = null } : n).ToList() };
        var bars = Fixtures.RandomWalkBars(Fixtures.BtcUsdt(), Fixtures.MinuteBars(Fixtures.BtcUsdt()), 100);
        int count = bars.TakeWhile(b => (b.High.Value - b.Low.Value) / b.Close.Value <= 0.002m).Count() + 1;
        Assert.InRange(count, 1, 100);
        DocumentStrategy run = Fixtures.RunBacktest(d, count, catalog: catalog).Strategy;
        Assert.True(Assert.IsType<bool>(run.LastValues["range:wide"]));
    }
}
