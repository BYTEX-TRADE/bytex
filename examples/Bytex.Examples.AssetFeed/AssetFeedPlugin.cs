using Bytex.Core.Plugins;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;

namespace Bytex.Examples.AssetFeed;

/// <summary>
/// One node type, <c>assetfeed.daily</c>: how often an asset was mentioned on a day and the AssetFeed Sentiment Index
/// (0 very bearish, 100 very bullish), read from a file made by the download command.
/// </summary>
public sealed class AssetFeedPlugin : IPlugin, INodeTypeProvider
{
    public const string Prefix = "assetfeed";

    private const string DocumentResource = "Bytex.Examples.AssetFeed.Documents.mood-above.json";

    public string Id => "bytex.examples.assetfeed";

    public string Version => typeof(AssetFeedPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public string TypePrefix => Prefix;

    public void Register(IPluginRegistry registry)
    {
    }

    public static string ExampleDocumentJson()
    {
        using Stream stream = typeof(AssetFeedPlugin).Assembly.GetManifestResourceStream(DocumentResource)
            ?? throw new InvalidOperationException($"The example document '{DocumentResource}' is not embedded.");
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    public IEnumerable<NodeTypeDescriptor> NodeTypes()
    {
        yield return new NodeTypeDescriptor
        {
            Type = Prefix + ".daily",
            Kind = NodeKind.Custom,
            DisplayName = "Daily mentions and sentiment",
            Description = "Mentions and sentiment of one asset for an earlier day, read from a downloaded file. No value when the file has none for that day.",
            FaceTemplate = "Mentions and sentiment from {file}",
            Inputs = [new PortSpec("bars", ValueKind.Bars, Required: true, Label: "bars")],
            Outputs =
            [
                new PortSpec("mentions", ValueKind.Series, Label: "mentions", Description: "mentions on that day"),
                new PortSpec("mood", ValueKind.Series, Label: "sentiment", Description: "0 very bearish, 100 very bullish"),
            ],
            Params =
            [
                new ParamSpec
                {
                    Name = "file",
                    Type = ParamType.String,
                    Required = true,
                    Label = "Data file",
                    Description = "A file made by the download command. A relative path starts at the working directory.",
                },
                new ParamSpec
                {
                    Name = "lagDays",
                    Type = ParamType.Int,
                    Default = "2",
                    Min = "1",
                    Step = "1",
                    Label = "Days behind",
                    Unit = "days",
                    Description = "A bar dated T reads day T minus this, so a backtest does not see a count before it could have been published.",
                },
            ],
            Factory = ctx => new DailyNode(ctx),
        };
    }
}

/// <summary>The file is read once, when the strategy is built. What a bar sees depends only on its own date.</summary>
internal sealed class DailyNode : INodeEvaluator
{
    private readonly Dictionary<DateOnly, DailyPoint> _days;
    private readonly int _lagDays;

    public DailyNode(NodeBuildContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        string file = ctx.Params.StrOrNull("file")
            ?? throw new InvalidOperationException("assetfeed.daily needs a 'file' parameter.");

        _days = DailySeries.Load(file).Series.ToDictionary(point => point.Date);
        _lagDays = Math.Max(1, ctx.Params.Int("lagDays", 2));
    }

    public void Evaluate(EvalContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        DateOnly day = DateOnly.FromDateTime(ctx.Bar.EventTime.ToDateTimeUtc()).AddDays(-_lagDays);
        DailyPoint? point = _days.GetValueOrDefault(day);

        // Null and not zero: a condition reading a missing value is false rather than comparing against nothing.
        ctx.Set("mentions", point?.Mentions);
        ctx.Set("mood", point?.Mood);
    }
}
