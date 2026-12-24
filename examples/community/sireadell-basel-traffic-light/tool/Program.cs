namespace Sireadell.BaselTrafficLight.Tool;

/// <summary>
/// <c>binance</c> builds the daily catalog from Binance's public archive; <c>check</c> works a saved result out again
/// without the strategy's code; <c>compare</c> runs the rule beside its controls at the same average exposure and
/// measures the pass marks.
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
                "compare" => Compare.Run(Options(args[1..])),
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
        Console.Error.WriteLine("usage: binance --out <download folder> --catalog <path> [--symbol BTCUSDT] [--from 2017-08] [--to 2026-11]");
        Console.Error.WriteLine("       check --result <result.json> --catalog <path> --candle-series <id> [--window 250] [--band 0.05] [--cool-off 10] [--daily <out.csv>]");
        Console.Error.WriteLine("       compare --catalog <path> [--symbols BTCUSDT,ETHUSDT]");
        return 1;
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
