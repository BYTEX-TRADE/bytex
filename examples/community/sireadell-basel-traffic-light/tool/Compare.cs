using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.BaselTrafficLight.Tool;

/// <summary>
/// Runs the rule and its controls in the Engine over the same candles, sets each control so that it held the same
/// average share of the account as the rule did, and prints pass marks 2 to 5.
/// </summary>
/// <remarks>
/// The matching looks at the whole run, so the matched controls are yardsticks and could not have been traded.
/// </remarks>
public static class Compare
{
    /// <summary>A control whose average exposure is further from the rule's than this is not a fair yardstick.</summary>
    private const decimal ClosestMatch = 0.005m;

    private const int Halvings = 24;

    /// <summary>One finished run.</summary>
    public sealed record Outcome(string Name, BaselTrafficLightConfig Config, BacktestResult Result, decimal Exposure)
    {
        public decimal ReturnPercent => Statistics.ReturnPercent;

        public decimal DrawdownPercent => Statistics.MaxDrawdownPercent;

        public decimal Fees => Statistics.TotalCommissions;

        public decimal ReturnPerDrawdown => DrawdownPercent == 0m ? 0m : ReturnPercent / DrawdownPercent;

        private CurrencyStatistics Statistics => Result.Currencies.Single(c => c.Currency.Equals(Currencies.USDT));
    }

    /// <summary>How many days were followed by a graded day, and how many of those followers were misses, by the zone the day closed in.</summary>
    public sealed record Premise(int GreenDays, int GreenMisses, int OtherDays, int OtherMisses)
    {
        public Premise Plus(Premise other)
        {
            ArgumentNullException.ThrowIfNull(other);
            return new Premise(GreenDays + other.GreenDays, GreenMisses + other.GreenMisses, OtherDays + other.OtherDays, OtherMisses + other.OtherMisses);
        }

        /// <summary>Mark 2: at least 1.5 times the green rate, and no verdict with fewer than ten misses on either side.</summary>
        public string Verdict() =>
            GreenMisses < 10 || OtherMisses < 10 ? "NOT ENOUGH EVIDENCE"
            : (decimal)OtherMisses / OtherDays >= 1.5m * GreenMisses / GreenDays ? "PASS" : "FAIL";
    }

    private sealed record Coin(string Symbol, Outcome Graded, Outcome Ungraded, Outcome Mix, Premise Premise);

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string catalogPath = options.GetValueOrDefault("catalog") ?? throw new ArgumentException("--catalog is required.");
        string[] symbols = options.GetValueOrDefault("symbols", "BTCUSDT,ETHUSDT").Split(',');
        MarketArchive catalog = new(catalogPath);
        List<Coin> coins = [];
        foreach (string symbol in symbols)
        {
            MarketKey key = new(new Symbol(symbol), new Venue("BINANCE"));
            Instrument instrument = catalog.Instrument(key) ?? throw new InvalidOperationException($"{key} is not in the catalog.");
            CandleSeries series = Binance.Series(instrument);
            IReadOnlyList<Bar> bars = catalog.BarsAsync(series).GetAwaiter().GetResult();
            BaselTrafficLightConfig config = new() { StrategyId = new StrategyId("BaselTrafficLight-001"), MarketKey = key, CandleSeries = series };
            if (bars.Count <= Start(config))
            {
                throw new InvalidOperationException($"{series} has {bars.Count} candles; the first purchase needs more than {Start(config)}.");
            }

            coins.Add(One(symbol, instrument, bars, config));
        }

        Marks(coins);
        return 0;
    }

    private static Coin One(string symbol, Instrument instrument, IReadOnlyList<Bar> bars, BaselTrafficLightConfig config)
    {
        Outcome graded = Trade("graded (submitted)", instrument, bars, config);
        Outcome ungraded = Match(graded.Exposure, 3m, 4m, rising: false, value =>
            Trade("A ungraded, matched", instrument, bars, config with { Rule = HoldingRule.Ungraded, FixedMultiplier = value }));
        Outcome mix = Match(graded.Exposure, 0.01m, 0.95m, rising: true, value =>
            Trade("B constant mix, matched", instrument, bars, config with { Rule = HoldingRule.ConstantMix, Weight = value }));
        Outcome volatility = Match(graded.Exposure, 0.001m, 0.10m, rising: true, value =>
            Trade("D volatility target, matched", instrument, bars, config with { Rule = HoldingRule.Volatility, VolatilityTarget = value }));
        Outcome plain = Trade("ungraded at 3, not matched", instrument, bars, config with { Rule = HoldingRule.Ungraded });
        Outcome hold = Trade("C buy 95 % and hold", instrument, bars, config with { Rule = HoldingRule.BuyAndHold });

        Console.WriteLine();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{symbol}: {bars.Count} daily candles, {Binance.Stamp(bars[0].EventTime)} to {Binance.Stamp(bars[^1].EventTime)}; exposure is averaged from candle {Start(config) + 1}"));
        Console.WriteLine("| Rule | Setting | Return % | Max drawdown % | Return / drawdown | Average exposure % | Fees USDT | Fills |");
        Console.WriteLine("| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (Outcome o in new[] { graded, ungraded, mix, hold, volatility, plain })
        {
            string setting = o.Config.Rule switch
            {
                HoldingRule.Ungraded => string.Create(CultureInfo.InvariantCulture, $"multiplier {o.Config.FixedMultiplier:0.######}"),
                HoldingRule.ConstantMix => string.Create(CultureInfo.InvariantCulture, $"weight {o.Config.Weight:0.######}"),
                HoldingRule.Volatility => string.Create(CultureInfo.InvariantCulture, $"daily target {o.Config.VolatilityTarget:0.######}"),
                _ => "-",
            };
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {o.Name} | {setting} | {o.ReturnPercent:0.00} | {o.DrawdownPercent:0.00} | {o.ReturnPerDrawdown:0.00} | {100m * o.Exposure:0.00} | {o.Fees:0.00} | {o.Result.Fills.Count} |"));
        }

        Premise premise = Zones(symbol, bars, config);
        Years(graded, ungraded, mix);
        return new Coin(symbol, graded, ungraded, mix, premise);
    }

    /// <summary>The number of candles before the first one that can start with a holding.</summary>
    private static int Start(BaselTrafficLightConfig config) => config.VarWindow + config.AverageDays;

    private static Outcome Trade(string name, Instrument instrument, IReadOnlyList<Bar> bars, BaselTrafficLightConfig config)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Id.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new BaselTrafficLightStrategy(config));
        engine.Run();
        BacktestResult result = engine.GetResult();
        if (result.FaultedStrategies.Count > 0)
        {
            throw new InvalidOperationException($"{name}: the strategy stopped on an error.");
        }

        return new Outcome(name, config, result, Exposure(result, bars, Start(config)));
    }

    /// <summary>Mean share of equity in the coin at the close, from the first candle that could hold any.</summary>
    private static decimal Exposure(BacktestResult result, IReadOnlyList<Bar> bars, int from)
    {
        decimal cash = 100_000m;
        decimal coin = 0m;
        decimal sum = 0m;
        int next = 0;
        for (int i = 0; i < bars.Count; i++)
        {
            while (next < result.Fills.Count && result.Fills[next].EventTime.Value <= bars[i].EventTime.Value)
            {
                FillReportRow fill = result.Fills[next++];
                decimal signed = fill.Side == OrderSide.Buy ? fill.LastQty.Value : -fill.LastQty.Value;
                coin += signed;
                cash -= (signed * fill.LastPx.Value) + fill.Commission.Amount;
            }

            if (i >= from)
            {
                decimal held = coin * bars[i].Close.Value;
                sum += held / (cash + held);
            }
        }

        return sum / (bars.Count - from);
    }

    /// <summary>
    /// Halves the range until the average exposure meets the goal, and keeps the closest run seen. Bands and stops make
    /// the exposure move in small jumps, so an exact match may not exist.
    /// </summary>
    internal static Outcome Match(decimal goal, decimal low, decimal high, bool rising, Func<decimal, Outcome> run)
    {
        Outcome? best = null;
        for (int i = 0; i < Halvings; i++)
        {
            decimal middle = (low + high) / 2m;
            Outcome outcome = run(middle);
            if (best is null || Math.Abs(outcome.Exposure - goal) < Math.Abs(best.Exposure - goal))
            {
                best = outcome;
            }

            if (outcome.Exposure == goal)
            {
                break;
            }

            if (outcome.Exposure < goal == rising)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return best!;
    }

    /// <summary>Days in each zone, and how often the next day was a miss. Measured on the forecasts alone; no trade enters it.</summary>
    private static Premise Zones(string symbol, IReadOnlyList<Bar> bars, BaselTrafficLightConfig config)
    {
        TrafficLight light = new(config);
        Dictionary<Zone, (int Days, int Misses)> zones = [];
        Zone? yesterday = null;
        foreach (Bar bar in bars)
        {
            Reading reading = light.Add(bar.Close.Value);
            if (yesterday is { } zone && reading.Graded)
            {
                (int days, int misses) = zones.GetValueOrDefault(zone);
                zones[zone] = (days + 1, misses + (reading.Exception ? 1 : 0));
            }

            yesterday = reading.Zone;
        }

        Console.WriteLine();
        Console.WriteLine($"{symbol}: zone at the close, and misses on the day after");
        Console.WriteLine("| Zone | Days | Next-day misses | Rate % |");
        Console.WriteLine("| --- | ---: | ---: | ---: |");
        foreach (Zone zone in Enum.GetValues<Zone>())
        {
            (int days, int misses) = zones.GetValueOrDefault(zone);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {zone} | {days} | {misses} | {(days == 0 ? 0m : 100m * misses / days):0.00} |"));
        }

        (int greenDays, int greenMisses) = zones.GetValueOrDefault(Zone.Green);
        (int yellowDays, int yellowMisses) = zones.GetValueOrDefault(Zone.Yellow);
        (int redDays, int redMisses) = zones.GetValueOrDefault(Zone.Red);
        return new Premise(greenDays, greenMisses, yellowDays + redDays, yellowMisses + redMisses);
    }

    private static void Years(params Outcome[] outcomes)
    {
        Console.WriteLine();
        Console.WriteLine("| Year | " + string.Join(" | ", outcomes.Select(o => $"{o.Name}: return %, max drawdown %")) + " |");
        Console.WriteLine("| --- |" + string.Concat(Enumerable.Repeat(" ---: |", outcomes.Length)));
        List<Dictionary<int, (decimal Return, decimal Drawdown)>> tables = [.. outcomes.Select(o => ByYear(o.Result.EquityCurves[Currencies.USDT]))];
        foreach (int year in tables[0].Keys.Order())
        {
            Console.WriteLine($"| {year} | " + string.Join(" | ", tables.Select(t =>
                string.Create(CultureInfo.InvariantCulture, $"{t[year].Return:0.00}, {t[year].Drawdown:0.00}"))) + " |");
        }
    }

    /// <summary>Each year from the last equity of the year before it. A candle is stamped at the end of its day, so it is dated one tick earlier.</summary>
    private static Dictionary<int, (decimal Return, decimal Drawdown)> ByYear(IReadOnlyList<EquityPoint> curve)
    {
        Dictionary<int, (decimal Return, decimal Drawdown)> years = [];
        decimal last = 100_000m;
        foreach (IGrouping<int, EquityPoint> year in curve.GroupBy(p => p.Timestamp.ToDateTimeUtc().AddTicks(-1).Year))
        {
            decimal first = last;
            decimal peak = first;
            decimal worst = 0m;
            foreach (EquityPoint point in year)
            {
                peak = Math.Max(peak, point.Equity);
                worst = Math.Max(worst, 1m - (point.Equity / peak));
                last = point.Equity;
            }

            years[year.Key] = (100m * ((last / first) - 1m), 100m * worst);
        }

        return years;
    }

    private static void Marks(List<Coin> coins)
    {
        Console.WriteLine();
        Console.WriteLine($"Pass marks over {string.Join(" and ", coins.Select(c => c.Symbol))}");
        if (coins.Count < 2)
        {
            Console.WriteLine("The marks are defined on both coins; with one coin they are only a partial view.");
        }

        Premise pooled = coins.Select(c => c.Premise).Aggregate((a, b) => a.Plus(b));
        Console.WriteLine(
            $"2 premise: {pooled.Verdict()}. Green {pooled.GreenMisses} misses in {pooled.GreenDays} days, yellow and red {pooled.OtherMisses} in {pooled.OtherDays}; the second rate must be at least 1.5 times the first.");

        bool mixFair = coins.All(c => Fair(c.Graded, c.Mix));
        bool ungradedFair = coins.All(c => Fair(c.Graded, c.Ungraded));
        bool smaller = coins.All(c => c.Graded.DrawdownPercent <= 0.85m * c.Mix.DrawdownPercent);
        bool addsDrawdown = coins.All(c => c.Graded.DrawdownPercent < c.Ungraded.DrawdownPercent);
        bool addsRatio = coins.Any(c => c.Graded.ReturnPerDrawdown >= c.Ungraded.ReturnPerDrawdown);
        bool invested = coins.All(c => c.Graded.Exposure >= 0.25m);
        Console.WriteLine($"3 drawdown at least 15 % smaller than control B on every coin: {Word(smaller, mixFair)}");
        Console.WriteLine($"4 what the exception count adds: drawdown smaller than control A on every coin and return / drawdown not lower on at least one: {Word(addsDrawdown && addsRatio, ungradedFair)}");
        Console.WriteLine($"5 average exposure at least 25 % on every coin: {Word(invested, true)}");
        Console.WriteLine("Mark 1 is the separate check command.");
    }

    private static bool Fair(Outcome rule, Outcome control) => Math.Abs(rule.Exposure - control.Exposure) <= ClosestMatch;

    private static string Word(bool passed, bool fair) => !fair ? "NO VERDICT, the control's average exposure is more than 0.5 points away" : passed ? "PASS" : "FAIL";
}
