using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Documents.Catalog;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

public sealed class BatchThreeValidationTests
{
    private static StrategyDocument Document => Fixtures.Example("ema-cross");

    private static NodeDef Node(string id, string type, object? settings = null) =>
        new() { Id = id, Type = type, Params = JsonSerializer.SerializeToElement(settings) };

    private static EdgeDef Edge(string from, string to) => new() { From = from, To = to };

    private static ValidationReport Check(StrategyDocument doc) => new DocumentValidator().Validate(doc);

    private static StrategyDocument WithExit(object? settings = null) => Document with
    {
        Nodes = [.. Document.Nodes.Select(n => n.Id == "buy" ? Node("buy", "act.order", new { side = "buy" }) : n),
            Node("guard", "risk.exit", settings)],
        Edges = [.. Document.Edges, Edge("buy:position", "guard:position")],
    };

    [Fact]
    public void Issue3372_DefinitionDiagnosticsIdentifyInvalidParametersBeforeUse()
    {
        ParameterDef valid = new() { Name = "budget", Type = "int", Value = "3", Min = "1", Max = "4" };
        ParameterDef choice = new() { Name = "direction", Type = "enum", Value = "buy", Choices = ["buy", "sell"] };
        ValidationReport Validate(ParameterDef p) => Check(Document with { Parameters = [.. Document.Parameters, p] });
        Assert.Empty(Validate(valid).Blocks);
        Assert.Empty(Validate(choice).Blocks);
        foreach (var (value, expected) in new[] { (" true ", 1m), ("\tFaLsE\n", 0m), ("1", 1m), ("0", 0m) })
        {
            ParameterDef flag = new() { Name = "enabled", Type = "bool", Value = value };
            var doc = Document with { Parameters = [.. Document.Parameters, flag] };
            Assert.Empty(Check(doc).Blocks);
            Assert.Equal(expected, DocumentValidator.ResolveParameters(doc, null)[flag.Name]);
        }
        foreach (var bad in new[]
        {
            valid with { Name = " " }, valid with { Type = "integer" }, choice with { Choices = [] },
            choice with { Choices = ["sell"] }, choice with { Choices = ["buy", " "] },
            valid with { Min = "5" }, valid with { Max = "nil" }, valid with { Value = "2.5" },
            new ParameterDef { Name = "enabled", Type = "bool", Value = "maybe" },
        })
        {
            Assert.Contains(Validate(bad).Blocks, b => b.Code == Codes.ParameterInvalid &&
                b.Message.Contains($"'{bad.Name}'", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Issue3493_NestedDefaultsDoNotRequireSizingOrExitObjects()
    {
        var doc = WithExit(new { });
        Assert.Empty(Check(doc).Blocks);
        var definitions = DocumentSchemaExporter.Export()["$defs"]!["nodeParams"]!;
        foreach (var node in doc.Nodes.Where(n => n.Type is "act.order" or "risk.exit"))
        {
            foreach (var required in definitions[node.Type]!["required"]?.AsArray() ?? new JsonArray())
            {
                Assert.True(node.Params!.Value.TryGetProperty(required!.GetValue<string>(), out _), required.ToString());
            }
        }
    }

    [Fact]
    public void Issue3760_ReferenceReadersRejectNeighborsOfParam()
    {
        string json = DocumentJson.Serialize(Document, false);
        var bad = json.Replace("\"$param\":\"fast\"", "\"$param\":\"fast\",\"extra\":5", StringComparison.Ordinal);
        Assert.NotEqual(json, bad);
        Assert.Contains("extra", Assert.Throws<JsonException>(() => DocumentJson.Deserialize(bad)).Message);
        const string reference = """{"$param":"fast","extra":5}""";
        Assert.Null(DocumentJson.ReadParamValue(JsonSerializer.Deserialize<JsonElement>(reference)));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ParamValue>(reference, DocumentJson.Options));
        Assert.Empty(Check(DocumentJson.Deserialize(json)).Blocks);
    }

    private static StrategyDocument Series(string aggregation, string price = "mark") => Document with
    {
        CandleSeriesDefinitions = [Document.CandleSeriesDefinitions[0] with
            { Aggregation = aggregation, PriceType = price, Source = "computed" }],
    };

    [Fact]
    public void Issue3983_MarkUpdatesCannotReachVolumeOrValueThresholds()
    {
        Assert.Empty(Check(Series("minute")).Blocks);
        foreach (string kind in new[] { "volume", "value", "valueRuns", "volumeImbalance" })
        {
            Assert.Contains(Check(Series(kind)).Blocks, x => x.Code == Codes.CandleSeriesInvalid);
            Assert.Empty(Check(Series(kind, "last")).Blocks);
        }
    }

    private sealed class Context : IValidationContext
    {
        public bool ProvidesInstruments => true;
        public TradingEnvironment TargetEnvironment => TradingEnvironment.Backtest;
        public Instrument? Instrument(MarketKey id) => Fixtures.BtcUsdt();
        public (UnixNanos Start, UnixNanos End)? DataRange(CandleSeries candleSeries) => null;
    }

    [Fact]
    public void Issue4416_GridSizeMustMeetMinimumAndLotIncrement()
    {
        ValidationReport Validate(decimal size) => new DocumentValidator().Validate(Document with
        {
            Nodes = [.. Document.Nodes, Node("lo", "level.pinned", new { price = 90 }), Node("hi", "level.pinned", new { price = 100 }),
                Node("grid", "act.grid", new { sizePerLevel = size })],
            Edges = [.. Document.Edges, Edge("crossUp:out", "grid:enable"), Edge("lo:price", "grid:from"), Edge("hi:price", "grid:to")],
        }, new Context());
        Assert.Empty(Validate(0.000010m).Blocks);
        Assert.Contains(Validate(0.000009m).Blocks, f => f.NodeId == "grid" && f.Code == Codes.MinQuantity);
        Assert.Contains(Validate(0.0000105m).Blocks, f => f.NodeId == "grid" && f.Code == Codes.Precision);
    }

    [Fact]
    public void Issue4485_ExitPercentRequiresPositiveDistance()
    {
        ValidationReport Target(int value) => Check(WithExit(new { target = new { unit = "percent", value } }));
        Assert.Empty(Target(3).Blocks);
        foreach (int value in new[] { 0, -1 })
        {
            Assert.Contains(Target(value).Blocks, x => x.NodeId == "guard");
        }
    }

    [Fact]
    public void Issue4539_AllRequiresCompatibleEqualityAndExclusion()
    {
        ValidationReport Pair(int other, int tolerance = 0) => Check(Document with
        {
            Nodes = [.. Document.Nodes, Node("same", "cond.compare", new { op = "eq", value = 2, tolerance }),
                Node("other", "cond.compare", new { op = "neq", value = other }), Node("all", "cond.all")],
            Edges = [.. Document.Edges, Edge("fast:value", "same:a"), Edge("fast:value", "other:a"),
                Edge("same:out", "all:a"), Edge("other:out", "all:b")],
        });
        Assert.Empty(Pair(3).Blocks);
        Assert.Empty(Pair(2, 1).Blocks);
        Assert.Contains(Pair(2).Blocks, x => x.Code == Codes.Contradiction);
    }

    [Fact]
    public void Issue4788_ConsistentWhitespaceReferencesAreInvalidDeclarations()
    {
        var doc = Document;
        foreach (var invalid in new[]
        {
            doc with { Phases = [new PhaseDef { Id = " ", Initial = true, Nodes = doc.Nodes.Select(n => n.Id).ToArray() }] },
            doc with { Instruments = [doc.Instruments[0] with { Ref = " " }],
                CandleSeriesDefinitions = [doc.CandleSeriesDefinitions[0] with { Instrument = " " }] },
            doc with { CandleSeriesDefinitions = [doc.CandleSeriesDefinitions[0] with { Ref = " " }],
                Nodes = [Node("bars", "data.bars", new { candleSeries = " " }), .. doc.Nodes.Skip(1)] },
            doc with { Nodes = [doc.Nodes[0] with { Id = " " }, .. doc.Nodes.Skip(1)],
                Edges = doc.Edges.Select(e => e with { From = e.From.Replace("bars:", " :", StringComparison.Ordinal) }).ToArray() },
        })
        {
            Assert.Contains(Check(invalid).Blocks, b => b.Message.Contains("blank", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Issue4790_StockBoundsAndUnboundedIntRespectRuntimeConversionRange()
    {
        // The current factory gives stock Int descriptors a Max. Exercise the same stock node
        // without this metadata to check the Int32 conversion independently of descriptor limits.
        NodeTypeDescriptor order = NodeCatalog.Default.Find("act.order")!;
        var unbounded = order with { Params = order.Params.Select(p => p.Name == "cancelAfterBars" ? p with { Max = null } : p).ToList() };
        var catalog = new NodeCatalog(NodeCatalog.Default.Types.Select(t => t == order ? unbounded : t));
        StrategyDocument Run(decimal cancelAfterBars) => Document with
        {
            Nodes = Document.Nodes.Select(n => n.Id == "buy" ? Node("buy", "act.order", new { cancelAfterBars }) : n).ToArray(),
        };
        var tooLarge = Run(int.MaxValue + 1m);
        Assert.Contains(Check(tooLarge).Blocks, b => b.Code == Codes.ParamOutOfRange);
        Assert.Empty(new DocumentValidator(catalog).Validate(Run(int.MaxValue)).Blocks);
        Assert.Contains(new DocumentValidator(catalog).Validate(tooLarge).Blocks, b => b.Code == Codes.ParamOutOfRange);
    }

    [Fact]
    public void Issue4794_LeverageAcceptsDecimalTextAndNumber()
    {
        var shape = DocumentSchemaExporter.Export()["properties"]!["account"]!["properties"]!["leverage"]!;
        var alternatives = shape["oneOf"]?.AsArray();
        Assert.NotNull(alternatives);
        Assert.Contains(alternatives, s => s!["type"]!.GetValue<string>() == "number");
        var text = Assert.Single(alternatives, s => s!["type"]!.GetValue<string>() == "string");
        Assert.Matches(text!["pattern"]!.GetValue<string>(), "2.5");
        Assert.DoesNotMatch(text["pattern"]!.GetValue<string>(), "0.5");
        foreach (var value in new[] { "2.5", "\"2.5\"" })
        {
            var json = JsonNode.Parse(DocumentJson.Serialize(Document))!;
            json["account"]!["leverage"] = JsonNode.Parse(value);
            Assert.Equal(2.5m, DocumentJson.Deserialize(json.ToJsonString()).Account.Leverage);
        }
    }

    private static StrategyDefinition Request(object payload) =>
        new(DocumentStrategyProvider.ProviderId, "test", JsonSerializer.SerializeToElement(payload, DocumentJson.Options));

    [Fact]
    public void Issue4521_CaseVariantConflictingDocumentRejectedBeforeFileAccess()
    {
        var request = new StrategyDefinition(DocumentStrategyProvider.ProviderId, "test",
            JsonSerializer.Deserialize<JsonElement>("""{"documentPath":"nonexistent-4521.json","Document":{}}"""));
        Assert.Contains("twice", Assert.Throws<InvalidOperationException>(() => DocumentStrategyProvider.ParsePayload(request)).Message);
    }

    [Fact]
    public void Issue4804_MissingDocumentPathBecomesValidationFinding()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        var result = new DocumentStrategyProvider().Validate(Request(new { documentPath = path }));
        Assert.False(result.IsValid);
        Assert.Contains(Path.GetFileName(path), Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData("")]
    [InlineData("!!---")]
    public void Issue4806_EmptyIdUsesNonblankTag(string id)
    {
        var config = DocumentStrategyProvider.ParsePayload(Request(new { document = Document with { Id = id } }));
        string value = config.StrategyId!.Value.Value;
        Assert.Matches("^EMAcross-[A-Za-z0-9]+$", value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_document_that_names_no_id_keeps_the_same_strategy_identity_every_time_it_is_loaded(bool inline)
    {
        var json = JsonNode.Parse(DocumentJson.Serialize(Document))!.AsObject();
        Assert.True(json.Remove("id"));
        var request = new StrategyDefinition(DocumentStrategyProvider.ProviderId, "test", JsonSerializer.Deserialize<JsonElement>(
            inline ? "{\"document\":" + json.ToJsonString() + "}" : json.ToJsonString()));
        Assert.True(new DocumentStrategyProvider().Validate(request).IsValid);

        var ids = Enumerable.Range(0, 3).Select(_ => DocumentStrategyProvider.ParsePayload(request).StrategyId!.Value.Value).ToList();

        Assert.Single(ids.Distinct());
        // Two different documents are still two strategies.
        json["description"] = "another one";
        var other = DocumentStrategyProvider.ParsePayload(Request(new { document = json }));
        Assert.NotEqual(ids[0], other.StrategyId!.Value.Value);
    }

    [Fact]
    public void The_identity_of_a_document_without_an_id_is_the_same_on_every_machine()
    {
        const string Json = """{"schemaVersion":"2.0","name":"Pinned","instruments":[{"ref":"primary","marketKey":"bx-market:v2/SIM/BTCUSDT"}],"candleSeriesDefinitions":[{"ref":"main","instrument":"primary","step":1,"aggregation":"minute","priceType":"last","source":"provider"}],"nodes":[{"id":"bars","type":"data.bars","params":{"candleSeries":"main"}}]}""";
        var request = new StrategyDefinition(DocumentStrategyProvider.ProviderId, "test", JsonSerializer.Deserialize<JsonElement>(Json));

        // The suffix is the start of the SHA-256 of that text.
        Assert.Equal("Pinned-5b4edb", DocumentStrategyProvider.ParsePayload(request).StrategyId!.Value.Value);
    }

    [Fact]
    public void Issue4816_BadDescriptorNeverReachesCatalog()
    {
        var good = NodeCatalog.Default.Find("act.order")!;
        var catalog = new NodeCatalog();
        var input = good.Inputs[0];
        var output = good.Outputs[0];
        var param = good.Params[0];
        foreach (var bad in new[]
        {
            good with { Type = " " }, good with { Inputs = [input, input] }, good with { Inputs = [input with { Name = " " }] },
            good with { Outputs = [output, output] }, good with { Outputs = [output with { Name = "" }] },
            good with { Params = [param, param] }, good with { Params = [param with { Name = " " }] },
        })
        {
            Assert.ThrowsAny<ArgumentException>(() => catalog.Register(bad));
            Assert.Empty(catalog.Types);
        }
        catalog.Register(good);
        Assert.Same(good, Assert.Single(catalog.Types));
    }

    [Fact]
    public void Issue4818_IntervalMayEqualButCannotExceedWorkHorizon()
    {
        ValidationReport Test(int intervalMinutes) => Check(Document with
        {
            Nodes = Document.Nodes.Select(n => n.Id == "buy" ?
                Node("buy", "act.order", new { work = new { algorithm = "twap", horizonMinutes = 2, intervalMinutes } }) : n).ToArray(),
        });
        Assert.Empty(Test(2).Blocks);
        Assert.Contains(Test(3).Blocks, b => b.NodeId == "buy" && b.Message.Contains("interval", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Issue5022_SchemaEscapesProviderPointersAndIdentifiesInvalidIntDefaults()
    {
        var special = NodeCatalog.Default.Find("act.order")! with { Type = "plugin.x~/y#z" };
        var schema = DocumentSchemaExporter.Export(new NodeCatalog([special]));
        var clause = Assert.Single(schema["properties"]!["nodes"]!["items"]!["allOf"]!.AsArray());
        var reference = clause!["then"]!["properties"]!["params"]!["$ref"]!.GetValue<string>();
        var tokens = Uri.UnescapeDataString(reference).Split('/');
        Assert.Equal(4, tokens.Length);
        Assert.Equal(special.Type, tokens[3].Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal));
        Assert.NotNull(schema["$defs"]!["nodeParams"]![special.Type]);
        var bad = special with { Params = [new ParamSpec { Name = "portion", Type = ParamType.Int, Default = "2147483648" }] };
        Assert.Contains("portion", Assert.Throws<ArgumentException>(() => DocumentSchemaExporter.Export(new NodeCatalog([bad]))).Message);
    }

    [Fact]
    public void Issue5038_UnrepresentableNumericTokenIsAJsonError()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ParamValue>("1e100", DocumentJson.Options));
        Assert.Equal(1.25m, JsonSerializer.Deserialize<ParamValue>("1.25", DocumentJson.Options).Literal);
    }

    [Fact]
    public void Issue5311_PublicCandleConversionRequiresNames()
    {
        var key = Fixtures.BtcUsdt().Id;
        var valid = Document.CandleSeriesDefinitions[0];
        Assert.Equal(SamplingMethod.Minute, DocumentValidator.ToCandleSeries(valid, key).Spec.Aggregation);
        foreach (var bad in new[] { valid with { Aggregation = "500" }, valid with { PriceType = "4" }, valid with { Source = "0" } })
        {
            Assert.Throws<ArgumentException>(() => DocumentValidator.ToCandleSeries(bad, key));
        }
    }

    [Fact]
    public void Issue5865_ExportMatchesMillisecondMarkCandles()
    {
        Assert.Empty(Check(Series("millisecond")).Blocks);
        var props = DocumentSchemaExporter.Export()["properties"]!["candleSeriesDefinitions"]!["items"]!["properties"]!;
        Assert.Contains(props["aggregation"]!["enum"]!.AsArray(), s => s!.GetValue<string>() == "millisecond");
        Assert.Contains(props["priceType"]!["enum"]!.AsArray(), s => s!.GetValue<string>() == "mark");
    }
}
