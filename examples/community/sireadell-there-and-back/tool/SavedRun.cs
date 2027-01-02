using System.Globalization;
using System.Text.Json;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>What a run file asks for and what the Engine saved, read without the Engine's own types.</summary>
public sealed record SavedRun(string[] Coins, Plan Plan, IReadOnlyList<(long At, string Coin, decimal Change, decimal Price, decimal Fee)> Fills, IReadOnlyDictionary<long, decimal> Equity, int Unfilled, long End)
{
    public static SavedRun Read(string config, string result)
    {
        (string[] coins, Plan plan, long end) = Settings(config);
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllBytes(result));
        JsonElement root = saved.RootElement;
        Dictionary<string, string> names = coins.ToDictionary(c => Binance.Key(c).ToString(), c => c, StringComparer.Ordinal);
        List<(long, string, decimal, decimal, decimal)> fills = [.. root.GetProperty("fills").EnumerateArray().Select(f => (
            f.GetProperty("eventTime").GetInt64(), names[f.GetProperty("marketKey").GetString()!],
            Number(f.GetProperty("lastQty")) * (f.GetProperty("side").GetString() == "buy" ? 1m : -1m),
            Number(f.GetProperty("lastPx")), Number(f.GetProperty("commission"))))];
        Dictionary<long, decimal> equity = [];
        foreach (JsonElement point in root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray())
        {
            equity[point.GetProperty("timestamp").GetInt64()] = Number(point.GetProperty("equity"));
        }

        return new SavedRun(coins, plan, fills, equity, root.GetProperty("orders").EnumerateArray().Count(o => o.GetProperty("status").GetString() != "filled"), end);
    }

    /// <summary>The coins and settings of a run file. The fee that the venue charges must be the one the rule counts on.</summary>
    public static (string[] Coins, Plan Plan, long End) Settings(string config)
    {
        using JsonDocument file = JsonDocument.Parse(File.ReadAllBytes(config));
        JsonElement venue = file.RootElement.GetProperty("venues")[0];
        JsonElement payload = file.RootElement.GetProperty("strategies")[0].GetProperty("payload");
        Plan plan = new()
        {
            Split = payload.GetProperty("split").GetString()!,
            Trigger = payload.GetProperty("trigger").GetString()!,
            MinHarvest = payload.GetProperty("minHarvest").GetDecimal(),
            EveryDays = payload.GetProperty("everyDays").GetInt32(),
            Cost = payload.GetProperty("cost").GetDecimal(),
            MinOrder = payload.GetProperty("minOrder").GetDecimal(),
            Balance = Number(venue.GetProperty("startingBalances")[0]),
        };
        if (Number(venue.GetProperty("feeModel").GetProperty("rate")) != plan.Cost)
        {
            throw new InvalidOperationException("The venue charges another cost than the rule counts on.");
        }

        return ([.. payload.GetProperty("coins").EnumerateArray().Select(c => c.GetString()!)], plan,
            file.RootElement.GetProperty("data")[0].TryGetProperty("end", out JsonElement end) ? end.GetInt64() : long.MaxValue);
    }

    /// <summary>A number the Engine wrote as a number, as text, or as money ("39.99 USDT").</summary>
    private static decimal Number(JsonElement value) => decimal.Parse(
        value.ValueKind == JsonValueKind.String ? value.GetString()!.Split(' ')[0] : value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);
}
