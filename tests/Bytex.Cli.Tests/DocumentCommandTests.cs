using System.Text.Json;
using Bytex.Cli.Tests.Support;

namespace Bytex.Cli.Tests;

// Why: the documentation's shortest path to a running strategy is "write the examples, validate one, backtest it",
// and it is the path a reader tries first. These tests walk it with the real executable, so a broken example, a
// renamed option or a provider that no longer reads a document path fails here and not in someone's terminal.
public sealed class DocumentCommandTests
{
    [Fact]
    public async Task Normalize_expands_defaults_deterministically_and_requires_a_stable_id()
    {
        using TempDirectory temp = new();
        string file = temp.File("input.json", """{"schemaVersion":"2.0","id":"stable","name":"Example"}""");
        CliResult first = await CliRunner.RunAsync(["documents", "normalize", "--document", file]);
        Assert.True(first.ExitCode == 0, first.AllOutput);
        using var normalized = JsonDocument.Parse(first.StdOut);
        Assert.Equal("stable", normalized.RootElement.GetProperty("id").GetString());
        Assert.Equal("barClose", normalized.RootElement.GetProperty("evaluation").GetString());
        CliResult again = await CliRunner.RunAsync(["documents", "normalize", "--document", temp.File("normalized.json", first.StdOut)]);
        Assert.Equal(first.StdOut, again.StdOut);
        CliResult missing = await CliRunner.RunAsync(["documents", "normalize", "--document", temp.File("no-id.json", """{"schemaVersion":"2.0","name":"Example"}""")]);
        Assert.NotEqual(0, missing.ExitCode);
        Assert.Contains("stable document id", missing.StdErr);
        string ambiguous = temp.File("duplicate.json", """{"schemaVersion":"2.0","id":"a","name":"Example","metadata":{"tags":[],"TAGS":["another"]}}""");
        CliResult duplicate = await CliRunner.RunAsync(["documents", "normalize", "--document", ambiguous]);
        Assert.NotEqual(0, duplicate.ExitCode);
        Assert.Contains("Duplicate member 'TAGS'", duplicate.StdErr);
    }

    private const string InstrumentJson = """
        {
          "kind": "CurrencyPair",
          "id": "bx-market:v2/SIM/BTCUSDT",
          "rawSymbol": "BTCUSDT",
          "assetClass": "crypto",
          "instrumentClass": "spot",
          "quoteCurrency": "USDT",
          "baseCurrency": "BTC",
          "pricePrecision": 2,
          "sizePrecision": 5,
          "priceIncrement": "0.01",
          "sizeIncrement": "0.00001",
          "makerFee": 0.001,
          "takerFee": 0.001,
          "eventTime": 0,
          "createdTime": 0
        }
        """;

    private const string CandleSeries = "bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider";

    [Fact]
    public async Task Examples_writes_every_example_document_and_each_one_validates()
    {
        using TempDirectory temp = new();
        string dir = temp.Combine("documents-данные-東京");

        CliResult written = await CliRunner.RunAsync(["documents", "examples", "--out", dir]);

        Assert.True(written.ExitCode == 0, written.AllOutput);
        string[] files = Directory.GetFiles(dir, "*.json").Order().ToArray();
        Assert.Equal(["breakout-retest.json", "ema-cross.json", "support-bounce.json"], files.Select(Path.GetFileName));
        foreach (string file in files)
        {
            Assert.Contains(file, written.StdOut, StringComparison.Ordinal);
            CliResult report = await CliRunner.RunAsync(["documents", "validate", "--document", file]);
            Assert.True(report.ExitCode == 0, report.AllOutput);
        }
    }

    [Fact]
    public async Task An_example_written_by_the_cli_backtests_from_a_configuration_that_names_it()
    {
        using TempDirectory temp = new();
        string catalog = temp.Combine("catalog");
        await CliRunner.RunAsync(["catalog", "add-instrument", "--path", catalog, "--file", temp.File("btcusdt.json", InstrumentJson)]);
        await CliRunner.RunAsync(["catalog", "import-csv", "-p", catalog, "-f", temp.File("bars.csv", Bars()), "-k", "bars", "-i", "bx-market:v2/SIM/BTCUSDT", "--candle-series", CandleSeries, "--timestamp-format", "unix_ms"]);
        string documents = temp.Combine("documents");
        await CliRunner.RunAsync(["documents", "examples", "-o", documents]);

        string config = temp.File("backtest-document.json", JsonSerializer.Serialize(new
        {
            engine = new { runId = "document-ema-cross", tradingRuntime = new { moduleHostId = "BACKTESTER-001" } },
            venues = new[] { new { venue = "SIM", accountType = "cash", startingBalances = new[] { "1000000 USDT", "10 BTC" } } },
            data = new[] { new { catalogPath = catalog, dataKind = "bars", candleSeries = CandleSeries } },
            strategies = new[]
            {
                new
                {
                    providerId = "bytex.document",
                    name = "EMA cross (document)",
                    payload = new { documentPath = Path.Combine(documents, "ema-cross.json"), strategyId = "EmaCrossDoc-001", parameterOverrides = new { fast = 2, slow = 3 } },
                },
            },
        }));

        CliResult result = await CliRunner.RunAsync(["--log-level", "Warning", "backtest", "--config", config], temp.Path);

        Assert.True(result.ExitCode == 0, result.AllOutput);
        Assert.Contains("Backtest document-ema-cross (BACKTESTER-001)", result.StdOut);
        Assert.Contains("Iterations:  6", result.StdOut); // one per imported bar, so the document saw the whole set

        string reports = temp.Combine("reports");
        string run = Path.Combine(reports, "document-ema-cross");
        CliResult standard = await CliRunner.RunAsync(["backtest", "--config", config, "--output", reports], temp.Path);
        Assert.True(standard.ExitCode == 0, standard.AllOutput);
        Assert.False(File.Exists(Path.Combine(run, "frames.json")));
        Assert.False(File.Exists(Path.Combine(run, "decisions.jsonl")));

        CliResult captured = await CliRunner.RunAsync(["backtest", "--config", config, "--output", reports, "--document-diagnostics"], temp.Path);
        Assert.True(captured.ExitCode == 0, captured.AllOutput);
        using var frames = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(run, "frames.json")));
        Assert.Equal(6, frames.RootElement.GetProperty("barFrames").GetInt64());
        Assert.Equal(0, frames.RootElement.GetProperty("tickFrames").GetInt64());
        var decisions = File.ReadAllLines(Path.Combine(run, "decisions.jsonl"));
        Assert.NotEmpty(decisions);
        using var first = JsonDocument.Parse(decisions[0]);
        Assert.True(first.RootElement.GetProperty("at").TryGetDateTimeOffset(out _));
        Assert.False(string.IsNullOrEmpty(first.RootElement.GetProperty("kind").GetString()));
        Assert.True(first.RootElement.TryGetProperty("nodeId", out _));
        Assert.True(first.RootElement.TryGetProperty("message", out _));
        Assert.True(first.RootElement.TryGetProperty("values", out _));
    }

    [Fact]
    public async Task A_configuration_that_names_a_run_and_a_space_is_run_as_a_search()
    {
        // The search form on the command line, which is the whole reason a search belongs in the engine rather than
        // only in a host: someone who never opens a user interface can still search. What is proved here is that the
        // configuration is recognised as a search rather than a batch, that generations actually run, and that what
        // it says it found can be read.
        using TempDirectory temp = new();
        string catalog = temp.Combine("catalog");
        await CliRunner.RunAsync(["catalog", "add-instrument", "--path", catalog, "--file", temp.File("btcusdt.json", InstrumentJson)]);
        await CliRunner.RunAsync(["catalog", "import-csv", "-p", catalog, "-f", temp.File("bars.csv", Bars()), "-k", "bars", "-i", "bx-market:v2/SIM/BTCUSDT", "--candle-series", CandleSeries, "--timestamp-format", "unix_ms"]);
        string documents = temp.Combine("documents");
        await CliRunner.RunAsync(["documents", "examples", "-o", documents]);

        string config = temp.File("search-document.json", JsonSerializer.Serialize(new
        {
            run = new
            {
                engine = new { runId = "document-search", tradingRuntime = new { moduleHostId = "BACKTESTER-001" } },
                venues = new[] { new { venue = "SIM", accountType = "cash", startingBalances = new[] { "1000000 USDT", "10 BTC" } } },
                data = new[] { new { catalogPath = catalog, dataKind = "bars", candleSeries = CandleSeries } },
                strategies = new[]
                {
                    new
                    {
                        providerId = "bytex.document",
                        name = "EMA cross (document)",
                        payload = new { documentPath = Path.Combine(documents, "ema-cross.json"), strategyId = "EmaCrossDoc-001", parameterOverrides = new { fast = 2, slow = 3 } },
                    },
                },
            },
            space = new[] { new { path = "parameterOverrides.fast", min = 2, max = 4, step = 1 } },
            population = 3,
            generations = 2,
            elites = 1,
            seed = 5,
            objective = new { figure = "returnPercent", currency = "USDT" },
        }));

        CliResult result = await CliRunner.RunAsync(["--log-level", "Warning", "backtest", "--config", config], temp.Path);

        Assert.True(result.ExitCode == 0, result.AllOutput);
        Assert.Contains("2 generation(s), 6 candidate(s)", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("Best: parameterOverrides.fast=", result.StdOut, StringComparison.Ordinal);

        // The point it reports is one the space allows, so it can be re-run as it stands.
        Assert.Matches(@"Best: parameterOverrides\.fast=[234] ", result.StdOut);
    }

    [Fact]
    public async Task A_minimizing_search_prints_each_generations_best_figure_as_the_run_reported_it()
    {
        // The table a search prints, one line a generation, names its column "Best" and stands right above the
        // "Best:" line. With "minimize" the ranking score is the figure negated; the table has to show the figure the
        // run reported, as the "Best:" line does, or a loss reads as a gain and a drawdown as a negative number.
        using TempDirectory temp = new();
        string catalog = temp.Combine("catalog");
        await CliRunner.RunAsync(["catalog", "add-instrument", "--path", catalog, "--file", temp.File("btcusdt.json", InstrumentJson)]);
        await CliRunner.RunAsync(["catalog", "import-csv", "-p", catalog, "-f", temp.File("bars.csv", Bars()), "-k", "bars", "-i", "bx-market:v2/SIM/BTCUSDT", "--candle-series", CandleSeries, "--timestamp-format", "unix_ms"]);
        string documents = temp.Combine("documents");
        await CliRunner.RunAsync(["documents", "examples", "-o", documents]);
        string reports = temp.Combine("reports");

        string config = temp.File("search-minimize.json", JsonSerializer.Serialize(new
        {
            run = new
            {
                engine = new { runId = "document-search-min", tradingRuntime = new { moduleHostId = "BACKTESTER-001" } },
                venues = new[] { new { venue = "SIM", accountType = "cash", startingBalances = new[] { "1000000 USDT", "10 BTC" } } },
                data = new[] { new { catalogPath = catalog, dataKind = "bars", candleSeries = CandleSeries } },
                strategies = new[]
                {
                    new
                    {
                        providerId = "bytex.document",
                        name = "EMA cross (document)",
                        payload = new { documentPath = Path.Combine(documents, "ema-cross.json"), strategyId = "EmaCrossDoc-001", parameterOverrides = new { fast = 2, slow = 3 } },
                    },
                },
                outputDirectory = reports,
            },
            space = new[] { new { path = "parameterOverrides.fast", min = 2, max = 4, step = 1 } },
            population = 3,
            generations = 2,
            elites = 1,
            seed = 5,
            objective = new { figure = "returnPercent", currency = "USDT", minimize = true },
        }));

        CliResult result = await CliRunner.RunAsync(["--log-level", "Warning", "backtest", "--config", config], temp.Path);
        Assert.True(result.ExitCode == 0, result.AllOutput);

        // The elite carries the best forward, so the last generation's best is the search's best: the run the "Best:"
        // line names. Its figure is read from that run's own report, not from the search.
        System.Text.RegularExpressions.Match best = System.Text.RegularExpressions.Regex.Match(result.StdOut, @"Best: .+ in (?<run>\S+)");
        Assert.True(best.Success, result.StdOut);
        using JsonDocument report = JsonDocument.Parse(File.ReadAllText(Path.Combine(reports, best.Groups["run"].Value, "result.json")));
        decimal reported = report.RootElement.GetProperty("currencies").EnumerateArray()
            .Single(c => c.GetProperty("currency").GetString() == "USDT").GetProperty("returnPercent").GetDecimal();
        Assert.True(reported < 0m, $"fixture: the best run should have lost money, reported {reported}");

        System.Text.RegularExpressions.Match row = System.Text.RegularExpressions.Regex.Match(result.StdOut, @"^\s*1\s+\d+\s+(?<figure>\S+)\s", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.True(row.Success, result.StdOut);
        Assert.Equal(reported.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture), row.Groups["figure"].Value);

        // search.txt is the same table, kept with the reports.
        string written = File.ReadAllText(Path.Combine(reports, "search.txt"));
        Assert.Contains(row.Value.Trim(), written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_search_that_does_not_say_what_it_is_looking_for_is_refused()
    {
        // A configuration cannot carry a function, so it has to name the figure. Guessing one would be the engine
        // deciding what better means, which is not its judgement to make - and a search judged by the wrong figure
        // looks exactly like a search judged by the right one.
        using TempDirectory temp = new();
        string config = temp.File("no-objective.json", JsonSerializer.Serialize(new
        {
            run = new
            {
                engine = new { runId = "no-objective", tradingRuntime = new { moduleHostId = "BACKTESTER-001" } },
                venues = new[] { new { venue = "SIM", accountType = "cash", startingBalances = new[] { "1000 USDT" } } },
                data = Array.Empty<object>(),
                strategies = Array.Empty<object>(),
            },
            space = new[] { new { path = "parameterOverrides.fast", min = 2, max = 4, step = 1 } },
        }));

        CliResult result = await CliRunner.RunAsync(["--log-level", "Warning", "backtest", "--config", config], temp.Path);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("needs an objective", result.AllOutput, StringComparison.Ordinal);
    }

    // Six one-minute bars climbing then falling, enough for a 2/3 EMA cross in each direction.
    private static string Bars() =>
        "timestamp,open,high,low,close,volume\n" +
        "1700000040000,30000.00,30010.00,29990.00,30000.00,1\n" +
        "1700000100000,30000.00,30060.00,30000.00,30050.00,1\n" +
        "1700000160000,30050.00,30160.00,30050.00,30150.00,1\n" +
        "1700000220000,30150.00,30260.00,30150.00,30250.00,1\n" +
        "1700000280000,30250.00,30250.00,30100.00,30100.00,1\n" +
        "1700000340000,30100.00,30100.00,29950.00,29950.00,1\n";
}
