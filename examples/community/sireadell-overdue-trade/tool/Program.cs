using System.Globalization;

namespace Sireadell.OverdueTrade.Tool;

/// <summary>
/// <c>binance</c> builds the real-data catalog from Binance's public archive; <c>check</c> replays a result from its
/// fills; <c>overdue</c>, <c>marks</c> and <c>theory</c> each work out pass marks, 1, 2 with 3, and 4.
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
                "overdue" => Overdue.Run(Options(args[1..])),
                "marks" => Marks.Run(Options(args[1..])),
                "theory" => TheoryCheck.Run(Options(args[1..])),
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
        Console.Error.WriteLine("       check --result <result.json> --catalog <path> --candle-series <id> [--stop 0.08] [--target 0.16]");
        Console.Error.WriteLine("       overdue --results \"<result.json>|<candle series>,...\" --catalog <path> [--stop 0.08] [--target 0.16] [--fee 0.001]");
        Console.Error.WriteLine("       marks --catalog <path> --btc-movement <r> --btc-none <r> --btc-bars <r> --eth-movement <r> --eth-none <r> --eth-bars <r>");
        Console.Error.WriteLine("       theory [--seeds 200] [--bars 20000] [--room 3000] [--stop 0.008] [--target 0.016]");
        return 1;
    }

    internal static string Need(Dictionary<string, string> options, string name) =>
        options.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");

    internal static decimal Decimal(Dictionary<string, string> options, string name, decimal otherwise) =>
        options.TryGetValue(name, out string? text) ? decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : otherwise;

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
