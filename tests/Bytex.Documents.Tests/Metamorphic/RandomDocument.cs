using System.Globalization;
using System.Text.Json;
using Bytex.Documents.Catalog;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests.Metamorphic;

/// <summary>What a number is measured in, so that a document can be rewritten for a market quoted in other units.</summary>
internal enum Unit
{
    None,
    Price,
    Distance,
    Size,
}

internal sealed record Scaled(decimal Value, Unit Unit);

internal sealed record DrawnNode(string Id, string Type, Dictionary<string, object?> Params, Dictionary<string, string> Wires)
{
    public DrawnNode Copy() => this with { Params = new(Params), Wires = new(Wires) };
}

/// <summary>
/// A strategy document drawn at random from the engine's own catalogue: some data, some levels and indicators, some
/// conditions on them, an entry and a few things that manage it. The seed decides everything. Wires only join numbers
/// that can be compared, so most documents pass the validator and many of them trade.
/// </summary>
internal sealed class RandomDocument
{
    private static readonly NodeCatalog _catalog = NodeCatalog.Default;

    // Numbers the port kinds don't describe: a difference of two prices, or a sum of volumes.
    private static readonly HashSet<string> _distances =
        ["ind.atr:value", "ind.macd:value", "ind.macd:signal", "ind.macd:histogram", "ind.linreg:slope", "level.channel:slope", "level.range:width"];

    private static readonly HashSet<string> _sizes = ["ind.obv:value"];

    private readonly Random _random;
    private readonly bool _slow;
    private readonly List<DrawnNode> _nodes = [];
    private readonly Dictionary<string, (ValueKind Kind, Unit Unit)> _ports = new(StringComparer.Ordinal);

    public RandomDocument(int seed)
    {
        _random = new Random(seed);
        _slow = seed % 3 == 0;
        Draw();
    }

    public IReadOnlyList<DrawnNode> Nodes => _nodes;

    /// <summary>The document, for a market whose prices are <paramref name="scale"/> times as high and sizes as much smaller.</summary>
    public static StrategyDocument Build(IReadOnlyList<DrawnNode> nodes, decimal scale = 1m) => new()
    {
        Id = "drawn",
        Name = "Drawn at random",
        Instruments = [new InstrumentRef { Ref = "primary", MarketKey = DocumentRun.Market }],
        CandleSeriesDefinitions =
        [
            new CandleSeriesRef { Ref = "main", Instrument = "primary", Step = 1, Aggregation = "minute" },
            new CandleSeriesRef { Ref = "slow", Instrument = "primary", Step = DocumentRun.SlowStep, Aggregation = "minute" },
        ],
        Nodes = [.. nodes.Select(n => new NodeDef { Id = n.Id, Type = n.Type, Params = n.Params.Count == 0 ? null : JsonSerializer.SerializeToElement(Written(n.Params, scale), DocumentJson.Options) })],
        Edges = [.. nodes.SelectMany(n => n.Wires.Select(w => new EdgeDef { From = w.Value, To = $"{n.Id}:{w.Key}" }))],
        Account = new AccountSettings { Leverage = 1 },
    };

    private static object? Written(object? value, decimal scale) => value switch
    {
        Scaled n => DocumentJson.FormatDecimal(n.Unit switch { Unit.Price or Unit.Distance => n.Value * scale, Unit.Size => n.Value / scale, _ => n.Value }),
        Dictionary<string, object?> fields => fields.ToDictionary(f => f.Key, f => Written(f.Value, scale)),
        _ => value,
    };

    private void Draw()
    {
        string[] types = [.. _catalog.Types.Select(t => t.Type).Order(StringComparer.Ordinal)];
        string[] numbers = [.. types.Where(t => t.StartsWith("ind.", StringComparison.Ordinal) || t.StartsWith("level.", StringComparison.Ordinal))];
        string[] conditions =
        [
            .. types.Where(t => t.StartsWith("cond.", StringComparison.Ordinal) || t is "flow.gate" or "flow.latch" or "flow.delay" or "flow.counter" or "flow.timer"),
            "cond.compare", "cond.compare", "cond.compare", "cond.cross", "cond.cross",
        ];
        string[] limits = [.. types.Where(t => t.StartsWith("risk.", StringComparison.Ordinal) && t is not ("risk.exit" or "risk.noEntryNear"))];
        string[] entries = ["act.order", "act.order", "act.order", "act.bracket", "act.ladder", "act.grid"];
        string[] actions =
        [
            "risk.exit", "risk.exit", "risk.exit", "act.close", "act.trail", "act.moveStop", "act.scaleOut", "act.dca", "act.cancel", "act.modify",
            "act.order", "act.bracket", "act.ladder", "act.grid",
        ];

        Add("data.bars");
        if (_slow)
        {
            Add("data.bars");
        }

        Add("ind.atr");
        AddSometimes(0.6, "data.position");
        AddSometimes(0.3, "data.funding");
        AddSeveral(_random.Next(2, 6), numbers);
        AddSeveral(_random.Next(2, 6), conditions);
        AddSometimes(0.4, Pick(limits));
        AddSometimes(0.3, "cond.all");
        while (!Add(Pick(entries)))
        {
        }

        for (int i = _random.Next(1, 4); i > 0; i--)
        {
            AddSometimes(0.3, Pick(conditions));
            Add(Pick(actions));
        }
    }

    private void AddSeveral(int count, string[] types)
    {
        for (; count > 0; count--)
        {
            Add(Pick(types));
        }
    }

    private void AddSometimes(double probability, string type)
    {
        if (Chance(probability))
        {
            Add(type);
        }
    }

    /// <summary>Adds a node wired to what is already there. False when it needs something that nothing provides yet.</summary>
    private bool Add(string type)
    {
        NodeTypeDescriptor descriptor = _catalog.Find(type)!;
        DrawnNode node = new($"n{_nodes.Count}", type, new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        foreach (PortSpec input in descriptor.Inputs)
        {
            bool wanted = input.Required || input.Name == "atr" || type == "act.modify" || Chance(type is "act.order" or "act.bracket" or "risk.exit" ? 0.35 : 0.5);
            if (!wanted || (type == "ind.math" && input.Name == "b"))
            {
                continue;
            }

            if (Source(node, input) is { } source)
            {
                node.Wires[input.Name] = source;
            }
            else if (input.Required)
            {
                return false;
            }
        }

        foreach (ParamSpec spec in descriptor.Params)
        {
            if (Value(node, spec) is { } value)
            {
                node.Params[spec.Name] = value;
            }
        }

        _nodes.Add(node);
        foreach (PortSpec output in descriptor.Outputs)
        {
            _ports[$"{node.Id}:{output.Name}"] = (output.Kind, UnitOf(node, output));
        }

        return true;
    }

    private string? Source(DrawnNode node, PortSpec input)
    {
        if (input.Kind == ValueKind.Bars)
        {
            return _slow && Chance(0.4) ? "n1:bars" : "n0:bars";
        }

        if (input.Name is "atr" or "quantity")
        {
            string wanted = input.Name == "atr" ? "ind.atr" : "risk.sizing";
            return _nodes.Find(n => n.Type == wanted) is { } found ? $"{found.Id}:{(input.Name == "atr" ? "value" : "quantity")}" : null;
        }

        return input.Kind switch
        {
            ValueKind.Position or ValueKind.Pulse => Recent(p => p.Kind == input.Kind),
            ValueKind.Bool => Recent(p => p.Kind is ValueKind.Bool or ValueKind.Pulse),
            ValueKind.Price => Recent(p => p.Unit == Unit.Price),
            _ when input.Name is "b" or "reference" or "lower" or "upper" => Recent(p => IsNumber(p.Kind) && p.Unit == UnitOf(node, "a", "value")),
            _ => Recent(p => IsNumber(p.Kind)),
        };
    }

    /// <summary>One of the ports that fit, more often a late one, so that chains form.</summary>
    private string? Recent(Func<(ValueKind Kind, Unit Unit), bool> fits)
    {
        string[] found = [.. _ports.Where(p => fits(p.Value)).Select(p => p.Key)];
        return found.Length == 0 ? null : found[(int)(Math.Sqrt(_random.NextDouble()) * found.Length)];
    }

    private static bool IsNumber(ValueKind kind) => kind is ValueKind.Series or ValueKind.Price or ValueKind.Quantity;

    private Unit UnitOf(DrawnNode node, params string[] inputs) =>
        inputs.Where(node.Wires.ContainsKey).Select(i => _ports[node.Wires[i]].Unit).FirstOrDefault();

    private Unit UnitOf(DrawnNode node, PortSpec output)
    {
        static Unit Difference(Unit unit) => unit == Unit.Price ? Unit.Distance : unit;

        string port = $"{node.Type}:{output.Name}";
        return node.Type switch
        {
            _ when !IsNumber(output.Kind) => Unit.None,
            "ind.math" => UnitOf(node, "a"),
            "ind.slope" => node.Params.GetValueOrDefault("percent") is true ? Unit.None : Difference(UnitOf(node, "value")),
            "ind.distance" => node.Params.GetValueOrDefault("unit") is "percent" ? Unit.None : Difference(UnitOf(node, "value")),
            _ when _distances.Contains(port) => Unit.Distance,
            _ when _sizes.Contains(port) || output.Kind == ValueKind.Quantity => Unit.Size,
            _ when output.Kind == ValueKind.Price || output.Unit == PortUnit.Price => Unit.Price,
            _ => Unit.None,
        };
    }

    private object? Value(DrawnNode node, ParamSpec spec)
    {
        switch ($"{node.Type}.{spec.Name}")
        {
            case "data.bars.candleSeries":
                return node.Id == "n0" ? "main" : "slow";
            case "cond.compare.value":
                return UnitOf(node, "a") switch
                {
                    Unit.Price => new Scaled(Between(980, 1020, 2), Unit.Price),
                    Unit.Distance => new Scaled(Between(-3, 6, 2), Unit.Distance),
                    Unit.Size => new Scaled(Between(0, 60, 1), Unit.Size),
                    _ => new Scaled(Chance(0.5) ? Between(20, 80, 0) : Between(-2, 5, 1), Unit.None),
                };
            case "cond.compare.tolerance":
                return new Scaled(0m, Unit.None);
            case "ind.math.value":
                return node.Params["op"] is "add" or "subtract"
                    ? new Scaled(Between(-5, 5, 2), UnitOf(node, "a"))
                    : new Scaled(Between(0.95, 1.05, 3), Unit.None);
            case "level.pinned.price":
                return new Scaled(Between(970, 1030, 2), Unit.Price);
            case "level.round.step":
                return new Scaled(Pick([1m, 5m, 10m, 25m]), Unit.Distance);
            case "act.grid.sizePerLevel":
                return new Scaled(Between(0.01, 0.8, 2), Unit.Size);
            case "act.dca.maxTotalSize":
                return new Scaled(Chance(0.6) ? 0m : Between(0.5, 8, 2), Unit.Size);
            case "act.dca.firstSize":
                return new Scaled(Between(0.2, 2, 2), Unit.None);
            case "risk.exposure.maxNotional":
                return new Scaled(_random.Next(100, 20_000), Unit.None);
            case "risk.dailyLoss.limit":
                return new Scaled(_random.Next(1, 60), Unit.None);
            case "act.signal.value":
                return new Scaled(1m, Unit.None);
            case "risk.exit.stop":
                string anchor = Pick(["level", "entry", "percent"]);
                return new Dictionary<string, object?> { ["anchor"] = anchor, ["offset"] = Offset(anchor == "percent" ? ["percent"] : ["atr", "percent", "ticks", "price"]) };
            case "risk.exit.target":
                return Offset(["r", "percent", "level", "none"]);
            case "risk.exit.trail":
                return new Dictionary<string, object?>
                {
                    ["enabled"] = Chance(0.6),
                    ["afterR"] = new Scaled(Between(0.2, 2, 1), Unit.None),
                    ["to"] = Pick(["breakeven", "atr", "percent"]),
                    ["value"] = new Scaled(Between(0, 2, 2), Unit.None),
                };
            case "act.order.work" or "act.order.tag" or "act.modify.tag":
                return null;
        }

        return spec.Type switch
        {
            _ when spec.Name == "sizing" => Sizing(),
            _ when spec.Name == "priceType" => null,
            ParamType.Enum => spec.Name == "tif" && Chance(0.7) ? "gtc" : Pick(spec.ChoiceValues),
            ParamType.Bool => Chance(spec.Name == "onlyWhenFlat" ? 0.75 : 0.5),
            ParamType.Time => $"{_random.Next(24):00}:{_random.Next(60):00}",
            ParamType.Object => Offset(spec.Fields!.First(f => f.Name == "unit").ChoiceValues),
            ParamType.Int => spec.Name switch
            {
                "timeStopBars" or "cancelAfterBars" => Chance(0.5) ? 0 : _random.Next(1, 40),
                "levels" => _random.Next(2, 7),
                "count" or "max" or "strength" or "target" or "back" => _random.Next(1, 6),
                _ => _random.Next(2, 31),
            },
            ParamType.Decimal => new Scaled(Near(spec), Unit.None),
            _ => null,
        };
    }

    private Dictionary<string, object?> Sizing()
    {
        string mode = Pick(["fixed", "notional", "percentOfBalance", "riskPercent"]);
        return new()
        {
            ["mode"] = mode,
            ["value"] = mode switch
            {
                "fixed" => new Scaled(Between(0.05, 3, 2), Unit.Size),
                "notional" => new Scaled(_random.Next(50, 5_000), Unit.None),
                "percentOfBalance" => new Scaled(Between(0.5, 40, 1), Unit.None),
                _ => new Scaled(Between(0.05, 1.5, 2), Unit.None),
            },
        };
    }

    private Dictionary<string, object?> Offset(IReadOnlyList<string> units)
    {
        string unit = Pick(units);
        return new()
        {
            ["unit"] = unit,
            ["value"] = unit switch
            {
                "ticks" => new Scaled(_random.Next(1, 400), Unit.None),
                "price" => new Scaled(Between(0.5, 25, 2), Unit.Distance),
                _ => new Scaled(Between(0.3, 4, 2), Unit.None),
            },
        };
    }

    /// <summary>Somewhere around the parameter's default, inside its limits.</summary>
    private decimal Near(ParamSpec spec)
    {
        decimal? Parsed(string? text) => text is null ? null : decimal.Parse(text, CultureInfo.InvariantCulture);
        decimal value = Math.Round((Parsed(spec.Default) ?? 1m) * Between(0.5, 1.8, 3), 3);
        return Math.Min(Math.Max(value, Parsed(spec.Min) ?? value), Parsed(spec.Max) ?? decimal.MaxValue);
    }

    private bool Chance(double probability) => _random.NextDouble() < probability;

    private TItem Pick<TItem>(IReadOnlyList<TItem> items) => items[_random.Next(items.Count)];

    private decimal Between(double low, double high, int decimals) => Math.Round((decimal)(low + ((high - low) * _random.NextDouble())), decimals);
}
