using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;

namespace ExitPilot.Tests;

/// <summary>A small backtest with made-up prices: one or more exits, a few days, three exchanges.</summary>
internal sealed class Scenario
{
    /// <summary>10 March 2025, 00:00 UTC. Nothing in the tests depends on real prices of that time.</summary>
    public const long Start = 1_741_564_800;

    public const long Minute = 60;
    public const long Hour = 3600;
    public const long Day = 86_400;

    /// <summary>The exit is accepted at 06:00:35 on the first day.</summary>
    public const long Asked = Start + (6 * Hour) + 35;

    public const int Validator = 500_000;

    private readonly string _name = Guid.NewGuid().ToString("N");

    public int Days { get; init; } = 4;

    public decimal Cash { get; init; } = 100_000m;

    /// <summary>Price at the end of a minute, counted from the start.</summary>
    public Func<int, decimal> Price { get; init; } = _ => 2000m;

    /// <summary>Volume of a minute on the wallet's market and on each exchange.</summary>
    public Func<int, decimal> Volume { get; init; } = _ => 10_000m;

    public Func<int, decimal>? WalletVolume { get; init; }

    public decimal FundingRate { get; init; }

    public IReadOnlyList<ExitEntry> Exits { get; init; } = [Exit(Validator)];

    public IReadOnlyList<Payment> Payments { get; init; } = [Payout(Validator, Start + (3 * Day))];

    public (string Exchange, Failure Kind, long At)? Fails { get; init; }

    public static ExitEntry Exit(int validator, int day = 0, long unlock = Start + (2 * Day)) =>
        new(Lists.Utc(Start + (day * Day))[..10] + "-" + validator.ToString(CultureInfo.InvariantCulture), 1, Asked + (day * Day), validator, unlock);

    public static Payment Payout(int validator, long time, decimal eth = 32.01m) => new(validator, 1, time, eth);

    /// <summary>Another strategy in the same run.</summary>
    public Strategy? Second { get; init; }

    public Outcome Run()
    {
        string folder = Path.Combine(Path.GetTempPath(), "exit-pilot-tests", _name);
        string exits = Path.Combine(folder, "exits.csv");
        string line = Path.Combine(folder, "line.csv");
        string payments = Path.Combine(folder, "payments.csv");
        Lists.WriteExits(exits, Exits);
        Lists.WriteLine(line, Line());
        Lists.WritePayments(payments, Payments);
        try
        {
            using BacktestEngine engine = new(new BacktestEngineConfig { RunId = _name });
            CurrencyPair spot = Markets.Spot();
            List<CryptoPerpetual> perpetuals = [.. Markets.Exchanges.Select(Markets.Perpetual)];
            engine.AddInstrument(spot);
            perpetuals.ForEach(engine.AddInstrument);

            ExitPilotPlugin plugin = new();
            decimal start = Cash + (Exits.Count * 32m * Price(0) * 2m);
            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = new Venue(Markets.Wallet),
                AccountType = AccountType.Cash,
                FillSizing = WalletVolume is null ? FillSizing.WholeFills : FillSizing.AvailableSize,
                StartingBalances = [new Money(start, Currencies.USDT)],
                Modules =
                [
                    plugin.Create(TransferDesk.ModuleName, Parameters(("hours", "2"), ("fee", "1"))),
                    plugin.Create(PayoutLock.ModuleName, Parameters(("payments", payments))),
                ],
            });
            foreach (string exchange in Markets.Exchanges)
            {
                IReadOnlyDictionary<string, string> parameters = Fails is { } fails && fails.Exchange == exchange
                    ? Parameters(("account", exchange), ("failure", fails.Kind.ToString()), ("fails", UnixNanos.FromSeconds(fails.At).ToString()))
                    : Parameters();
                engine.AddVenue(new SimulatedVenueConfig
                {
                    Venue = new Venue(exchange),
                    AccountType = AccountType.Margin,
                    DefaultLeverage = 20m,
                    StartingBalances = [new Money(0m, Currencies.USDT)],
                    Modules = [plugin.Create(TransferDesk.ModuleName, parameters)],
                });
            }

            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = new Venue(Markets.OnTheWay),
                AccountType = AccountType.Cash,
                StartingBalances = [new Money(0m, Currencies.USDT)],
                Modules = [plugin.Create(TransferDesk.ModuleName, Parameters())],
            });

            engine.AddData(Candles(spot, WalletVolume ?? Volume));
            perpetuals.ForEach(p => engine.AddData(Candles(p, Volume)));
            perpetuals.ForEach(p => engine.AddData(Funding(p)));
            ExitPilotStrategy strategy = new(new ExitPilotConfig
            {
                StrategyId = new StrategyId("ExitPilot-001"),
                Desk = _name,
                Exits = exits,
                PayoutLine = line,
                Cash = Cash,
            });
            engine.AddStrategy(strategy);
            if (Second is not null)
            {
                engine.AddStrategy(Second);
            }

            engine.Run();
            BacktestResult result = engine.GetResult();
            Dictionary<string, decimal> balances = engine.Exchanges.ToDictionary(e => e.Key.Value, e => e.Value.Balances.GetValueOrDefault(Currencies.USDT), StringComparer.Ordinal);
            return new Outcome(start, result, strategy.Receipts, strategy.Unclaimed, balances, Desk.Join(_name).Transfers);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // One million validators and laps of eight days. The line passes a number every eight days.
    private static IEnumerable<LineReading> Line()
    {
        for (long time = Start - (60 * Day); time <= Start + (30 * Day); time += 3 * Hour)
        {
            long sinceLap = (time - Start + (80 * Day)) % (8 * Day);
            int last = (int)(sinceLap * 1_000_000 / (8 * Day)) + 1;
            yield return new LineReading(time, time, Math.Max(1, last - 15), last);
        }
    }

    private Dictionary<string, string> Parameters(params (string Key, string Value)[] more)
    {
        Dictionary<string, string> parameters = new(StringComparer.Ordinal) { ["desk"] = _name };
        foreach ((string key, string value) in more)
        {
            parameters.Add(key, value);
        }

        return parameters;
    }

    private List<IData> Candles(Instrument instrument, Func<int, decimal> volume)
    {
        List<IData> candles = [];
        for (int minute = 0; minute < Days * 1440; minute++)
        {
            decimal open = Price(Math.Max(0, minute - 1));
            decimal close = Price(minute);
            UnixNanos end = UnixNanos.FromSeconds(Start + ((minute + 1) * Minute));
            candles.Add(new Bar(
                Markets.Minutes(instrument.Id), instrument.MakePrice(open), instrument.MakePrice(Math.Max(open, close)),
                instrument.MakePrice(Math.Min(open, close)), instrument.MakePrice(close), instrument.MakeQuantity(volume(minute)), end, end));
        }

        return candles;
    }

    private List<IData> Funding(Instrument instrument)
    {
        List<IData> rates = [];
        for (long time = Start + (8 * Hour); time < Start + (Days * Day); time += 8 * Hour)
        {
            rates.Add(new FundingRateUpdate(instrument.Id, FundingRate, null, UnixNanos.FromSeconds(time), UnixNanos.FromSeconds(time)));
        }

        return rates;
    }
}

internal sealed record Outcome(
    decimal Started,
    BacktestResult Result,
    IReadOnlyList<Receipt> Receipts,
    decimal Unclaimed,
    IReadOnlyDictionary<string, decimal> Balances,
    IReadOnlyList<Transfer> Transfers)
{
    public Receipt Receipt => Receipts.Single();

    public decimal Ended => Balances.Values.Sum();

    /// <summary>Fills of one kind of order, for example SHORT, COVER or SALE.</summary>
    public IReadOnlyList<FillReportRow> Fills(string purpose) => [.. Result.Fills.Where(f => f.ClientOrderId.Value.Split('-')[1] == purpose)];

    /// <summary>Every run must end like this: no strategy stopped, and the accounts changed by exactly what the receipts say.</summary>
    public void AddsUp()
    {
        Assert.Empty(Result.FaultedStrategies);
        decimal unexplained = Ended - Started - Receipts.Sum(r => r.Difference) + Unclaimed;
        Assert.True(Math.Abs(unexplained) < 0.01m, unexplained.ToString(CultureInfo.InvariantCulture) + " USDT are not explained by the receipts.");
    }
}
