using System.Globalization;
using System.Text.Json;
using Floorkeeper.Tool.Runs;

namespace Floorkeeper.Tests.Entry;

/// <summary>The committed tables agree with each other and with the committed runs.</summary>
public sealed class TableTests
{
    [Theory]
    [MemberData(nameof(EntryFiles.Summaries), MemberType = typeof(EntryFiles))]
    public void Summary_is_recomputed_from_the_csv(string path)
    {
        string summary = $"{EntryFiles.Root}/{path}";
        string[] table = File.ReadAllLines(summary.Replace("-summary.csv", ".csv", StringComparison.Ordinal));
        decimal startingBalance = RunFile.Read(Path.GetFullPath($"{summary}/../../backtest.json")).StartingBalance;

        Assert.Equal(RunTable.Header, table[0]);
        Assert.DoesNotContain(table[1..], RunTable.IsWrong);
        Assert.Equal([TableSummary.Header, .. TableSummary.Rows(table[1..], startingBalance)], File.ReadAllLines(summary));
    }

    /// <summary>The examples were run with the command line of the Engine, the tables inside our own process.</summary>
    [Theory]
    [MemberData(nameof(EntryFiles.Paths), MemberType = typeof(EntryFiles))]
    public void Every_example_is_also_a_row_of_a_table(string path)
    {
        RunFile run = RunFile.Read($"{EntryFiles.Root}/{path}");
        using JsonDocument result = JsonDocument.Parse(EntryFiles.Read(path.Replace("backtest.json", "result.json", StringComparison.Ordinal)));
        string opened = run.Months.First().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        string setting = run.Config.Strategies[0].Payload.GetProperty("guard").GetBoolean() ? "guard" : "none";
        string balance = result.RootElement.GetProperty("currencies")[0].GetProperty("endingBalance").GetDecimal().ToString("0.00", CultureInfo.InvariantCulture);
        string orders = result.RootElement.GetProperty("totalOrders").ToString();

        Assert.Contains(
            Directory.GetFiles($"{run.EntryFolder}/tables").SelectMany(File.ReadLines).Select(line => line.Split(',')),
            row => row is [_, _, _, _, _, _, _, ..] && $"{row[0]}USDT" == run.Symbol && row[1] == opened && row[2] == setting && row[5] == balance && row[6] == orders);
    }
}
