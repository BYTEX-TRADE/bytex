using System.Globalization;

namespace Sireadell.FastKnock.Tool;

/// <summary>
/// <c>binance</c> builds the catalog from Binance's public archive; <c>sample</c> makes candles up for a dry run;
/// <c>check</c> replays a result and finds every pull again; <c>marks</c> judges the pass marks.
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
                "sample" => Sample.Run(Options(args[1..])),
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
        Console.Error.WriteLine("usage: binance --out <download folder> --catalog <path> --symbol BTCUSDT|ETHUSDT|LTCUSDT|XRPUSDT [--from 2019-12] [--to 2026-11]");
        Console.Error.WriteLine("       sample --catalog <path> [--days 400] [--seed 1]");
        Console.Error.WriteLine("       check --result <result.json> --catalog <path> [--mode fastKnock|neverPull|pullSlow]");
        Console.Error.WriteLine("       marks --catalog <path> --fast <result.json> --never <result.json> --slow <result.json> --random <folder of the 50 runs>");
        return 1;
    }

    internal static string Need(Dictionary<string, string> options, string name) =>
        options.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");

    internal static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));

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
