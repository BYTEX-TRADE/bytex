using System.Text.Json;

namespace Bytex.Examples.AssetFeed;

/// <summary>One UTC day. A null means the source had no value for that day, which is not the same as zero.</summary>
public sealed record DailyPoint(DateOnly Date, decimal? Mentions, decimal? Mood);

/// <summary>
/// The data file a run reads. It is written once by the download command, so a backtest of the same file gives the same
/// answer and no run touches the network.
/// </summary>
public sealed record DailySeries(string Class, string Identifier, IReadOnlyList<DailyPoint> Series)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static DailySeries Load(string path)
    {
        DailySeries? series = JsonSerializer.Deserialize<DailySeries>(File.ReadAllText(path), Json);
        return series?.Series is null
            ? throw new InvalidDataException($"'{path}' is not a daily series file. Create it with the download command.")
            : series;
    }
}
