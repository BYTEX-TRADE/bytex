namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>
/// <c>binance</c> builds the real-data catalog from Binance's public archive and <c>sample</c> a made-up one;
/// <c>promise</c> judges pass marks 1 to 4 on the funding history; <c>money</c> judges marks 5 and 6 from two saved
/// runs; <c>check</c> replays one saved run from its fills.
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
                "money" => Check.Money(Options(args[1..])),
                "check" => Check.Run(Options(args[1..])),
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
        Console.Error.WriteLine("usage: binance --out <download folder> --catalog <path> [--set a|b] [--from 2020-03] [--to 2026-11] [--extra-fee 0]");
        Console.Error.WriteLine("       sample --catalog <path> [--days 400] [--seed 1]");
        Console.Error.WriteLine("       promise --catalog <path> [--set a|b|sample] [--fee 0.0015]");
        Console.Error.WriteLine("       money --catalog <path> --bucket <result.json> --hold <result.json>");
        Console.Error.WriteLine("       check --result <result.json> --catalog <path> [--rule bucket|forecast|alwaysOn|sign|coinOnly] [--fee 0.0015]");
        return 1;
    }

    internal static string Need(Dictionary<string, string> options, string name) =>
        options.GetValueOrDefault(name) ?? throw new ArgumentException($"--{name} is required.");

    internal static string[] CoinList(Dictionary<string, string> options) => options.GetValueOrDefault("set", "a") switch
    {
        "a" => Coins.SetA,
        "b" => Coins.SetB,
        "sample" => Sample.Codes,
        string other => throw new ArgumentException($"There is a set a and a set b, not {other}."),
    };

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
