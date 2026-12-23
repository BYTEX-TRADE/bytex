using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model.Data;
using Bytex.Data;

namespace Sireadell.DrawdownFloor.Tool;

/// <summary>
/// <c>catalog</c> writes the regime markets the robustness batches run over; <c>check</c> replays a result from its
/// fills and the catalog's candles, and measures the floor the strategy promises; <c>summary</c> condenses a batch
/// table; <c>binance</c> builds the real-data catalog from Binance's public archive.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return args.Length == 0 ? Usage() : args[0] switch
            {
                "catalog" => WriteCatalog(args[1..]),
                "check" => Check.Run(Options(args[1..])),
                "summary" => Summary.Run(Options(args[1..])),
                "binance" => Binance.Run(Options(args[1..])),
                _ => Usage(),
            };
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException or IOException or HttpRequestException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: catalog <path> [--bars 20000] [--seeds 1-10]");
        Console.Error.WriteLine("       check --result <result.json> --catalog <path> --candle-series <id> [--floor 0.90] [--window-days 30] [--tolerance 0.01]");
        Console.Error.WriteLine("       summary --batch <batch_USDT.csv>");
        Console.Error.WriteLine("       binance --out <download folder> --catalog <path> [--from 2018-01] [--to 2026-11]");
        return 1;
    }

    private static int WriteCatalog(string[] args)
    {
        if (args.Length == 0)
        {
            return Usage();
        }

        Dictionary<string, string> options = Options(args[1..]);
        int bars = int.Parse(options.GetValueOrDefault("bars", "20000"), CultureInfo.InvariantCulture);
        string[] range = options.GetValueOrDefault("seeds", "1-10").Split('-');
        int first = int.Parse(range[0], CultureInfo.InvariantCulture);
        int last = int.Parse(range[^1], CultureInfo.InvariantCulture);

        MarketArchive catalog = new(args[0]);
        using IncrementalHash fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string regime in Regimes.Names)
        {
            for (int seed = first; seed <= last; seed++)
            {
                IReadOnlyList<Bar> series = Regimes.Make(regime, seed, bars);
                catalog.WriteInstrumentsAsync([Regimes.Pair(Regimes.Symbol(regime, seed))]).GetAwaiter().GetResult();
                catalog.WriteBarsAsync(series).GetAwaiter().GetResult();
                foreach (Bar bar in series)
                {
                    fingerprint.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
                        $"{bar.CandleSeries},{bar.EventTime.Value},{bar.Open},{bar.High},{bar.Low},{bar.Close},{bar.Volume}\n")));
                }

                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{series[0].CandleSeries}  {series.Count} bars  first open {series[0].Open}  last close {series[^1].Close}"));
            }
        }

        Console.WriteLine($"candle fingerprint (SHA-256 of every candle in the order written): {Convert.ToHexStringLower(fingerprint.GetHashAndReset())}");
        return 0;
    }

    internal static Dictionary<string, string> Options(string[] args)
    {
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
            {
                throw new ArgumentException($"Expected --name value pairs, got '{args[i]}'.");
            }

            options[args[i][2..]] = args[++i];
        }

        return options;
    }
}
