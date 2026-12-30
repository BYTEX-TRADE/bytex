using Bytex.Data;

namespace SegregatedCarry.Tests;

/// <summary>Writes the synthetic catalog (BTC on all four venue keys) that the CLI smoke run reads, when CARRY_SMOKE_CATALOG names an empty or new folder.</summary>
public sealed class CliCatalogTests
{
    [Fact]
    public async Task Write_synthetic_catalog()
    {
        string? path = Environment.GetEnvironmentVariable("CARRY_SMOKE_CATALOG");
        if (string.IsNullOrEmpty(path) || Directory.Exists(path))
        {
            return;
        }

        var archive = new MarketArchive(path);
        foreach (bool unified in new[] { false, true })
        {
            // 90 days from 2021-01-01 with a rally, so trims and transfers happen.
            var world = new World { Unified = unified, Hours = 90 * 24, Spot = k => k < 1700 ? 100m + (0.05m * (k % 5)) : 100m + (100m * Math.Min(k - 1700, 400) / 400m) };
            await archive.WriteInstrumentsAsync(world.Instruments());
            List<IData> data = world.Data();
            await archive.WriteBarsAsync(data.OfType<Bar>().Where(b => b.CandleSeries.MarketKey == world.SpotKey).ToList());
            await archive.WriteBarsAsync(data.OfType<Bar>().Where(b => b.CandleSeries.MarketKey == world.PerpKey).ToList());
            await archive.WriteFundingRatesAsync(data.OfType<FundingRateUpdate>().Where(f => f.MarketKey == world.PerpKey).ToList());
            await archive.WriteFundingRatesAsync(data.OfType<FundingRateUpdate>().Where(f => f.MarketKey == world.SpotKey).ToList());
        }
    }
}
