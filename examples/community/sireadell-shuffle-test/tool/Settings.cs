using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;

namespace Sireadell.ShuffleTest.Tool;

/// <summary>The settings a run was made with, read from its configuration file. The defaults are the strategy's.</summary>
public sealed record Settings
{
    public int Window { get; init; } = 42;

    public int Shuffles { get; init; } = 999;

    public decimal PassLevel { get; init; } = 0.05m;

    public decimal StopQuantile { get; init; } = 0.95m;

    public decimal RiskFraction { get; init; } = 0.01m;

    public decimal MaxExposure { get; init; } = 0.50m;

    public long Seed { get; init; } = 20260101L;

    public string Mode { get; init; } = "gate";

    /// <summary>Applies the values that are present in one JSON object: a strategy payload or a batch's parameter set.</summary>
    public Settings With(JsonElement values) => this with
    {
        Window = (int)Value(values, "window", Window),
        Shuffles = (int)Value(values, "shuffles", Shuffles),
        PassLevel = Value(values, "passLevel", PassLevel),
        StopQuantile = Value(values, "stopQuantile", StopQuantile),
        RiskFraction = Value(values, "riskFraction", RiskFraction),
        MaxExposure = Value(values, "maxExposure", MaxExposure),
        Seed = (long)Value(values, "seed", Seed),
        Mode = values.TryGetProperty("mode", out JsonElement mode) ? mode.GetString()! : Mode,
    };

    /// <summary>The window's returns, ending with the bar at <paramref name="last"/> and using nothing after it.</summary>
    public double[] ReturnsUpTo(IReadOnlyList<Bar> bars, int last)
    {
        ArgumentNullException.ThrowIfNull(bars);
        decimal[] closes = new decimal[Window + 1];
        for (int i = 0; i <= Window; i++)
        {
            closes[i] = bars[last - Window + i].Close.Value;
        }

        return ShuffleRule.LogReturns(closes);
    }

    public ShuffleReading Read(double[] returns, long closeTime) =>
        ShuffleRule.Read(returns, Shuffles, StopQuantile, ShuffleRule.SeedFor(Seed, closeTime), Mode == "placebo");

    /// <summary>The Engine writes some numbers as text and some as numbers. Both are read.</summary>
    internal static decimal Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDecimal();

    private static decimal Value(JsonElement values, string name, decimal otherwise) =>
        values.TryGetProperty(name, out JsonElement value) ? Number(value) : otherwise;
}
