using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace RebalancePremium.Tool;

/// <summary>A stretch of the run, from midnight to midnight UTC.</summary>
public sealed record Window(string Name, DateOnly From, DateOnly To)
{
    public static readonly DateOnly RunStart = new(2020, 1, 1);
    public static readonly DateOnly Holdout = new(2024, 1, 1);
    public static readonly DateOnly RunEnd = new(2026, 12, 1);

    public static IEnumerable<Window> Years() => Enumerable.Range(RunStart.Year, RunEnd.Year - RunStart.Year + 1)
        .Select(y => new Window(y.ToString(CultureInfo.InvariantCulture), new DateOnly(y, 1, 1), y == RunEnd.Year ? RunEnd : new DateOnly(y + 1, 1, 1)));

    public static IEnumerable<Window> All() => [new("development", RunStart, Holdout), new("holdout", Holdout, RunEnd), .. Years()];
}

public sealed record Fill(string Symbol, bool IsBuy, decimal Quantity, decimal Price, decimal Commission, UnixNanos Time)
{
    public decimal Notional => Quantity * Price;
}

/// <summary>The parts of an engine report the figures are made from.</summary>
public sealed record RunReport(string RunId, IReadOnlyList<(UnixNanos Time, decimal Equity)> Equity, IReadOnlyList<Fill> Fills)
{
    public static RunReport Load(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement root = document.RootElement;
        return new RunReport(
            root.GetProperty("runId").GetString()!,
            [.. root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray().Select(p => (Time(p, "timestamp"), p.GetProperty("equity").GetDecimal()))],
            [.. root.GetProperty("fills").EnumerateArray().Select(f => new Fill(
                Text(f, "marketKey").Split('/')[^1],
                Text(f, "side") == "buy",
                Number(Text(f, "lastQty")),
                Number(Text(f, "lastPx")),
                Number(Text(f, "commission").Split(' ')[0]),
                Time(f, "eventTime")))]);
    }

    /// <summary>A constant share of the equity in one coin, reset at every close, and the rest in cash.</summary>
    public static RunReport Holding(IReadOnlyList<Bar> bars, decimal share)
    {
        ArgumentNullException.ThrowIfNull(bars);
        List<(UnixNanos, decimal)> equity = [(bars[0].EventTime, 1m)];
        for (int i = 1; i < bars.Count; i++)
        {
            equity.Add((bars[i].EventTime, equity[^1].Item2 * (1m + share * (bars[i].Close.Value / bars[i - 1].Close.Value - 1m))));
        }

        return new RunReport("", equity, []);
    }

    private static string Text(JsonElement row, string name) => row.GetProperty(name).GetString()!;

    private static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture);

    private static UnixNanos Time(JsonElement row, string name) => new(row.GetProperty(name).GetInt64());
}

/// <summary>The figures of one run in one window. Returns are fractions, money is USDT, a year is 365 days.</summary>
public sealed record Figures(double LogGrowth, double AnnualReturn, double Volatility, double Sharpe, double MaxDrawdown, double Turnover, decimal Fees, int Fills)
{
    public const string Header = "log_growth,annual_return,volatility,sharpe,max_drawdown,turnover_per_year,fees_usdt,fills";

    public static Figures Of(RunReport run, Window window)
    {
        UnixNanos from = Midnight(window.From);
        UnixNanos to = Midnight(window.To);
        List<(UnixNanos Time, decimal Equity)> curve = [.. run.Equity.Where(p => p.Time >= from && p.Time <= to)];
        double[] daily = DailyLogGrowth(run, window);
        double[] returns = [.. daily.Select(g => Math.Exp(g) - 1d)];
        double deviation = Deviation(returns);
        decimal peak = 0m;
        decimal worst = 0m;
        foreach ((_, decimal equity) in curve)
        {
            peak = Math.Max(peak, equity);
            worst = Math.Max(worst, 1m - equity / peak);
        }

        // One stamped at the first midnight was decided in the window before.
        List<Fill> fills = [.. run.Fills.Where(f => f.Time > from && f.Time <= to)];
        double years = daily.Length / 365d;
        return new Figures(
            daily.Sum(),
            Math.Exp(daily.Sum() / years) - 1d,
            deviation * Math.Sqrt(365d),
            returns.Average() / deviation * Math.Sqrt(365d),
            (double)worst,
            (double)(fills.Sum(f => f.Notional) / 2m / curve.Average(p => p.Equity)) / years,
            fills.Sum(f => f.Commission),
            fills.Count);
    }

    /// <summary>Log growth of the equity from one midnight to the next.</summary>
    public static double[] DailyLogGrowth(RunReport run, Window window)
    {
        decimal[] equity = [.. run.Equity.Where(p => p.Time >= Midnight(window.From) && p.Time <= Midnight(window.To) && p.Time.Value % UnixNanos.NanosPerDay == 0).Select(p => p.Equity)];
        double[] growth = new double[equity.Length - 1];
        for (int i = 1; i < equity.Length; i++)
        {
            growth[i - 1] = Math.Log((double)(equity[i] / equity[i - 1]));
        }

        return growth;
    }

    /// <summary>How many standard errors the mean daily difference of two runs is away from zero.</summary>
    public static double PairedT(RunReport a, RunReport b, Window window)
    {
        double[] difference = [.. DailyLogGrowth(a, window).Zip(DailyLogGrowth(b, window), (x, y) => x - y)];
        return difference.Average() / Deviation(difference) * Math.Sqrt(difference.Length);
    }

    public static UnixNanos Midnight(DateOnly date) => UnixNanos.FromDateTime(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    public string ToCsv() => string.Join(',', new[] { LogGrowth, AnnualReturn, Volatility, Sharpe, MaxDrawdown, Turnover }.Select(Rounded)) +
        string.Create(CultureInfo.InvariantCulture, $",{Fees:F2},{Fills}");

    /// <summary>Four decimals; adding zero turns a negative zero into a plain one.</summary>
    public static string Rounded(double value) => (Math.Round(value, 4) + 0d).ToString("F4", CultureInfo.InvariantCulture);

    private static double Deviation(double[] values)
    {
        double mean = values.Average();
        return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Length - 1));
    }
}

/// <summary>
/// What theory says rebalancing an equal-weight basket earns in a period, before costs, in log growth.
/// <para><c>HalfGap</c> is the textbook figure: half of the average coin variance less the basket variance.</para>
/// <para><c>OverAverageCoin</c> is what it approximates: daily rebalancing against the AVERAGE coin's log growth.</para>
/// <para><c>HoldingOverAverageCoin</c> is what buying the same coins and doing nothing earns over that same average.</para>
/// Nobody can hold the average log growth, so only the difference of the last two is money.
/// </summary>
public sealed record Textbook(double HalfGap, double OverAverageCoin, double HoldingOverAverageCoin)
{
    public double OverHolding => OverAverageCoin - HoldingOverAverageCoin;

    /// <summary>One row per coin, one column per midnight; every row starts at a positive price.</summary>
    public static Textbook Of(IReadOnlyList<decimal[]> closes)
    {
        ArgumentNullException.ThrowIfNull(closes);
        double[][] returns = [.. closes.Select(BasketMath.Returns)];
        double[] basket = [.. Enumerable.Range(0, returns[0].Length).Select(day => returns.Average(r => r[day]))];
        double[] growth = [.. closes.Select(c => (double)(c[^1] / c[0]))];
        double averageLog = growth.Average(Math.Log);
        return new Textbook(
            (returns.Average(Variance) - Variance(basket)) / 2d * basket.Length,
            basket.Sum(r => Math.Log(1d + r)) - averageLog,
            Math.Log(growth.Average()) - averageLog);
    }

    private static double Variance(double[] returns)
    {
        double mean = returns.Average();
        return returns.Sum(r => (r - mean) * (r - mean)) / (returns.Length - 1);
    }
}
