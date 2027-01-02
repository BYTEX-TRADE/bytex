namespace Sireadell.RentClock.Tool;

/// <summary>
/// <c>binance</c> builds the catalog from Binance's public archive; <c>check</c> replays a result from its fills and the
/// catalog's candles; <c>marks</c> scores every trade of each run in R and judges the five pass marks.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return args.Length == 0 ? Usage() : args[0] switch
            {
                "binance" => Binance.Run(Options(args[1..])),
                "check" => Check.Run(Options(args[1..])),
                "marks" => Marks.Run(Options(args[1..])),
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
        Console.Error.WriteLine("usage: binance --out <download folder> --catalog <path> [--symbol BTCUSDT|ETHUSDT] [--from 2018-01] [--to 2026-11]");
        Console.Error.WriteLine("       check --result <result.json> --catalog <path> --candle-series <id> [--coin BTC]");
        Console.Error.WriteLine("       marks --reports <folder with the arms and days batches>  (or --result <result.json> for one run)");
        return 1;
    }

    private static Dictionary<string, string> Options(string[] args)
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
