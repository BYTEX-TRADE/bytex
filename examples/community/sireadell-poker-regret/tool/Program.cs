using System.Globalization;

namespace Sireadell.PokerRegret.Tool;

/// <summary>
/// <c>binance</c> builds the real-data catalog from Binance's public archive and <c>sample</c> a made-up one;
/// <c>promise</c> checks pass mark 1 from the log of a run; <c>check</c> replays a result from its fills; <c>marks</c>
/// works out pass marks 2 to 6.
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
                "promise" => Promise.Run(Options(args[1..])),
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
        Console.Error.WriteLine("       sample --catalog <path> [--days 700] [--seed 1]");
        Console.Error.WriteLine("       promise --log <saved log of a run> [--catalog <path>]");
        Console.Error.WriteLine("       check --result <result.json> --catalog <path> [--log <saved log of the run>] [--max-invested 0.60]");
        Console.Error.WriteLine("       marks --catalog <path> --regret <result.json> --constant-mix <r> --no-clip <r> [--trend90 <r>] [--buy-and-hold <r>]");
        return 1;
    }

    internal static string Need(Dictionary<string, string> options, string name) =>
        options.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");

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
