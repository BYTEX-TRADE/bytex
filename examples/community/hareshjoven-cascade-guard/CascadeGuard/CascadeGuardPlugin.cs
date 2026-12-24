using Bytex.Core.Plugins;
using Bytex.Documents.Catalog;

namespace CascadeGuard;

/// <summary>Adds the <c>cascade.guard</c> node to a host that loads this assembly with <c>--plugins</c>.</summary>
public sealed class CascadeGuardPlugin : IPlugin, INodeTypeProvider
{
    public const string Prefix = "cascade";

    public const string GuardType = Prefix + ".guard";

    private const string DocumentResource = "CascadeGuard.Documents.guarded-dip-buyer.json";

    public string Id => "hareshjoven.cascade-guard";

    public string Version => typeof(CascadeGuardPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public string TypePrefix => Prefix;

    public void Register(IPluginRegistry registry)
    {
    }

    public static string ExampleDocumentJson()
    {
        using Stream stream = typeof(CascadeGuardPlugin).Assembly.GetManifestResourceStream(DocumentResource)
            ?? throw new InvalidOperationException($"'{DocumentResource}' is not embedded.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    public IEnumerable<NodeTypeDescriptor> NodeTypes()
    {
        yield return new NodeTypeDescriptor
        {
            Type = GuardType,
            Kind = NodeKind.Custom,
            DisplayName = "Cascade guard",
            Description = "Counts three warnings of a liquidation cascade: crowded funding, a volatility jump and a break of the recent range. Trips when enough of them agree, and stays tripped until they have been quiet for a while.",
            FaceTemplate = "Safe until {minSignals} of 3 cascade warnings agree",
            Inputs =
            [
                new PortSpec("bars", ValueKind.Bars, Required: true, Label: "bars"),
                new PortSpec("funding", ValueKind.Series, Required: true, Label: "funding rate", Description: "wire data.funding:rate here"),
            ],
            Outputs =
            [
                new PortSpec("safe", ValueKind.Bool, Description: "true while trading is allowed; false until the bar windows are full"),
                new PortSpec("tripped", ValueKind.Pulse, Description: "fires on the bar the guard trips"),
                new PortSpec("signals", ValueKind.Series, Description: "how many of the three warnings are on, 0 to 3"),
                new PortSpec("volRatio", ValueKind.Series, Description: "recent true range over its baseline"),
                new PortSpec("fundingPercentile", ValueKind.Series, Description: "where the current rate ranks among past ones, 0 to 100"),
                new PortSpec("rangeBreak", ValueKind.Bool, Description: "the close is outside the prior range on the watched side"),
            ],
            Params =
            [
                new ParamSpec
                {
                    Name = "protect",
                    Type = ParamType.Enum,
                    Default = "long",
                    Label = "Protects",
                    Choices =
                    [
                        new ChoiceSpec { Value = "long", Label = "Longs", Description = "Watches for high funding and a break below the range." },
                        new ChoiceSpec { Value = "short", Label = "Shorts", Description = "Watches for low funding and a break above the range." },
                    ],
                },
                Int("lookback", "288", "10", "Baseline window", "bars", "Bars in the range and the volatility baseline, the current one included."),
                Int("fast", "6", "1", "Recent window", "bars", "Newest bars whose true range is compared with the rest of the lookback."),
                Number("volJump", "3", "1", null, "0.1", "Volatility jump at", "times the baseline", "The ratio at which volatility counts as a warning."),
                Int("fundingWindow", "90", "2", "Funding history", "settlements", "Past rates the current one is ranked against. No funding warning until this many have been seen."),
                Int("fundingHours", "8", "1", "Funding interval", "hours", "Hours between settlements; one rate is remembered per interval."),
                Number("fundingPercentile", "90", "50", "100", "1", "Crowded funding at", "percentile", "The rank at which funding counts as a warning. For shorts it is measured from the bottom."),
                Int("minSignals", "2", "1", "Warnings to trip", null, "How many of the three have to agree. 4 can never happen, which turns the guard off for a comparison run.", "4"),
                Int("cooldownBars", "144", "1", "Quiet bars to release", "bars", "Bars in a row below the trip count before trading is allowed again."),
            ],
            Factory = ctx => new CascadeGuardNode(ctx),
        };
    }

    private static ParamSpec Int(string name, string value, string min, string label, string? unit, string description, string? max = null) => new()
    {
        Name = name,
        Type = ParamType.Int,
        Default = value,
        Min = min,
        Max = max,
        Step = "1",
        Label = label,
        Unit = unit,
        Description = description,
    };

    private static ParamSpec Number(string name, string value, string min, string? max, string step, string label, string unit, string description) => new()
    {
        Name = name,
        Type = ParamType.Decimal,
        Default = value,
        Min = min,
        Max = max,
        Step = step,
        Label = label,
        Unit = unit,
        Description = description,
    };
}
