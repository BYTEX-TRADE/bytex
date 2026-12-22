using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FixedForFloating.Tool;

namespace FixedForFloating.Tests;

/// <summary>The checks of the verify command that need no market data, on the committed files and on spoiled copies.</summary>
public sealed class VerifyTests : IDisposable
{
    private static readonly string Entry = FindEntry();

    private readonly string _copy = Directory.CreateTempSubdirectory("fixed-for-floating-").FullName;

    public void Dispose() => Directory.Delete(_copy, recursive: true);

    [Fact]
    public void Every_frozen_file_passes_on_a_line_of_its_own()
    {
        string[] lines = CheckFreeze(Entry);
        string[] files = [.. File.ReadLines(Path.Combine(Entry, "freeze.sha256")).Select(line => line.Split("  ")[1])];

        Assert.Equal(6, files.Length);
        Assert.Equal(files, lines.Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]));
        Assert.All(lines, line => Assert.StartsWith("PASS  ", line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_full_check_starts_with_the_frozen_files()
    {
        using StringWriter output = new();
        string missing = Path.Combine(_copy, "result.json");

        // Without a fresh run it goes no further, but what it has printed by then is the freeze.
        await Assert.ThrowsAsync<FileNotFoundException>(() => Audit.VerifyAsync(Entry, missing, missing, _copy, output));
        Assert.Equal(CheckFreeze(Entry), Lines(output));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void The_line_endings_of_a_checkout_do_not_matter(string lineEnding)
    {
        CopyFrozenFiles(text => text.ReplaceLineEndings(lineEnding));
        Assert.All(CheckFreeze(_copy), line => Assert.StartsWith("PASS  ", line, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Plugin.cs", "1.0.0", "1.0.1")]
    [InlineData("FixedForFloating.cs", "CoolOffDays { get; init; } = 14", "CoolOffDays { get; init; } = 7")]
    [InlineData("SwapBook.cs", "PerpetualPosition * price * rate", "PerpetualPosition * price * -rate")]
    [InlineData("SwapBook.cs", "clip - Math.Abs(Unmatched)", "clip")]
    [InlineData("SwapRule.cs", "DaysPerYear = 365m", "DaysPerYear = 360m")]
    [InlineData("FixedForFloating.csproj", "false", "true")]
    [InlineData("backtest.json", "\"swapStop\": 0.03", "\"swapStop\": 0.02")]
    public void Any_other_change_to_a_frozen_file_fails_that_file(string file, string from, string to)
    {
        CopyFrozenFiles(text => text);
        string path = Path.Combine(_copy, file);
        string text = File.ReadAllText(path);
        Assert.Contains(from, text, StringComparison.Ordinal);
        File.WriteAllText(path, text.Replace(from, to, StringComparison.Ordinal));

        string failed = Assert.Single(CheckFreeze(_copy), line => !line.StartsWith("PASS", StringComparison.Ordinal));
        Assert.StartsWith($"FAIL  {file} ", failed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_committed_result_adds_up_without_market_data()
    {
        (int exit, string[] lines) = await OfflineAsync(_ => { });

        Assert.Equal(0, exit);
        Assert.Equal(5, lines.Count(line => line.StartsWith("PASS  ", StringComparison.Ordinal)));
        Assert.Contains(lines, line => line.StartsWith("PASS  878 fills,", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("PASS  100000.00 at the start", StringComparison.Ordinal) && line.EndsWith("= 105510.51 USDT, the final equity", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.EndsWith("6206.25 USDT, 5.93%", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("fills", "commission", 1, "Every fill was charged")]
    [InlineData("funding", "amount", 1, "Each of the")]
    [InlineData("funding", "quantity", 1, "Each of the")]
    [InlineData("orders", "filledQuantity", 1, "878 fills")]
    [InlineData("positions", "unrealizedPnl", 1, "100000.00 at the start")]
    [InlineData("equityCurves", "equity", 1, "100000.00 at the start")]
    [InlineData("equityCurves", "equity", 2000, "Maximum drawdown")]
    public async Task A_figure_that_does_not_add_up_fails_its_check(string table, string field, int fromTheEnd, string check)
    {
        (int exit, string[] lines) = await OfflineAsync(result =>
        {
            JsonArray rows = (table == "equityCurves" ? result[table]!["USDT"]! : result[table]!).AsArray();
            JsonNode row = rows[^fromTheEnd]!;

            // Half as much again, in the form the field has: a number, or text with or without a currency.
            JsonNode value = row[field]!;
            row[field] = value.GetValueKind() == JsonValueKind.Number
                ? value.GetValue<decimal>() * 1.5m
                : string.Create(CultureInfo.InvariantCulture, $"{decimal.Parse(value.GetValue<string>().Split(' ')[0], CultureInfo.InvariantCulture) * 1.5m} USDT");
        });

        Assert.Equal(1, exit);
        Assert.Contains(lines, line => line.StartsWith($"FAIL  {check}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_missing_fill_fails()
    {
        (int exit, string[] lines) = await OfflineAsync(result => result["fills"]!.AsArray().RemoveAt(400));
        Assert.Equal(1, exit);
        Assert.Contains(lines, line => line.StartsWith("FAIL  877 fills", StringComparison.Ordinal));
    }

    private static string[] CheckFreeze(string entry)
    {
        using StringWriter output = new();
        Freeze.Check(entry, new Checks(output));
        return Lines(output);
    }

    private void CopyFrozenFiles(Func<string, string> change)
    {
        foreach (string file in File.ReadLines(Path.Combine(Entry, "freeze.sha256")).Select(line => line.Split("  ")[1]).Append("freeze.sha256"))
        {
            File.WriteAllText(Path.Combine(_copy, file), change(File.ReadAllText(Path.Combine(Entry, file))));
        }
    }

    private async Task<(int Exit, string[] Lines)> OfflineAsync(Action<JsonNode> spoil)
    {
        JsonNode result = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(Entry, "result.json")))!;
        spoil(result);
        string path = Path.Combine(_copy, "result.json");
        await File.WriteAllTextAsync(path, result.ToJsonString());
        using StringWriter output = new();
        int exit = await Accounts.VerifyAsync(path, Path.Combine(Entry, "backtest.json"), output);
        return (exit, Lines(output));
    }

    private static string[] Lines(StringWriter output) =>
        output.ToString().ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The entry's directory, above the build output the tests run from.</summary>
    private static string FindEntry()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "freeze.sha256")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("freeze.sha256 was not found above the test output.");
    }
}
