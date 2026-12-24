using System.Globalization;
using System.Text.Json;

namespace Sireadell.ShuffleTest.Tool;

/// <summary>
/// <c>calibrate</c> measures how often the test passes on moves that have no order in them; <c>binance</c> builds the
/// real-data catalog; <c>check</c> replays one result from its fills and candles; <c>judge</c> replays the strategy and
/// its controls and applies the marks that were set before the first run.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return args.Length == 0 ? Usage() : args[0] switch
            {
                "calibrate" => Calibrate.Run(Options(args[1..])),
                "binance" => Binance.Run(Options(args[1..])),
                "check" => Check.Run(Options(args[1..])),
                "judge" => Judge.Run(Options(args[1..])),
                _ => Usage(),
            };
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException or IOException
            or HttpRequestException or JsonException or KeyNotFoundException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: calibrate [--bars 200000] [--generator-seed 7] [--seed 20260101]");
        Console.Error.WriteLine("       binance --out <download folder> --catalog <path> [--symbol BTCUSDT] [--from 2020-01] [--to 2025-12]");
        Console.Error.WriteLine("       check --config <backtest.json> --result <result.json> [--catalog <path>]");
        Console.Error.WriteLine("       judge --batch <batch.json> --reports <folder with the runs> [--catalog <path>]");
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

    internal static string Required(Dictionary<string, string> options, string name) =>
        options.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");

    internal static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
