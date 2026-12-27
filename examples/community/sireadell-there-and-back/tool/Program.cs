using System.Globalization;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>
/// <c>rank</c> lists the coins by volume before a date; <c>binance</c> builds the catalog from Binance's public archive
/// and <c>sample</c> a made-up one; <c>check</c> replays a saved run without the strategy's code; <c>baskets</c> and
/// <c>controls</c> run many small variants in that replay; <c>marks</c> judges the pass marks.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return args.Length == 0 ? Usage() : args[0] switch
            {
                "rank" => Ranking.Run(Options(args[1..])),
                "binance" => Binance.Run(Options(args[1..])),
                "sample" => Sample.Run(Options(args[1..])),
                "check" => Check.Run(Options(args[1..])),
                "baskets" => Baskets.Run(Options(args[1..])),
                "controls" => Controls.Run(Options(args[1..])),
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
        Console.Error.WriteLine("usage: binance --list <ranking.csv> --from <yyyy-MM-dd> --to <yyyy-MM-dd> --out <download folder> --catalog <path> [--top 10] [--ended last|zero] [--follow MATIC=POL] [--base <url>]");
        Console.Error.WriteLine("       rank --symbols <file> --before <yyyy-MM-dd> --out <download folder> --csv <ranking.csv> [--base <url>]");
        Console.Error.WriteLine("       sample --catalog <path> [--days 800] [--seed 1]");
        Console.Error.WriteLine("       check --config <run.json> --result <result.json> --catalog <path>");
        Console.Error.WriteLine("       baskets --list <ranking.csv> --catalog <path> --csv <file> [--count 500] [--seed 20240101] [--engine 10]");
        Console.Error.WriteLine("       controls --list <ranking.csv> --catalog <path> [--top 10] [--random 100] [--shuffles 200] [--seed 20240101]");
        Console.Error.WriteLine("       marks --rule <result.json> --untouched <result.json> --config <run.json> --catalog <path> --baskets <file>");
        return 1;
    }

    internal static string Need(Dictionary<string, string> options, string name) =>
        options.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");

    internal static int Number(Dictionary<string, string> options, string name, int otherwise) =>
        options.TryGetValue(name, out string? text) ? int.Parse(text, CultureInfo.InvariantCulture) : otherwise;

    internal static DateOnly Date(Dictionary<string, string> options, string name) => DateOnly.ParseExact(Need(options, name), "yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));

    internal static bool Say(bool passed, FormattableString text)
    {
        Console.WriteLine((passed ? "PASS " : "FAIL ") + FormattableString.Invariant(text));
        return passed;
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
