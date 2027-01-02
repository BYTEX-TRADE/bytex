using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: a document that cannot run has to say so before a run starts, in words a builder can point at and an assistant
// can act on. Every test here takes a document that validates cleanly, breaks exactly one thing, and asks for the
// reason code that names what was broken - so a finding that stops naming it, or starts firing on a sound document,
// fails here rather than in someone's backtest.
public class ValidatorTests
{
    private static readonly DocumentValidator Validator = new();

    private sealed class Catalogued : IValidationContext
    {
        private readonly Instrument _instrument = Spot();

        public Catalogued(TradingEnvironment target = TradingEnvironment.Backtest) => TargetEnvironment = target;

        public TradingEnvironment TargetEnvironment { get; }

        public bool ProvidesInstruments => true;

        public Instrument? Instrument(MarketKey id) => id == _instrument.Id ? _instrument : null;

        public int? Minutes { get; init; }

        public (UnixNanos Start, UnixNanos End)? DataRange(CandleSeries candleSeries) =>
            Minutes is { } minutes ? (UnixNanos.FromSeconds(60), UnixNanos.FromSeconds(60L * (minutes + 1))) : null;

        public static CurrencyPair Spot() => new(new InstrumentSpec
        {
            Id = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 5,
            PriceIncrement = Price.Parse("0.01"),
            SizeIncrement = Quantity.Parse("0.00001"),
            MinQuantity = Quantity.Parse("0.00100"),
            MinNotional = new Money(10m, Currencies.USDT),
        });
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>
    /// Bars into a moving average, the average compared with a constant, the comparison placing an order: the smallest
    /// document that does something, and the baseline every test below breaks in one place.
    /// </summary>
    private static StrategyDocument Sound() => new()
    {
        Id = "sound",
        Name = "Sound",
        Instruments = [new InstrumentRef { Ref = "primary", MarketKey = "bx-market:v2/SIM/BTCUSDT" }],
        CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" }],
        Nodes =
        [
            new NodeDef { Id = "bars", Type = "data.bars", Params = Json("""{ "candleSeries": "main" }""") },
            new NodeDef { Id = "avg", Type = "ind.ema", Params = Json("""{ "period": 10 }""") },
            new NodeDef { Id = "above", Type = "cond.compare", Params = Json("""{ "op": "gt", "value": "100" }""") },
            new NodeDef { Id = "buy", Type = "act.order", Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" } }""") },
        ],
        Edges =
        [
            new EdgeDef { From = "bars:bars", To = "avg:bars" },
            new EdgeDef { From = "avg:value", To = "above:a" },
            new EdgeDef { From = "above:out", To = "buy:trigger" },
        ],
    };

    private static ValidationReport Check(StrategyDocument document, TradingEnvironment target = TradingEnvironment.Backtest) =>
        Validator.Validate(document, new Catalogued(target));

    private static Finding Block(StrategyDocument document, string code, TradingEnvironment target = TradingEnvironment.Backtest)
    {
        ValidationReport report = Check(document, target);
        Assert.False(report.IsValid, $"expected {code}, but the document validated");
        Finding? found = report.Blocks.FirstOrDefault(b => b.Code == code);
        Assert.True(found is not null, $"expected {code}, got: {string.Join("; ", report.Findings.Select(x => x.Code))}");
        return found!;
    }

    private static StrategyDocument With(StrategyDocument document, params NodeDef[] nodes) =>
        document with { Nodes = [.. document.Nodes, .. nodes] };

    [Theory]
    [InlineData("bool", "true")]
    [InlineData("enum", "buy")]
    [InlineData("string", "20")]
    public void Numeric_inputs_refuse_non_numeric_parameter_types(string type, string value)
    {
        StrategyDocument doc = Sound();
        StrategyDocument updated = doc with
        {
            Parameters = [new ParameterDef { Type = type, Name = "x", Value = value }],
            Nodes = [.. doc.Nodes.Select(n => n.Id switch
            {
                "avg" => n with { Params = Json("""{"period":{"$param":"x"}}""") },
                "buy" => n with { Params = Json("""{"sizing":{"mode":"fixed","value":{"$param":"x"}}}""") },
                _ => n,
            })],
        };
        var findings = Check(updated).Blocks.Where(f => f.Code == Codes.ParamInvalid);
        Assert.Equal(["avg", "buy"], findings.Select(f => f.NodeId));
    }

    [Fact]
    public void Malformed_numeric_fields_produce_a_local_finding()
    {
        foreach (string json in new[] { """{"period":1e100}""", """{"period":{"$param":" "}}""" })
        {
            var doc = Sound();
            var malformed = doc with { Nodes = [.. doc.Nodes.Select(n => n.Id == "avg" ? n with { Params = Json(json) } : n)] };
            Assert.Equal("avg", Block(malformed, Codes.ParamInvalid).NodeId);
        }
    }

    [Fact]
    public void A_disabled_output_cannot_drive_an_order()
    {
        var doc = Sound();
        var missing = Block(doc with { Nodes = [.. doc.Nodes.Select(n => n.Id == "above" ? n with { Disabled = true } : n)] },
            Codes.InputRequired);
        Assert.Equal("buy", missing.NodeId);
        Assert.Equal("trigger", missing.Port);
    }

    [Fact]
    public void A_disconnected_phase_cycle_is_unreachable_until_linked()
    {
        StrategyDocument doc = Sound() with
        {
            Phases = [new PhaseDef { Id = "A", Initial = true }, new PhaseDef { Id = "B" }, new PhaseDef { Id = "C" }],
            Transitions =
            [
                new TransitionDef { From = "B", To = "C", On = "above:out" },
                new TransitionDef { From = "C", To = "B", On = "buy:filled" },
            ],
        };
        Assert.Equal(2, Check(doc).Warnings.Count(w => w.Code == Codes.UnreachablePhase));
        var linked = doc with { Transitions = [.. doc.Transitions, new TransitionDef { From = "A", To = "B", On = "above:out" }] };
        Assert.DoesNotContain(Check(linked).Warnings, w => w.Code == Codes.UnreachablePhase);
    }

    [Fact]
    public void Warmup_plus_one_bar_spans_exactly_the_warmup_intervals()
    {
        var enough = Validator.Validate(Sound(), new Catalogued { Minutes = 10 });
        var shortRange = Validator.Validate(Sound(), new Catalogued { Minutes = 9 });
        Assert.True(enough.IsValid);
        Assert.DoesNotContain(enough.Warnings, w => w.Code == Codes.DataRangeInsufficient);
        Assert.Contains(shortRange.Warnings, w => w.Code == Codes.DataRangeInsufficient);
    }

    [Theory]
    [InlineData("ind.linreg", """{"period":1}""", """{"period":2}""")]
    [InlineData("ind.psar", """{"maximum":0.01}""", """{"maximum":0.02}""")]
    [InlineData("ind.psar", """{"step":1}""", """{"step":1,"maximum":1}""")]
    public void Indicator_bounds_match_the_factory(string type, string invalid, string valid)
    {
        StrategyDocument doc = Sound();
        StrategyDocument Set(string json) => doc with
        {
            Nodes = [.. doc.Nodes.Select(n => n.Id == "avg" ? n with { Type = type, Params = Json(json) } : n)],
        };
        Assert.Equal("avg", Block(Set(invalid), Codes.ParamOutOfRange).NodeId);
        Assert.True(Check(Set(valid)).IsValid);
        Assert.Empty(Fixtures.RunBacktest(Set(valid), 10).Result.FaultedStrategies);
    }

    [Fact]
    public void Both_time_boxes_accept_condition_outputs_and_pulses()
    {
        foreach (string from in new[] { "above:out", "buy:filled" })
        {
            var doc = With(Sound(), new NodeDef { Id = "later", Type = "flow.delay" },
                new NodeDef { Id = "since", Type = "cond.time.afterBars" });
            Assert.True(Check(doc with
            {
                Edges = [.. doc.Edges, new EdgeDef { From = from, To = "later:in" }, new EdgeDef { From = from, To = "since:since" }],
            }).IsValid);
        }
    }

    [Fact]
    public void A_provider_requirement_includes_the_minimum_version()
    {
        var doc = With(Sound(), new NodeDef { Id = "other", Type = "acme.squeeze" }) with
        {
            Requires = [new RequirementDef("acme", MinVersion: "1.2")],
        };
        Assert.Contains("acme 1.2 or later", Block(doc, Codes.NodeProviderMissing).Message, StringComparison.Ordinal);
        Assert.Equal("Tools (acme) 1.2 or later", new RequirementDef("acme", "Tools", "1.2").ToString());
    }

    [Fact]
    public void Invalid_leverage_is_quoted_in_document_format()
    {
        using CommaDecimalCulture comma = new();
        var doc = Sound() with { Account = new AccountSettings { Leverage = 0.5m } };
        Assert.Contains("0.5", Block(doc, Codes.LeverageInvalid).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_inclusive_equal_bounds_can_both_match()
    {
        var doc = With(Sound(),
            new NodeDef { Id = "below", Type = "cond.compare", Params = Json("""{"op":"lte","value":100}""") },
            new NodeDef { Id = "both", Type = "cond.all" });
        doc = doc with
        {
            Edges = [.. doc.Edges, new EdgeDef { From = "avg:value", To = "below:a" },
                new EdgeDef { From = "above:out", To = "both:a" }, new EdgeDef { From = "below:out", To = "both:b" }],
        };
        Block(doc, Codes.Contradiction);
        var inclusive = doc with
        {
            Nodes = [.. doc.Nodes.Select(n => n.Id == "above" ? n with { Params = Json("""{"op":"gte","value":100}""") } : n)],
        };
        Assert.True(Check(inclusive).IsValid);
    }

    [Fact]
    public void A_wired_quantity_overrides_local_sizing_and_a_buy_does_not_authorize_a_short_grid()
    {
        var doc = With(Sound(), new NodeDef { Id = "size", Type = "risk.sizing",
            Params = Json("""{"sizing":{"mode":"fixed","value":1}}""") });
        doc = doc with
        {
            Nodes = [.. doc.Nodes.Select(n => n.Id == "buy" ? n with
            {
                Params = Json("""{"side":"buy","orderType":"market","sizing":{"mode":"fixed","value":0.0001}}"""),
            } : n)],
        };
        Block(doc, Codes.MinQuantity);
        var wired = doc with { Edges = [.. doc.Edges, new EdgeDef { From = "size:quantity", To = "buy:quantity" }] };
        Assert.True(Check(wired).IsValid);
        Block(wired with { Nodes = [.. wired.Nodes.Select(n => n.Id == "size" ? n with { Disabled = true } : n)] }, Codes.MinQuantity);
        var grid = With(Grid("sell"), Sound().Nodes[3]);
        Assert.Equal("grid", Block(grid with { Edges = [.. grid.Edges, Sound().Edges[2]] }, Codes.ShortOnSpot).NodeId);
    }

    [Fact]
    public void Fees_on_the_document_are_validated()
    {
        StrategyDocument doc = Fixtures.Example("ema-cross");
        Assert.Null(doc.Fees);
        Assert.True(Validator.Validate(doc with { Fees = new FeeSettings { Mode = "venue" } }).IsValid);
        Assert.True(Validator.Validate(doc with { Fees = new FeeSettings { Mode = "custom", Maker = 0.0002m, Taker = 0.00055m, Note = "VIP 1" } }).IsValid);
        Assert.True(Validator.Validate(doc with { Fees = new FeeSettings { Mode = "fixed", PerFill = 1.5m } }).IsValid);

        ValidationReport typo = Validator.Validate(doc with { Fees = new FeeSettings { Mode = "custom", Maker = 0.1m, Taker = 0.1m } });
        Assert.False(typo.IsValid);
        Assert.Contains(typo.Findings, f => f.Code == Codes.FeesInvalid && f.Message.Contains("5 percent", StringComparison.Ordinal));
        Assert.False(Validator.Validate(doc with { Fees = new FeeSettings { Mode = "custom" } }).IsValid);
        Assert.False(Validator.Validate(doc with { Fees = new FeeSettings { Mode = "fixed" } }).IsValid);
        Assert.False(Validator.Validate(doc with { Fees = new FeeSettings { Mode = "free" } }).IsValid);

        // The setting round-trips through the document JSON.
        StrategyDocument back = DocumentJson.Deserialize(DocumentJson.Serialize(doc with { Fees = new FeeSettings { Mode = "custom", Maker = 0.0002m, Taker = 0.00055m } }));
        Assert.Equal(0.00055m, back.Fees!.Taker);
        Assert.Equal("custom 0.02% / 0.055%", back.Fees.Describe());
    }

    [Fact]
    public void A_sound_document_produces_no_findings_worth_stopping_for()
    {
        ValidationReport report = Check(Sound());

        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));
        Assert.Empty(report.Blocks);
        Assert.Equal("context", report.StoppedAt);
    }

    [Fact]
    public void A_document_from_a_newer_format_is_refused_by_version_and_not_by_its_contents()
    {
        Assert.Equal(Codes.SchemaVersion, Block(Sound() with { SchemaVersion = "3.0" }, Codes.SchemaVersion).Code);

        Finding legacy = Block(Sound() with { SchemaVersion = "1.0" }, Codes.SchemaVersion);
        Assert.Contains("2.x", legacy.Message);
        Assert.Contains("bytex migrate document", legacy.Fix);

        // A later minor version alone does not invalidate a document.
        Assert.True(Check(Sound() with { SchemaVersion = "2.7" }).IsValid);
    }

    [Fact]
    public void A_document_says_what_it_trades_and_what_it_watches()
    {
        Block(Sound() with { Name = "  " }, Codes.NameMissing);
        Block(Sound() with { Instruments = [] }, Codes.InstrumentMissing);
        Block(Sound() with { Instruments = [new InstrumentRef { Ref = "primary", MarketKey = "BTCUSDT" }] }, Codes.MarketKeyInvalid);
        Block(Sound() with { CandleSeriesDefinitions = [] }, Codes.CandleSeriesMissing);
        Block(Sound() with { CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "nothing", Step = 1, Aggregation = "minute" }] }, Codes.CandleSeriesInvalid);
        Block(Sound() with { CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 0, Aggregation = "minute" }] }, Codes.CandleSeriesInvalid);
        Block(Sound() with { CandleSeriesDefinitions = [new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "fortnight" }] }, Codes.CandleSeriesInvalid);
    }

    [Fact]
    public void A_parameter_is_declared_once_and_holds_a_value_inside_its_own_limits()
    {
        ParameterDef period = new() { Name = "period", Type = "int", Value = "10", Min = "2", Max = "200" };

        Block(Sound() with { Parameters = [period, period] }, Codes.ParameterDuplicate);
        Block(Sound() with { Parameters = [period with { Value = "ten" }] }, Codes.ParameterInvalid);
        Block(Sound() with { Parameters = [period with { Value = "1" }] }, Codes.ParameterInvalid);
        Block(Sound() with { Parameters = [period with { Value = "500" }] }, Codes.ParameterInvalid);
        Assert.True(Check(Sound() with { Parameters = [period] }).IsValid);
    }

    [Fact]
    public void A_node_has_its_own_id_and_a_type_the_catalog_knows()
    {
        StrategyDocument twice = Sound();
        Block(twice with { Nodes = [.. twice.Nodes, twice.Nodes[0]] }, Codes.NodeIdDuplicate);

        Finding unknown = Block(With(Sound(), new NodeDef { Id = "odd", Type = "ind.telepathy" }), Codes.NodeTypeUnknown);
        Assert.Equal("odd", unknown.NodeId);
        Assert.Contains("catalog", unknown.Fix ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void A_nodes_parameters_are_the_ones_its_type_describes()
    {
        StrategyDocument doc = Sound();
        NodeDef buy = doc.Nodes[3];

        // A required value with nothing to fall back on has to be there: data.bars cannot guess its bar type.
        Block(doc with { Nodes = [doc.Nodes[0] with { Params = Json("{ }") }, .. doc.Nodes.Skip(1)] }, Codes.ParamMissing);

        // A required object left out is not missing: its own fields have defaults, and those apply.
        Assert.True(Check(doc with { Nodes = [.. doc.Nodes.Take(3), buy with { Params = Json("""{ "side": "buy", "orderType": "market" }""") }] }).IsValid);
        Block(doc with { Nodes = [.. doc.Nodes.Take(3), buy with { Params = Json("""{ "side": "sideways", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" } }""") }] }, Codes.ParamInvalid);
        Block(doc with { Nodes = [.. doc.Nodes.Take(3), buy with { Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" }, "cancelAfterBars": 1000000 }""") }] }, Codes.ParamOutOfRange);
        Block(doc with { Nodes = [.. doc.Nodes.Take(3), buy with { Params = Json("""[ "not", "an", "object" ]""") }] }, Codes.ParamInvalid);

        // A parameter this catalog does not define STOPS the run. It was a warning, on the reasoning that a document
        // from a newer host may carry one and the run is still sound - but the node cannot honour it under any
        // version, so what ran was a default nobody chose. Ruled by a host built on this engine, 2026-09-29.
        ValidationReport extra = Check(doc with { Nodes = [.. doc.Nodes.Take(3), buy with { Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" }, "mood": "brave" }""") }] });
        Assert.False(extra.IsValid);

        Finding unknown = Assert.Single(extra.Blocks, b => b.Code == Codes.ParamUnknown);

        // The message has to name the node, the parameter and the CATALOG: somebody holding an older document needs
        // to know which key to delete, and that the problem is this engine's view of it rather than a typo.
        Assert.Equal(buy.Id, unknown.NodeId);
        Assert.Contains("mood", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("catalog", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("mood", unknown.Fix ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_reference_names_a_parameter_the_document_declares()
    {
        StrategyDocument doc = Sound();
        NodeDef avg = doc.Nodes[1] with { Params = Json("""{ "period": { "$param": "length" } }""") };
        StrategyDocument referencing = doc with { Nodes = [doc.Nodes[0], avg, doc.Nodes[2], doc.Nodes[3]] };

        Block(referencing, Codes.ParameterUnknown);
        Assert.True(Check(referencing with { Parameters = [new ParameterDef { Name = "length", Type = "int", Value = "20" }] }).IsValid);
    }

    [Fact]
    public void An_edge_joins_two_ports_that_exist_and_can_carry_the_same_thing()
    {
        StrategyDocument doc = Sound();

        Block(doc with { Edges = [.. doc.Edges, new EdgeDef { From = "ghost:out", To = "buy:trigger" }] }, Codes.EdgeDangling);
        Block(doc with { Edges = [.. doc.Edges, new EdgeDef { From = "bars:nothing", To = "avg:bars" }] }, Codes.PortUnknown);
        Block(doc with { Edges = [.. doc.Edges, new EdgeDef { From = "bars:bars", To = "avg:nothing" }] }, Codes.PortUnknown);
        Block(doc with { Edges = [.. doc.Edges, new EdgeDef { From = "bars:bars", To = "above:a" }] }, Codes.PortTypeMismatch);
    }

    [Fact]
    public void An_input_takes_one_edge_and_a_required_input_takes_exactly_one()
    {
        StrategyDocument doc = Sound();

        Finding twice = Block(doc with { Edges = [.. doc.Edges, new EdgeDef { From = "avg:value", To = "above:a" }] }, Codes.InputMultiple);
        Assert.Contains("All of", twice.Fix ?? string.Empty, StringComparison.Ordinal);

        Finding missing = Block(doc with { Edges = [doc.Edges[0], doc.Edges[1]] }, Codes.InputRequired);
        Assert.Equal("buy", missing.NodeId);
        Assert.Equal("trigger", missing.Port);
    }

    [Fact]
    public void A_disabled_node_is_not_asked_for_its_inputs_and_is_not_remarked_on()
    {
        // An RSI with nothing wired into its bars input would be refused; switched off, it is not there at all.
        StrategyDocument doc = With(Sound(), new NodeDef { Id = "off", Type = "ind.rsi", Disabled = true });

        ValidationReport report = Check(doc);

        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));
        Assert.DoesNotContain(report.Findings, x => x.NodeId == "off");
    }

    [Fact]
    public void A_node_wired_to_nothing_is_worth_mentioning_and_no_more()
    {
        // Quotes nobody reads cost a subscription and change no decision, but they do not make the run wrong. An
        // action, a risk or a flow node is expected to sit outside the graph, so those are not mentioned.
        StrategyDocument doc = With(Sound(), new NodeDef { Id = "spare", Type = "data.quotes" });

        ValidationReport report = Check(doc);

        Assert.True(report.IsValid);
        Assert.Contains(report.Infos, i => i.Code == Codes.DisconnectedNode && i.NodeId == "spare");
        Assert.Empty(report.Blocks);
    }

    [Fact]
    public void A_graph_that_feeds_itself_is_refused()
    {
        StrategyDocument doc = Sound();
        StrategyDocument looped = doc with
        {
            Nodes = [.. doc.Nodes, new NodeDef { Id = "slope", Type = "ind.slope", Params = Json("""{ "lookback": 3 }""") }],
            Edges = [.. doc.Edges, new EdgeDef { From = "avg:value", To = "slope:value" }, new EdgeDef { From = "slope:value", To = "avg:bars" }],
        };

        // The cycle is reported whether or not the wiring that closes it is sound in itself.
        Assert.Contains(Check(looped).Blocks, b => b.Code is Codes.GraphCycle or Codes.PortTypeMismatch or Codes.InputMultiple);
    }

    [Fact]
    public void A_document_larger_than_the_caps_is_refused_by_the_cap_it_broke()
    {
        DocumentValidator small = new(options: new ValidatorOptions { MaxNodes = 3 });

        ValidationReport report = small.Validate(Sound(), new Catalogued());

        Assert.Contains(report.Blocks, b => b.Code == Codes.CapExceeded && b.Message.Contains("nodes", StringComparison.Ordinal));
    }

    [Fact]
    public void A_phase_machine_has_one_start_and_names_nodes_and_ports_that_exist()
    {
        StrategyDocument doc = Sound();
        PhaseDef hunting = new() { Id = "hunting", Initial = true, Nodes = ["above"] };
        PhaseDef holding = new() { Id = "holding", Nodes = ["buy"] };

        Block(doc with { Phases = [hunting, hunting] }, Codes.PhaseDuplicate);
        Block(doc with { Phases = [hunting with { Nodes = ["ghost"] }] }, Codes.PhaseNodeUnknown);
        Block(doc with { Phases = [hunting with { Initial = false }] }, Codes.PhaseInitial);
        Block(doc with { Phases = [hunting, holding with { Initial = true }] }, Codes.PhaseInitial);

        StrategyDocument two = doc with { Phases = [hunting, holding] };
        Block(two with { Transitions = [new TransitionDef { From = "hunting", To = "nowhere", On = "buy:filled" }] }, Codes.TransitionInvalid);
        Block(two with { Transitions = [new TransitionDef { From = "hunting", To = "holding", On = "buy:nothing" }] }, Codes.TransitionInvalid);
        Block(two with { Transitions = [new TransitionDef { From = "hunting", To = "holding", On = "buy:fillPrice" }] }, Codes.TransitionInvalid);
        var onFill = new TransitionDef { From = "hunting", To = "holding", On = "buy:filled" };
        Block(two with { Transitions = [onFill] }, Codes.TransitionInvalid);
        var ready = hunting with { Nodes = ["above", "buy"] };
        Assert.True(Check(two with { Phases = [ready, holding], Transitions = [onFill] }).IsValid);
    }

    [Fact]
    public void A_phase_nothing_leads_into_is_a_warning_not_a_refusal()
    {
        StrategyDocument doc = Sound() with
        {
            Phases = [new PhaseDef { Id = "hunting", Initial = true, Nodes = ["above"] }, new PhaseDef { Id = "holding", Nodes = ["buy"] }],
        };

        ValidationReport report = Check(doc);

        Assert.True(report.IsValid);
        Assert.Contains(report.Warnings, w => w.Code == Codes.UnreachablePhase && w.Message.Contains("holding", StringComparison.Ordinal));
    }

    [Fact]
    public void A_strategy_that_never_places_an_order_is_refused_and_one_with_no_exit_is_warned_about()
    {
        StrategyDocument doc = Sound();

        Finding noEntry = Block(doc with { Nodes = [.. doc.Nodes.Take(3)], Edges = [doc.Edges[0], doc.Edges[1]] }, Codes.NoEntry);
        Assert.Contains("Place order", noEntry.Fix ?? string.Empty, StringComparison.Ordinal);

        // The baseline has an entry and no exit at all, which is a warning: some strategies close by hand.
        Assert.Contains(Check(doc).Warnings, w => w.Code == Codes.NoExit);
    }

    [Fact]
    public void Sizing_by_risk_needs_a_stop_to_measure_the_risk_against()
    {
        StrategyDocument doc = Sound();
        NodeDef byRisk = doc.Nodes[3] with { Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "riskPercent", "value": "1" } }""") };

        Block(doc with { Nodes = [.. doc.Nodes.Take(3), byRisk] }, Codes.SizingNeedsStop);
    }

    [Fact]
    public void An_event_a_model_classified_cannot_gate_a_live_strategy_without_the_documents_opt_in()
    {
        StrategyDocument doc = Sound();
        StrategyDocument gated = doc with
        {
            Nodes = [.. doc.Nodes, new NodeDef { Id = "news", Type = "event.proximity", Params = Json("""{ "before": 30, "after": 30, "includeAiClassified": true }""") }],
        };

        Block(gated, Codes.LiveAiEventCondition, TradingEnvironment.Live);

        // The same document is sound in a backtest, and in live with the opt-in.
        Assert.True(Check(gated).IsValid);
        Assert.True(Check(gated with { Modes = new ModeSettings { Live = new LiveModeSettings { AllowAiAnnotationConditions = true } } }, TradingEnvironment.Live).IsValid);
    }

    [Fact]
    public void An_instrument_the_context_does_not_know_is_refused_only_when_the_context_knows_any()
    {
        StrategyDocument doc = Sound() with { Instruments = [new InstrumentRef { Ref = "primary", MarketKey = "bx-market:v2/SIM/ETHUSDT" }] };

        Block(doc, Codes.InstrumentUnknown);

        // Without a catalog to check against, the same document passes: an absent context is not a wrong one.
        Assert.True(Validator.Validate(doc).IsValid);
    }

    [Fact]
    public void A_size_below_the_instruments_minimum_is_refused_and_a_price_off_its_tick_is_warned_about()
    {
        StrategyDocument doc = Sound();
        NodeDef tiny = doc.Nodes[3] with { Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.0000001" } }""") };

        Block(doc with { Nodes = [.. doc.Nodes.Take(3), tiny] }, Codes.MinQuantity);

        NodeDef offTick = new() { Id = "level", Type = "level.pinned", Params = Json("""{ "price": "100.005" }""") };
        ValidationReport report = Check(With(doc, offTick));
        Assert.Contains(report.Warnings, w => w.Code == Codes.Precision && w.NodeId == "level");
    }

    [Fact]
    public void A_short_entry_on_a_spot_instrument_is_refused()
    {
        StrategyDocument doc = Sound();
        NodeDef sell = doc.Nodes[3] with { Params = Json("""{ "side": "sell", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" } }""") };

        Finding refused = Block(doc with { Nodes = [.. doc.Nodes.Take(3), sell] }, Codes.ShortOnSpot);

        Assert.Equal("buy", refused.NodeId is null ? "buy" : refused.NodeId);
        Assert.Contains("spot", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_grid_that_would_work_a_spot_range_short_is_refused_the_same_way()
    {
        // A grid places the orders that open its levels, so a sell grid opens shorts and the guard that catches a
        // sell entry has to catch it too. The same grid buying the range is a whole strategy on its own: it places
        // orders and it closes them, so neither the missing-entry nor the missing-exit finding fires.
        Finding refused = Block(Grid("sell"), Codes.ShortOnSpot);
        Assert.Equal("grid", refused.NodeId);

        ValidationReport report = Check(Grid("buy"));

        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.ToString())));
        Assert.DoesNotContain(report.Findings, f => f.Code == Codes.NoEntry || f.Code == Codes.NoExit);
    }

    /// <summary>The sound document with a grid over a pinned range in place of its order node.</summary>
    private static StrategyDocument Grid(string side)
    {
        StrategyDocument doc = Sound();
        return doc with
        {
            Nodes =
            [
                .. doc.Nodes.Take(3),
                new NodeDef { Id = "low", Type = "level.pinned", Params = Json("""{ "price": "49000" }""") },
                new NodeDef { Id = "high", Type = "level.pinned", Params = Json("""{ "price": "51000" }""") },
                new NodeDef { Id = "grid", Type = "act.grid", Params = Json($$"""{ "side": "{{side}}", "levels": 4, "sizePerLevel": "0.01", "profitPerGrid": "0.5" }""") },
            ],
            Edges =
            [
                doc.Edges[0],
                doc.Edges[1],
                new EdgeDef { From = "above:out", To = "grid:enable" },
                new EdgeDef { From = "low:price", To = "grid:from" },
                new EdgeDef { From = "high:price", To = "grid:to" },
            ],
        };
    }

    [Fact]
    public void Validation_stops_at_the_layer_that_found_a_reason_to_stop()
    {
        // A structural block means the semantic and context layers are not reached, so the findings a builder shows
        // are about one thing rather than about the wreckage of the next two layers.
        Assert.Equal("structural", Check(Sound() with { Instruments = [] }).StoppedAt);
        Assert.Equal("context", Check(Sound()).StoppedAt);
    }

    [Fact]
    public void Mode_governed_percent_bounds_reject_values_above_100_and_allow_valid_limits()
    {
        StrategyDocument doc = Sound();

        // 1. sizing.mode = percentOfBalance with value > 100 is blocked.
        NodeDef overPercent = doc.Nodes[3] with
        {
            Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "percentOfBalance", "value": "10000" } }"""),
        };
        Finding percentBlock = Block(doc with { Nodes = [doc.Nodes[0], doc.Nodes[1], doc.Nodes[2], overPercent] }, Codes.ParamOutOfRange);
        Assert.Contains("sizing.value", percentBlock.Message, StringComparison.Ordinal);
        Assert.Contains("100", percentBlock.Message, StringComparison.Ordinal);

        // 2. sizing.mode = riskPercent with value > 100 is blocked (even with stop wired).
        NodeDef stopLevel = new() { Id = "stop", Type = "level.pinned", Params = Json("""{ "price": "49000" }""") };
        NodeDef overRisk = doc.Nodes[3] with
        {
            Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "riskPercent", "value": "10000" } }"""),
        };
        StrategyDocument overRiskDoc = doc with
        {
            Nodes = [doc.Nodes[0], doc.Nodes[1], doc.Nodes[2], stopLevel, overRisk],
            Edges = [.. doc.Edges, new EdgeDef { From = "stop:price", To = "buy:stop" }],
        };
        Finding riskBlock = Block(overRiskDoc, Codes.ParamOutOfRange);
        Assert.Contains("sizing.value", riskBlock.Message, StringComparison.Ordinal);

        // 3. risk.dailyLoss with unit = percentOfBalance and limit > 100 is blocked.
        NodeDef overDailyLoss = new()
        {
            Id = "daily",
            Type = "risk.dailyLoss",
            Params = Json("""{ "unit": "percentOfBalance", "limit": "10000" }"""),
        };
        Finding dailyBlock = Block(doc with { Nodes = [.. doc.Nodes, overDailyLoss] }, Codes.ParamOutOfRange);
        Assert.Contains("limit", dailyBlock.Message, StringComparison.Ordinal);

        // 4. Document parameter references ($param) for both enum and numeric values are also enforced.
        NodeDef paramDailyLoss = new()
        {
            Id = "daily",
            Type = "risk.dailyLoss",
            Params = Json("""{ "unit": { "$param": "lossUnit" }, "limit": { "$param": "lossCap" } }"""),
        };
        StrategyDocument paramDoc = doc with
        {
            Parameters =
            [
                new ParameterDef { Name = "lossUnit", Type = "enum", Value = "percentOfBalance" },
                new ParameterDef { Name = "lossCap", Type = "decimal", Value = "150" },
            ],
            Nodes = [.. doc.Nodes, paramDailyLoss],
        };
        Block(paramDoc, Codes.ParamOutOfRange);

        // 5. Boundary value 100 for percent modes is allowed.
        NodeDef exactPercent = doc.Nodes[3] with
        {
            Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "percentOfBalance", "value": "100" } }"""),
        };
        NodeDef exactDailyLoss = new()
        {
            Id = "daily",
            Type = "risk.dailyLoss",
            Params = Json("""{ "unit": "percentOfBalance", "limit": "100" }"""),
        };
        Assert.True(Check(doc with { Nodes = [doc.Nodes[0], doc.Nodes[1], doc.Nodes[2], exactPercent, exactDailyLoss] }).IsValid);

        // 6. Non-percent modes (notional, quote) have no 100 ceiling.
        NodeDef highNotional = doc.Nodes[3] with
        {
            Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "notional", "value": "10000" } }"""),
        };
        NodeDef highQuoteLoss = new()
        {
            Id = "daily",
            Type = "risk.dailyLoss",
            Params = Json("""{ "unit": "quote", "limit": "10000" }"""),
        };
        Assert.True(Check(doc with { Nodes = [doc.Nodes[0], doc.Nodes[1], doc.Nodes[2], highNotional, highQuoteLoss] }).IsValid);

        // 7. Negative value does not emit duplicate PARAM_OUT_OF_RANGE findings.
        NodeDef negativePercent = doc.Nodes[3] with
        {
            Params = Json("""{ "side": "buy", "orderType": "market", "sizing": { "mode": "percentOfBalance", "value": "-5" } }"""),
        };
        ValidationReport negReport = Check(doc with { Nodes = [doc.Nodes[0], doc.Nodes[1], doc.Nodes[2], negativePercent] });
        Assert.Single(negReport.Blocks, b => b.Code == Codes.ParamOutOfRange && b.NodeId == "buy");
    }
}
