using System.Globalization;
using System.Text.RegularExpressions;

namespace Sireadell.DrawdownFloor.Tool;

/// <summary>
/// Reads a batch table the Engine wrote (<c>*_USDT.csv</c>) and prints one line per setting and market regime: how
/// many runs, the mean, lowest and highest return, and the mean and worst maximum drawdown. Every figure in the
/// README's robustness tables is a line of this output.
/// </summary>
internal static partial class Summary
{
    public static int Run(Dictionary<string, string> options)
    {
        string path = options.GetValueOrDefault("batch") ?? throw new ArgumentException("--batch <batch_USDT.csv> is required.");
        string[] lines = File.ReadAllLines(path);
        string[] header = lines[0].Split(',');
        int instrument = Array.IndexOf(header, "Instrument");
        int period = Array.IndexOf(header, "Period");
        int parameters = Array.IndexOf(header, "Parameters");
        int ret = Array.IndexOf(header, "ReturnPercent");
        int dd = Array.IndexOf(header, "MaxDrawdownPercent");
        int failure = Array.IndexOf(header, "Failure");

        SortedDictionary<string, List<(decimal Return, decimal Drawdown)>> groups = new(StringComparer.Ordinal);
        int failed = 0;
        foreach (string line in lines.Skip(1))
        {
            string[] f = line.Split(',');
            if (f[failure].Length > 0)
            {
                failed++;
                continue;
            }

            string market = TrailingDigits().Replace(f[instrument][(f[instrument].LastIndexOf('/') + 1)..], string.Empty);
            string key = $"{f[parameters]} | {market}{(f[period].Length > 0 ? " " + f[period] : string.Empty)}";
            if (!groups.TryGetValue(key, out List<(decimal, decimal)>? list))
            {
                groups[key] = list = [];
            }

            list.Add((decimal.Parse(f[ret], NumberStyles.Float, CultureInfo.InvariantCulture), decimal.Parse(f[dd], NumberStyles.Float, CultureInfo.InvariantCulture)));
        }

        Console.WriteLine($"{lines.Length - 1} runs, {failed} failed");
        Console.WriteLine("setting | market | runs | return % mean | lowest | highest | max drawdown % mean | worst");
        foreach ((string key, List<(decimal Return, decimal Drawdown)> runs) in groups)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{key} | {runs.Count} | {runs.Average(r => r.Return):0.00} | {runs.Min(r => r.Return):0.00} | {runs.Max(r => r.Return):0.00} | {runs.Average(r => r.Drawdown):0.00} | {runs.Max(r => r.Drawdown):0.000}"));
        }

        return failed == 0 ? 0 : 1;
    }

    [GeneratedRegex(@"\d+$")]
    private static partial Regex TrailingDigits();
}
