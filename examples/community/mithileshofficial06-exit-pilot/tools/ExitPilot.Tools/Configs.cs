using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ExitPilot.Tools;

/// <summary>One backtest: which lists it reads, how much money it starts with and which exchange fails, if any.</summary>
internal sealed record Run(string Name, string Exits, string Payments, string PayoutLine, long From, long To)
{
    public string Catalog { get; init; } = Options.CatalogFolder;

    public decimal Wallet { get; init; } = 20_000_000m;

    /// <summary>The part of the wallet that backs the shorts, from the cash guide.</summary>
    public decimal Cash { get; init; } = 5_820_000m;

    public (string Exchange, Failure Kind, long At)? Fails { get; init; }
}

/// <summary>Writes the configuration files that Bytex's backtest command reads.</summary>
internal static class Configs
{
    public const string MainName = "exit-pilot";

    private const string Reports = "./reports";
    private const string FailingExchange = "EXCHANGE2";

    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true, NewLine = "\n" };

    private static readonly long From = Seconds("2025-07-24T21:00:00Z");
    private static readonly long To = Seconds("2025-12-20T00:00:00Z");

    /// <summary>In the middle of the crash of 10 October 2025, ten minutes before the lowest price.</summary>
    private static readonly long Crash = Seconds("2025-10-10T21:10:00Z");

    public static Command Command()
    {
        Argument<string> run = new("run") { Description = "main: 100 validators. day: the owner of one day alone. failure: an exchange fails while 100 validators are protected." };
        run.AcceptOnlyFromAmong("main", "day", "failure");
        Option<string> day = new("--day") { Description = "Day of the exit, for 'day'", DefaultValueFactory = _ => "2025-10-27" };
        Option<Failure> kind = new("--kind") { Description = "How the exchange fails, for 'failure'", DefaultValueFactory = _ => Failure.NoAnswer };
        Option<string> at = new("--at") { Description = "When the exchange fails, for 'failure'", DefaultValueFactory = _ => Utc(Crash) };
        Option<string?> file = new("--out") { Description = "File to write" };
        Command command = new("config", "Write the configuration of a backtest.") { run, day, kind, at, file };
        command.SetAction(parse =>
        {
            Run chosen = parse.GetValue(run) switch
            {
                "main" => MainRun(),
                "day" => Day(parse.GetValue(day)!),
                _ => WithFailure(parse.GetValue(kind), Seconds(parse.GetValue(at)!)),
            };
            string path = parse.GetValue(file) ?? (chosen.Name == MainName ? $"{Options.Entry}/backtest.json" : $"{Options.DataFolder}/{chosen.Name}.json");
            Write(path, chosen);
            Console.WriteLine($"{path} written. The run is called {chosen.Name}.");
        });
        return command;
    }

    public static Run MainRun() => new(MainName, Options.List("exits.csv"), Options.List("payments.csv"), Options.List("payout-line.csv"), From, To);

    public static void Write(string path, Run run)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, Build(run).ToJsonString(Format) + "\n");
    }

    public static JsonObject Build(Run run)
    {
        JsonArray venues = [Venue(run, Markets.Wallet), .. Markets.Exchanges.Select(e => Venue(run, e)), Venue(run, Markets.OnTheWay)];
        IEnumerable<JsonNode> candles = new[] { Markets.Wallet }.Concat(Markets.Exchanges)
            .Select(v => Data(run, "bars", "candleSeries", $"bx-candle:v2/{v}/ETHUSDT/minute/1/last/provider"));
        IEnumerable<JsonNode> funding = Markets.Exchanges.Select(v => Data(run, "funding", "marketKey", $"bx-market:v2/{v}/ETHUSDT"));
        return new JsonObject
        {
            ["engine"] = new JsonObject
            {
                ["runId"] = run.Name,
                ["tradingRuntime"] = new JsonObject { ["moduleHostId"] = "BACKTESTER-001" },
            },
            ["venues"] = venues,
            ["data"] = new JsonArray([.. candles, .. funding]),
            ["strategies"] = new JsonArray(new JsonObject
            {
                ["providerId"] = "bytex.importable",
                ["name"] = nameof(ExitPilotStrategy),
                ["payload"] = new JsonObject
                {
                    ["strategyId"] = "ExitPilot-001",
                    ["desk"] = run.Name,
                    ["exits"] = Local(run.Exits),
                    ["payoutLine"] = Local(run.PayoutLine),
                    ["cash"] = run.Cash,
                    ["receipts"] = $"{Reports}/{run.Name}/receipts.csv",
                },
            }),
            ["outputDirectory"] = Reports,
        };
    }

    public static long Seconds(string utc) =>
        DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeSeconds();

    private static Run WithFailure(Failure kind, long at)
    {
        string name = kind switch
        {
            Failure.WithdrawalsPaused => "failure-paused",
            Failure.WithdrawalMissing => "failure-missing",
            _ => "failure",
        };
        return MainRun() with { Name = name, Fails = (FailingExchange, kind, at) };
    }

    private static Run Day(string day)
    {
        List<ExitEntry> exits = [.. Lists.ReadExits(Options.List("exits.csv")).Where(e => e.Day == day)];
        if (exits.Count == 0)
        {
            throw new InvalidOperationException($"The list of exits has nothing for {day}.");
        }

        string list = $"{Options.DataFolder}/exits-{day}.csv";
        Lists.WriteExits(list, exits);
        return MainRun() with { Name = $"day-{day}", Exits = list, Wallet = 300_000m, Cash = 100_000m };
    }

    private static JsonObject Venue(Run run, string name)
    {
        JsonObject desk = new() { ["desk"] = run.Name };
        JsonArray modules = [new JsonObject { ["name"] = TransferDesk.ModuleName, ["parameters"] = desk }];
        bool wallet = name == Markets.Wallet;
        bool exchange = Markets.Exchanges.Contains(name);
        JsonObject venue = new()
        {
            ["venue"] = name,
            ["accountType"] = exchange ? "margin" : "cash",
            ["startingBalances"] = new JsonArray(string.Create(CultureInfo.InvariantCulture, $"{(wallet ? run.Wallet : 0m):0} USDT")),
        };
        if (wallet)
        {
            desk["hours"] = "2";
            desk["fee"] = "1";
            venue["fillSizing"] = "wholeFills";
            modules.Add(new JsonObject
            {
                ["name"] = PayoutLock.ModuleName,
                ["parameters"] = new JsonObject { ["desk"] = run.Name, ["payments"] = Local(run.Payments) },
            });
        }

        if (exchange)
        {
            venue["defaultLeverage"] = 20;
        }

        if (run.Fails is { } fails && fails.Exchange == name)
        {
            desk["account"] = name;
            desk["fails"] = Utc(fails.At);
            desk["failure"] = JsonNamingPolicy.CamelCase.ConvertName(fails.Kind.ToString());
        }

        venue["modules"] = modules;
        return venue;
    }

    private static JsonObject Data(Run run, string kind, string key, string value) => new()
    {
        ["catalogPath"] = Local(run.Catalog),
        ["dataKind"] = kind,
        [key] = value,
        ["start"] = Utc(run.From),
        ["end"] = Utc(run.To),
    };

    private static string Local(string path) => "./" + path;

    private static string Utc(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
