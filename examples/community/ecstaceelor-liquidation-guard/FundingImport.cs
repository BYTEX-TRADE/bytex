using System.Globalization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace LiquidationGuard;

/// <summary>
/// Adds funding rates to a catalog, which the <c>catalog import-csv</c> command has no kind for. Each line of a file is
/// <c>milliseconds,rate</c> and the file is named after its pair.
/// </summary>
internal static class FundingImport
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: LiquidationGuard <catalog-directory> <PAIR.csv> ...");
            return 1;
        }

        MarketArchive catalog = new(args[0]);
        foreach (string file in args.Skip(1))
        {
            MarketKey key = MarketKey.Parse($"bx-market:v2/BINANCE/{Path.GetFileNameWithoutExtension(file)}");
            List<FundingRateUpdate> rates = [];
            foreach (string line in await File.ReadAllLinesAsync(file).ConfigureAwait(false))
            {
                string[] fields = line.Split(',');
                UnixNanos time = UnixNanos.FromMilliseconds(long.Parse(fields[0], CultureInfo.InvariantCulture));
                rates.Add(new FundingRateUpdate(key, decimal.Parse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture), null, time, time));
            }

            await catalog.WriteFundingRatesAsync(rates).ConfigureAwait(false);
            Console.WriteLine($"Imported {rates.Count} funding rates for {key}");
        }

        return 0;
    }
}
