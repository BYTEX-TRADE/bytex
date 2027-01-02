using System.Globalization;
using System.Text.Json;

namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>One order as the Engine reported it: the moment it was sent, in nanoseconds, and what it filled.</summary>
public readonly record struct SavedOrder(string Market, long Sent, long End, decimal Price, decimal Coins);

/// <summary>One strategy of a run file with its settings, and its filled orders.</summary>
public sealed record Arm(string Id, string Pick, int Shift, int Delay, string[] Markets, decimal[] Amounts, decimal MinShare, IReadOnlyList<SavedOrder> Orders)
{
    public Hours Hours => new(47, 48 + Delay, 60 + Delay);

    /// <summary>What a run file asks to be bought when: null is the rule.</summary>
    public bool? First => Pick switch
    {
        "rule" => null,
        "sunday" => true,
        "monday" => false,
        _ => throw new InvalidOperationException($"{Id}: pick is rule, sunday or monday, not {Pick}."),
    };
}

/// <summary>What a run file asks for and what the Engine saved, read without the Engine's own types.</summary>
public sealed record SavedRun(string RunId, IReadOnlyList<Arm> Arms, int Faulted)
{
    public static SavedRun Read(string config, string? result, string reports)
    {
        using JsonDocument file = JsonDocument.Parse(File.ReadAllBytes(config));
        string id = file.RootElement.GetProperty("engine").GetProperty("runId").GetString()!;
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllBytes(result ?? Path.Combine(reports, id, "result.json")));
        JsonElement root = saved.RootElement;
        if (root.GetProperty("runId").GetString() != id)
        {
            throw new InvalidOperationException($"The result is of run {root.GetProperty("runId").GetString()}, the run file of {id}.");
        }

        Dictionary<string, long> sent = root.GetProperty("orders").EnumerateArray().ToDictionary(o => o.GetProperty("clientOrderId").GetString()!, o => o.GetProperty("createdTime").GetInt64(), StringComparer.Ordinal);
        ILookup<string, SavedOrder> fills = root.GetProperty("fills").EnumerateArray().ToLookup(f => f.GetProperty("strategyId").GetString()!, f => new SavedOrder(
            f.GetProperty("marketKey").GetString()!.Split('/')[^1], sent[f.GetProperty("clientOrderId").GetString()!],
            f.GetProperty("eventTime").GetInt64() / Tool.Markets.Hour, Number(f.GetProperty("lastPx")), Number(f.GetProperty("lastQty")) * (f.GetProperty("side").GetString() == "buy" ? 1m : -1m)));
        List<Arm> arms = [];
        foreach (JsonElement strategy in file.RootElement.GetProperty("strategies").EnumerateArray())
        {
            JsonElement p = strategy.GetProperty("payload");
            string name = p.GetProperty("strategyId").GetString()!;
            arms.Add(new Arm(name, p.GetProperty("pick").GetString()!, p.GetProperty("shiftDays").GetInt32(), p.GetProperty("delayHours").GetInt32(),
                [.. p.GetProperty("markets").EnumerateArray().Select(m => m.GetString()!)], [.. p.GetProperty("amounts").EnumerateArray().Select(a => a.GetDecimal())],
                p.GetProperty("minShare").GetDecimal(), [.. fills[name]]));
        }

        return new SavedRun(id, arms, root.GetProperty("faultedStrategies").GetArrayLength());
    }

    /// <summary>A number the Engine wrote as a number, as text, or as money ("39.99 USDT").</summary>
    private static decimal Number(JsonElement value) => decimal.Parse(
        value.ValueKind == JsonValueKind.String ? value.GetString()!.Split(' ')[0] : value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);
}
