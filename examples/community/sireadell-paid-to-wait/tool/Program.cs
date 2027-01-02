using System.Globalization;

namespace Sireadell.PaidToWait.Tool;

/// <summary>
/// <c>binance</c> builds the real-data catalog from Binance's public archive and <c>sample</c> a made-up one. <c>check</c>
/// replays a saved run from its fills and turns its coins into dollars, <c>tickets</c> lists every waiting spell,
/// <c>gap</c> compares a run with the same rule waiting in USDT, and <c>marks</c> judges the pass marks.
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
                "tickets" => Tickets.Run(Options(args[1..])),
                "gap" => Marks.Gap(Options(args[1..])),
                "marks" => Marks.Run(Options(args[1..])),
                _ => Usage(),
            };
        }
        catch (AggregateException e)
        {
            Console.Error.WriteLine(e.InnerException!.Message);
            return 2;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException or IOException or HttpRequestException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: binance --out <download folder> --catalog <path> [--set main|thin] [--from 2023-12] [--to 2026-11] [--spot-from 2022-09] [--perpetual yes|no] [--base https://data.binance.vision]");
        Console.Error.WriteLine("       sample --catalog <path> [--days 900] [--seed 1]");
        Console.Error.WriteLine("       check --result <result.json> --catalog <path> [--from 2024-01-01] [--days 200] [--lag 0] [--delay 0] [--extra 0] [--csv <file>]");
        Console.Error.WriteLine("       tickets --result <result.json> --catalog <path> [--from 2024-01-01] [--extra 0]");
        Console.Error.WriteLine("       gap --run <result.json> --idle <result.json> --catalog <path> [--from 2024-01-01] [--to <day>] [--extra 0]");
        Console.Error.WriteLine("       marks --catalog <path> --run <result.json> --idle <..> --dear <..> --dear-idle <..> --late <..> --late-idle <..> [--from 2024-01-01]");
        Console.Error.WriteLine("       --extra is what a run charges per fill on top of the usual fees and slippage: 0.0004 in the runs with three times the slippage");
        return 1;
    }

    internal static string Need(Dictionary<string, string> options, string name) =>
        options.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");

    internal static string[] CoinList(Dictionary<string, string> options) => options.GetValueOrDefault("set", "main") switch
    {
        "main" => Markets.Main,
        "thin" => Markets.Thin,
        string other => throw new ArgumentException($"There is a set main and a set thin, not {other}."),
    };

    internal static decimal Decimal(Dictionary<string, string> options, string name, string otherwise) =>
        decimal.Parse(options.GetValueOrDefault(name, otherwise), NumberStyles.Float, CultureInfo.InvariantCulture);

    internal static int Whole(Dictionary<string, string> options, string name, string otherwise) =>
        int.Parse(options.GetValueOrDefault(name, otherwise), NumberStyles.Integer, CultureInfo.InvariantCulture);

    internal static long From(Dictionary<string, string> options) =>
        Markets.At(DateOnly.ParseExact(options.GetValueOrDefault("from", "2024-01-01"), "yyyy-MM-dd", CultureInfo.InvariantCulture));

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
