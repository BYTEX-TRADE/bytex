using System.Security.Cryptography;
using System.Text;

namespace FixedForFloating.Tool;

/// <summary>Compares the strategy and its configuration with the hashes taken before the holdout was downloaded.</summary>
internal static class Freeze
{
    private const string AddedStep = "    /// <summary>One clip of a dated leg, less any gap it would widen, so a hedge that is not filling cannot fall further behind.</summary>\n    private decimal Step(decimal quantity, decimal clip) =>\n        Clip(quantity, Math.Sign(quantity) == Math.Sign(Unmatched) ? Math.Max(0m, clip - Math.Abs(Unmatched)) : clip);\n\n";

    /// <summary>
    /// The two edits made after the freeze, and how to take them out again. RESEARCH.md gives the reasons under
    /// "Holdout". Any other change in these files changes the hash, except swapping one Clip call for Step.
    /// </summary>
    private static readonly Dictionary<string, (string Edit, Func<string, string> Undo)> Edited = new(StringComparer.Ordinal)
    {
        ["backtest.json"] = ("closePositionsAtEnd", text => text.Replace("\"closePositionsAtEnd\": false", "\"closePositionsAtEnd\": true", StringComparison.Ordinal)),
        ["SwapBook.cs"] = ("the hedge limit in Step", text => text.Replace(AddedStep, "", StringComparison.Ordinal).Replace(" Step(", " Clip(", StringComparison.Ordinal)),
    };

    public static void Check(string entry, Checks checks)
    {
        foreach (string[] line in File.ReadLines($"{entry}/freeze.sha256").Select(line => line.Split("  ", 2)))
        {
            // Hashed with LF line endings, whatever Git made of them on checkout.
            string text = File.ReadAllText($"{entry}/{line[1]}").Replace("\r\n", "\n", StringComparison.Ordinal);
            string note = "";
            if (Edited.TryGetValue(line[1], out (string Edit, Func<string, string> Undo) edited))
            {
                text = edited.Undo(text);
                note = $" once the later edit to {edited.Edit} is undone";
            }

            checks.Add(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))) == line[0], $"{line[1]} has the hash frozen before the holdout{note}");
        }
    }
}
