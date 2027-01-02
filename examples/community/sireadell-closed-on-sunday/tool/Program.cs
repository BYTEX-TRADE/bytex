using System.Globalization;

namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>
/// <c>binance</c> builds a catalog from Binance's public archive and <c>sample</c> a made-up one; <c>check</c> works a saved
/// run out again and prints what each purchase cost; <c>marks</c> judges the pass marks; <c>controls</c> tries other hours,
/// random choices and dearer Sundays.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return args.Length == 0 ? Usage() : args[0] switch
            {
                "binance" => Import.Run(Options(args[1..])),
                "sample" => Sample.Run(Options(args[1..])),
                "check" => Check.Run(Options(args[1..])),
                "marks" => Marks.Run(Options(args[1..])),
                "controls" => Controls.Run(Options(args[1..])),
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
        Console.Error.WriteLine("usage: binance --out <download folder> --catalog <path> [--set all|main|second|development|coins] [--from 2024-01] [--to 2026-11] [--list <file>] [--base <url>]");
        Console.Error.WriteLine("       sample --catalog <path> [--set main] [--weeks 110] [--seed 1]");
        Console.Error.WriteLine("       check --config <run.json> --catalog <path> [--reports ./reports | --result <result.json>] [--csv <file>]");
        Console.Error.WriteLine("       marks --rule <run.json> --fixed <run.json> --weekdays <run.json> [--second <run.json> --second-fixed <run.json>] --catalog <path> [--reports ./reports] [--only main]");
        Console.Error.WriteLine("       controls --rule <run.json> --catalog <path> [--only main] [--random 1000] [--seed 1]");
        return 1;
    }

    internal static string Need(Dictionary<string, string> options, string name) =>
        options.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");

    internal static int Number(Dictionary<string, string> options, string name, int otherwise) =>
        options.TryGetValue(name, out string? text) ? int.Parse(text, CultureInfo.InvariantCulture) : otherwise;

    internal static DateOnly Month(Dictionary<string, string> options, string name, string otherwise) =>
        DateOnly.ParseExact(options.GetValueOrDefault(name, otherwise) + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);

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
