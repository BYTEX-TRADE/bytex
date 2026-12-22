using System.Globalization;

namespace ListingFade.Tool;

/// <summary>Command line of the entry: <c>prepare</c> builds a catalog and its run configuration, <c>verify</c> checks a result, <c>universe</c> rebuilds the list of listings.</summary>
public static class Program
{
    /// <summary>Everything written locally goes under this git-ignored directory of the repository root.</summary>
    public const string DataRoot = "data/listing-fade";

    public const string EntryRoot = "examples/community/duongnq2798-listing-fade";

    public static async Task<int> Main(string[] args)
    {
        try
        {
            Options options = Options.Parse(args.Skip(1));
            return args.FirstOrDefault() switch
            {
                "prepare" => await Prepare.RunAsync(options),
                "verify" => await Verify.RunAsync(options),
                "universe" => args.Length == 1 ? await Universe.RunAsync() : throw new ArgumentException("universe takes no options."),
                _ => Usage(),
            };
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidDataException or IOException or HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    private static int Usage()
    {
        Console.Error.WriteLine("""
            Run from the repository root.

            prepare [--period holdout|development] [--series listing|established-1|established-2|established-3]
                    [--name <run>] [--param <key>=<value>]... [--taker-fee 0.0005] [--volume-share 0.1|off]
                    [--bar-execution ohlcPath|highFirst|lowFirst] [--funding daily|settlement]
            verify  [--run <run>] [--against <run>,<run>...] [--reports reports]
            universe

            A run that changes a parameter, a cost or a fill rule needs its own --name.
            Without --run, verify checks the committed configuration and compares with the committed result.
            universe rebuilds universe.csv from the archive's file list and exclusions.csv and compares it.
            """);
        return 2;
    }
}

/// <summary>Parsed <c>--key value</c> pairs; <c>--param</c> may repeat.</summary>
public sealed class Options
{
    private static readonly string[] Variations = ["taker-fee", "volume-share", "bar-execution", "funding"];
    private static readonly string[] Known = ["param", "period", "series", "name", "run", "against", "reports", .. Variations];

    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public SortedDictionary<string, decimal> Parameters { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether an option asks for anything but the shipped rules, costs and fills.</summary>
    public bool ChangesTheRun => Parameters.Count > 0 || Variations.Any(_values.ContainsKey);

    public static Options Parse(IEnumerable<string> args)
    {
        Options options = new();
        string? key = null;
        foreach (string arg in args)
        {
            if (key is null)
            {
                key = arg.StartsWith("--", StringComparison.Ordinal) && Known.Contains(arg[2..]) ? arg[2..] : throw new ArgumentException($"There is no option '{arg}'.");
                continue;
            }

            if (key == "param")
            {
                string[] pair = arg.Split('=', 2);
                options.Parameters[pair[0]] = decimal.Parse(pair.ElementAtOrDefault(1) ?? throw new ArgumentException($"--param needs key=value, got '{arg}'."), NumberStyles.Number, CultureInfo.InvariantCulture);
            }
            else
            {
                options._values[key] = arg;
            }

            key = null;
        }

        return key is null ? options : throw new ArgumentException($"--{key} needs a value.");
    }

    public string Get(string key, string fallback) => _values.GetValueOrDefault(key, fallback);

    public string? Find(string key) => _values.GetValueOrDefault(key);
}
