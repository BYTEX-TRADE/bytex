using System.Globalization;
using System.Text.Json;
using Floorkeeper.Tool.Data;
using Floorkeeper.Tool.Runs;
using Floorkeeper.Tool.Verify;

namespace Floorkeeper.Tool;

/// <summary>
/// The commands and their exit codes: 0 when all is well, 1 when the command cannot be carried out, 2 when it was and
/// something does not check out.
/// </summary>
internal sealed class CommandLine
{
    private const string _usage = """
        Usage:
          data --config <backtest.json> [--table --to <yyyy-MM> [--symbols <A,B>]] [--coins <sheet.csv>] [--record]
          table --config <backtest.json> --to <yyyy-MM> --out <file.csv> [--symbols <A,B>] [--coins <sheet.csv>] [--set <name=value,...>] [--parallel <runs>]
          verify --expected <file> --actual <file>     two result.json, or two tables
        The coins come from the instruments.csv of the entry, or from the sheet that --coins names.
        """;

    public HttpMessageHandler Http { get; init; } = new SocketsHttpHandler { AllowAutoRedirect = false };

    public TextWriter Out { get; init; } = Console.Out;

    public TextWriter Errors { get; init; } = Console.Error;

    /// <summary>Where downloaded files are kept, so that no file is fetched twice.</summary>
    public string RawFolder { get; init; } = "./data/floorkeeper/raw";

    /// <summary>The wait before the first retry of a download.</summary>
    public TimeSpan RetryPause { get; init; } = TimeSpan.FromSeconds(1);

    public async Task<int> RunAsync(string[] args)
    {
        try
        {
            await (args.FirstOrDefault() switch
            {
                "data" => DataAsync(new Options(args[1..], ["--table", "--record"], ["--config", "--to", "--symbols", "--coins"])),
                "table" => TableAsync(new Options(args[1..], [], ["--config", "--to", "--out", "--symbols", "--coins", "--set", "--parallel"])),
                "verify" => VerifyAsync(new Options(args[1..], [], ["--expected", "--actual"])),
                _ => throw new UsageException(_usage),
            });
            return 0;
        }
        catch (CheckFailedException error)
        {
            await Errors.WriteLineAsync(error.Message);
            return 2;
        }
        catch (Exception error)
        {
            await Errors.WriteLineAsync(error is UsageException or IOException or JsonException ? error.Message : error.ToString());
            return 1;
        }
    }

    private async Task DataAsync(Options options)
    {
        RunFile run = RunFile.Read(options.Require("--config"));
        IReadOnlyList<InstrumentRow> instruments = InstrumentSheet.Read(Sheet(run, options));
        bool isTable = options.Has("--table");
        Manifest manifest = new($"{run.EntryFolder}/{(isTable ? "tables/" : "")}checksums.csv");
        using BinanceArchive binance = new(Http, RawFolder, RetryPause);
        CatalogBuilder builder = new(binance, instruments, manifest, Out);
        foreach (RunFile part in isTable ? TableArchives(run, instruments, options) : [run])
        {
            await builder.BuildAsync(part, record: options.Has("--record"));
        }
    }

    private async Task TableAsync(Options options)
    {
        RunFile run = RunFile.Read(options.Require("--config"));
        run = (options.Find("--set")?.Split(',') ?? []).Aggregate(run, (changed, change) => changed.With(change));
        string output = options.Require("--out");
        if (!int.TryParse(options.Find("--parallel") ?? "2", NumberStyles.None, CultureInfo.InvariantCulture, out int parallel) || parallel == 0)
        {
            throw new UsageException("--parallel needs a whole number above 0.");
        }

        IReadOnlyList<InstrumentRow> instruments = InstrumentSheet.Read(Sheet(run, options));
        RunFile[] coins = [.. TableArchives(run, instruments, options)];
        if (Array.Find(coins, coin => !Directory.Exists(coin.Archive)) is { } missing)
        {
            throw new UsageException($"There is no archive {missing.Archive}. The data command makes it, with --table and the same --config, --to and --symbols.");
        }

        List<string> rows = [];
        foreach (RunFile coin in coins)
        {
            bool hasLeft = instruments.Any(row => row.Symbol == coin.Symbol && row.To == coin.Months.Last());
            IReadOnlyList<string> done = await RunTable.RowsAsync(coin, ParseMonth(options.Require("--to")), run.Months.Count(), hasLeft, parallel);
            await Out.WriteLineAsync($"{coin.Symbol}: {done.Count} runs");
            rows.AddRange(done);
        }

        IReadOnlyList<string> summary = TableSummary.Rows(rows, run.StartingBalance);
        CsvFile.Write(output, RunTable.Header(run.IsCash), rows);
        CsvFile.Write($"{Path.ChangeExtension(output, null)}-summary.csv", TableSummary.Header, summary);
        await Out.WriteLineAsync(string.Join(Environment.NewLine, summary.Prepend(TableSummary.Header)));
        int wrong = rows.Count(RunTable.IsWrong);
        if (wrong > 0)
        {
            throw new CheckFailedException($"{wrong} of {rows.Count} runs failed or had an order refused. The columns refused and failure of {output} tell which.");
        }
    }

    private async Task VerifyAsync(Options options)
    {
        string expected = options.Require("--expected");
        string actual = options.Require("--actual");
        if (Path.GetExtension(expected) != Path.GetExtension(actual))
        {
            throw new UsageException($"{expected} and {actual} are not the same kind of file.");
        }

        string? difference;
        if (Path.GetExtension(expected) == ".csv")
        {
            difference = TableComparer.FirstDifference(await File.ReadAllLinesAsync(expected), await File.ReadAllLinesAsync(actual));
        }
        else
        {
            using JsonDocument wanted = JsonDocument.Parse(await File.ReadAllTextAsync(expected));
            using JsonDocument found = JsonDocument.Parse(await File.ReadAllTextAsync(actual));
            difference = ResultComparer.FirstDifference(wanted.RootElement, found.RootElement);
        }

        if (difference is not null)
        {
            throw new CheckFailedException($"{actual} differs from {expected}: {difference}");
        }

        await Out.WriteLineAsync("match");
    }

    /// <summary>
    /// One archive per coin, long enough to start the run in every month up to <c>--to</c>. The coins of another sheet have archives of
    /// their own, because the same coin can be in both.
    /// </summary>
    private static IEnumerable<RunFile> TableArchives(RunFile run, IReadOnlyList<InstrumentRow> instruments, Options options)
    {
        string name = options.Find("--coins") is { } sheet ? Path.GetFileNameWithoutExtension(sheet) : "table";
        DateOnly to = ParseMonth(options.Require("--to"));
        string[] symbols = options.Find("--symbols")?.Split(',') ?? [.. instruments.Select(row => row.Symbol).Distinct()];
        foreach (string symbol in symbols)
        {
            InstrumentRow coin = instruments.FirstOrDefault(row => row.Symbol == symbol) ?? throw new UsageException($"{Sheet(run, options)} has no {symbol}.");
            DateOnly from = coin.From, last = to.AddMonths(run.Months.Count() - 1);
            last = coin.To < last ? coin.To.Value : last;
            yield return from <= to
                ? run.ForMonths(symbol, from, ((last.Year - from.Year) * 12) + last.Month - from.Month + 1, Path.Join(Path.GetDirectoryName(run.Archive), $"{name}-{symbol}").Replace('\\', '/'))
                : throw new UsageException($"The table of {symbol} starts in {from:yyyy-MM}.");
        }
    }

    private static string Sheet(RunFile run, Options options) => options.Find("--coins") ?? run.InstrumentFile;

    private static DateOnly ParseMonth(string text) =>
        DateOnly.TryParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly month)
            ? month
            : throw new UsageException($"'{text}' is not a month such as 2025-12.");
}
