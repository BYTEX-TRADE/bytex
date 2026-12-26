using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Floorkeeper.Tool.Runs;

/// <summary>
/// One stream of prices a run reads and where Binance publishes it: the hourly bars of a market, or its funding rates
/// when there is no <paramref name="Bars"/> series.
/// </summary>
internal sealed record Feed(MarketKey Market, CandleSeries? Bars)
{
    private const string _perpEnding = "-PERP";

    public bool IsPerp => Market.Symbol.Value.EndsWith(_perpEnding, StringComparison.Ordinal);

    /// <summary>The name Binance uses, which is the same in both markets.</summary>
    public string Symbol => IsPerp ? Market.Symbol.Value[..^_perpEnding.Length] : Market.Symbol.Value;

    public string MonthlyFile(DateOnly month) => FilePath("monthly", month.ToString("yyyy-MM", CultureInfo.InvariantCulture));

    public string DailyFile(DateOnly day) => FilePath("daily", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private string FilePath(string period, string date)
    {
        string folder = $"{(IsPerp ? "futures/um" : "spot")}/{period}";
        return Bars is null
            ? $"{folder}/fundingRate/{Symbol}/{Symbol}-fundingRate-{date}.zip"
            : $"{folder}/klines/{Symbol}/1h/{Symbol}-1h-{date}.zip";
    }
}
