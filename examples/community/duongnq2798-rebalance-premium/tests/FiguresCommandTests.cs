using System.Text.Json;
using RebalancePremium.Tool;

namespace RebalancePremium.Tests;

public sealed class FiguresCommandTests : IDisposable
{
    private readonly string _work = Directory.CreateTempSubdirectory("figures").FullName;

    public void Dispose() => Directory.Delete(_work, recursive: true);

    [Fact]
    public void A_missing_run_is_named_and_fails()
    {
        using StringWriter output = new();
        using StringWriter error = new();

        int code = FiguresCommand.Run(_work, "no-such-run", output, error);

        Assert.Equal(1, code);
        Assert.Contains("no-such-run/result.json is missing", error.ToString(), StringComparison.Ordinal);
        Assert.Empty(output.ToString());
    }

    [Fact]
    public void A_run_gets_one_row_for_each_period_it_covers()
    {
        // Three midnights from the start, then the first midnight of the holdout: development is covered, the holdout is not.
        DateOnly[] days = [Window.RunStart, Window.RunStart.AddDays(1), Window.RunStart.AddDays(2), Window.Holdout];
        var equity = days.Select((day, i) => new { timestamp = Figures.Midnight(day).Value, equity = 100m + i });
        Directory.CreateDirectory($"{_work}/reports/short");
        File.WriteAllText($"{_work}/reports/short/result.json", JsonSerializer.Serialize(new { runId = "short", equityCurves = new { USDT = equity }, fills = Array.Empty<object>() }));
        using StringWriter output = new();
        using StringWriter error = new();

        int code = FiguresCommand.Run(_work, "short", output, error);

        string[] lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(0, code);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("short,development,", lines[1], StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }
}
