using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace ExitPilot.Tools;

/// <summary>
/// The full study: 369 real validators, one from every Monday and Thursday since May 2023. Each one is a backtest of its own in Bytex,
/// with its own wallet and only the cash that the guide asked for on that day.
/// </summary>
internal sealed class Study
{
    private const string Header = "cash_share,cash," + Receipt.Header + ",enough_cash_difference_percent";
    private const decimal Eth = 32m;
    private const decimal Plenty = 5m;
    private const long Hour = 3600;
    private const long Minute = 60;

    /// <summary>Money moves two hours before the exit, so the cash is fixed then.</summary>
    private const long Before = 2 * Hour;

    private readonly Minutes _minutes;
    private readonly Guide _guide;
    private readonly IReadOnlyList<(long Milliseconds, decimal Rate)> _funding;

    private Study(string data)
    {
        _minutes = new Minutes(data);
        _guide = Guide.Load(data);
        _funding = [.. Downloads.Files("guide").Where(f => f.File.StartsWith("funding/", StringComparison.Ordinal))
            .Concat(Downloads.Files("main").Where(f => f.File.StartsWith("funding/", StringComparison.Ordinal))).DistinctBy(f => f.File)
            .SelectMany(f => Prices.Funding(Path.Combine(data, f.File))).OrderBy(f => f.Item1)];
    }

    public static Command Command()
    {
        Option<string> data = Options.Data();
        Option<decimal?> flat = new("--flat") { Description = "Use this share of the ETH's value as cash for everybody, for example 0.365, instead of the guide" };
        Option<int?> only = new("--only") { Description = "Only this validator" };
        Option<int> first = new("--first") { Description = "Only the first validators of the list", DefaultValueFactory = _ => int.MaxValue };
        Option<string> file = new("--out") { Description = "File for the results", DefaultValueFactory = _ => "reports/study-369.csv" };
        Command command = new("study", "Run 369 real validators one after the other. Needs the download sets main, guide and study.") { data, flat, only, first, file };
        command.SetAction((parse, ct) => Task.FromResult(new Study(parse.GetValue(data)!).RunAll(parse.GetValue(flat), parse.GetValue(only), parse.GetValue(first), parse.GetValue(file)!, ct)));
        return command;
    }

    private int RunAll(decimal? flat, int? only, int first, string file, CancellationToken ct)
    {
        string payments = Options.List("payments-369.csv");
        Dictionary<int, Payment> payouts = Lists.ReadPayments(payments).ToDictionary(p => p.Validator);
        List<string> rows = [];
        List<(Receipt Receipt, decimal Enough)> results = [];
        Stopwatch clock = Stopwatch.StartNew();
        foreach (ExitEntry exit in Lists.ReadExits(Options.List("exits-369.csv")).Where(e => only is null || e.Validator == only).Take(first))
        {
            ct.ThrowIfCancellationRequested();
            long decided = exit.Asked - (exit.Asked % Minute) - Before;
            decimal share = flat ?? _guide.Share(decided, Guide.Queue(exit.Day)).Share;
            decimal value = Eth * _minutes.Between("spot", decided - Hour, decided)[^1].Close;
            Receipt receipt = One(exit, payouts[exit.Validator], payments, Math.Round(share * value, 2));
            Receipt enough = receipt.Protection == Receipt.Kept ? receipt : One(exit, payouts[exit.Validator], payments, Plenty * value);
            results.Add((receipt, enough.Percent));
            rows.Add(string.Create(CultureInfo.InvariantCulture, $"{share:0.0000},{share * value:0.00},{receipt.ToCsv()},{enough.Percent:0.0000}"));
            if (rows.Count % 25 == 0)
            {
                Console.WriteLine($"{rows.Count} done after {clock.Elapsed.TotalMinutes.ToString("0.0", CultureInfo.InvariantCulture)} minutes.");
            }
        }

        Lists.Write(file, Header, rows);
        decimal[] with = [.. results.Select(r => r.Receipt.Percent)];
        decimal[] without = [.. results.Select(r => 100m * ((r.Receipt.WithoutProtection / r.Receipt.Promised) - 1m))];
        Line("With the cash of the " + (flat is null ? "guide" : "flat share"), with);
        Line("With enough cash", [.. results.Select(r => r.Enough)]);
        Line("Without protection", without);
        Console.WriteLine($"Protected to the end: {results.Count(r => r.Receipt.Protection == Receipt.Kept)} of {results.Count}. Written to {file}.");
        return 0;
    }

    private static void Line(string name, decimal[] percent)
    {
        decimal[] misses = [.. percent.Select(Math.Abs).Order()];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name}: {misses.Count(m => m <= 1m)} of {percent.Length} within 1% of the promise, {percent.Min():+0.0;-0.0}% to {percent.Max():+0.0;-0.0}%, middle miss {misses[misses.Length / 2]:0.00}%."));
    }

    // The same accounts, behaviours and rules as in backtest.json, for one validator.
    private Receipt One(ExitEntry exit, Payment payout, string payments, decimal cash)
    {
        string name = $"study-{exit.Validator.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}";
        string list = Path.Combine(Path.GetTempPath(), name + ".csv");
        Lists.WriteExits(list, [exit]);
        try
        {
            using Errors errors = new();
            using BacktestEngine engine = new(new BacktestEngineConfig { RunId = name }, errors);
            ExitPilotPlugin plugin = new();
            CurrencyPair spot = Markets.Spot();
            List<CryptoPerpetual> perpetuals = [.. Markets.Exchanges.Select(Markets.Perpetual)];
            engine.AddInstrument(spot);
            perpetuals.ForEach(engine.AddInstrument);

            long from = exit.Asked - (exit.Asked % Hour) - (3 * Hour);
            long to = payout.Time + (4 * Hour);
            IReadOnlyList<Candle> wallet = _minutes.Between("spot", from, to);
            IReadOnlyList<Candle> exchange = _minutes.Between("perp", from, to);
            decimal start = Math.Ceiling(cash + (Eth * wallet.Max(c => c.High) * 1.01m));

            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = new Venue(Markets.Wallet),
                AccountType = AccountType.Cash,
                FillSizing = FillSizing.WholeFills,
                StartingBalances = [new Money(start, Currencies.USDT)],
                Modules =
                [
                    plugin.Create(TransferDesk.ModuleName, new Dictionary<string, string> { ["desk"] = name, ["hours"] = "2", ["fee"] = "1" }),
                    plugin.Create(PayoutLock.ModuleName, new Dictionary<string, string> { ["desk"] = name, ["payments"] = payments }),
                ],
            });
            foreach (string venue in Markets.Exchanges)
            {
                engine.AddVenue(new SimulatedVenueConfig
                {
                    Venue = new Venue(venue),
                    AccountType = AccountType.Margin,
                    DefaultLeverage = 20m,
                    StartingBalances = [new Money(0m, Currencies.USDT)],
                    Modules = [plugin.Create(TransferDesk.ModuleName, new Dictionary<string, string> { ["desk"] = name })],
                });
            }

            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = new Venue(Markets.OnTheWay),
                AccountType = AccountType.Cash,
                StartingBalances = [new Money(0m, Currencies.USDT)],
                Modules = [plugin.Create(TransferDesk.ModuleName, new Dictionary<string, string> { ["desk"] = name })],
            });

            engine.AddData(wallet.Select(c => (IData)Catalogs.ToBar(spot, c)));
            foreach (CryptoPerpetual perpetual in perpetuals)
            {
                engine.AddData(exchange.Select(c => (IData)Catalogs.ToBar(perpetual, c)));
            }

            foreach (CryptoPerpetual perpetual in perpetuals)
            {
                engine.AddData(_funding.Where(f => f.Milliseconds >= from * 1000 && f.Milliseconds < to * 1000).Select(f =>
                    (IData)new FundingRateUpdate(perpetual.Id, f.Rate, null, UnixNanos.FromMilliseconds(f.Milliseconds), UnixNanos.FromMilliseconds(f.Milliseconds))));
            }

            ExitPilotStrategy strategy = new(new ExitPilotConfig
            {
                StrategyId = new StrategyId("ExitPilot-001"),
                Desk = name,
                Exits = list,
                PayoutLine = Options.List("payout-line.csv"),
                Cash = cash,
            });
            engine.AddStrategy(strategy);
            engine.Run();
            return engine.GetResult().FaultedStrategies.Count == 0
                ? strategy.Receipts.Single()
                : throw new InvalidOperationException($"Validator {exit.Validator}: the strategy stopped. {errors.Text}");
        }
        finally
        {
            File.Delete(list);
        }
    }

    /// <summary>One-minute candles of any period, read from the monthly and daily files. The last few files stay in memory.</summary>
    private sealed class Minutes(string folder)
    {
        private const int Kept = 8;

        private readonly Dictionary<string, string> _hashes = Downloads.Files("main").Concat(Downloads.Files("study")).ToDictionary(f => f.File, f => f.Sha256, StringComparer.Ordinal);
        private readonly List<(string File, IReadOnlyList<Candle> Candles)> _files = [];

        public IReadOnlyList<Candle> Between(string market, long from, long to)
        {
            List<Candle> candles = [];
            for (DateTimeOffset day = DateTimeOffset.FromUnixTimeSeconds(from - (from % 86_400)); day.ToUnixTimeSeconds() < to; day = day.AddDays(1))
            {
                string month = $"minute/{market}-{day.ToString("yyyy-MM", CultureInfo.InvariantCulture)}.zip";
                string file = _hashes.ContainsKey(month) ? month : $"minute/{market}-{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.zip";
                long start = day.ToUnixTimeSeconds();
                candles.AddRange(Read(file).Where(c => c.Start >= Math.Max(start, from) && c.Start < Math.Min(start + 86_400, to)));
            }

            return candles;
        }

        private IReadOnlyList<Candle> Read(string file)
        {
            int known = _files.FindIndex(f => f.File == file);
            if (known >= 0)
            {
                return _files[known].Candles;
            }

            string path = Path.Combine(folder, file);
            if (!File.Exists(path) || Downloads.Hash(path) != _hashes[file])
            {
                throw new InvalidDataException($"{path} is missing or has another checksum. Run 'download --set main' and 'download --set study' first.");
            }

            _files.Add((file, [.. Prices.Candles(path)]));
            if (_files.Count > Kept)
            {
                _files.RemoveAt(0);
            }

            return _files[^1].Candles;
        }
    }
}
