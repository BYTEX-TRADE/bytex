namespace Astrorehan.CrowdedLongs;

/// <summary>What the strategy remembers about one coin, one value per UTC day. A day it never heard about stays NaN.</summary>
public sealed class CoinHistory
{
    private readonly Dictionary<int, double> _close = [];
    private readonly Dictionary<int, double> _turnover = [];
    private readonly Dictionary<int, double>[] _crowd = [[], []];

    public CoinHistory(string symbol) => Symbol = symbol;

    public string Symbol { get; }

    public void AddDay(int day, double close, double turnover)
    {
        _close[day] = close;
        _turnover[day] = turnover;
    }

    /// <summary>Adds a long/short ratio read at the end of <paramref name="day"/>.</summary>
    public void AddRatio(CrowdRatio ratio, int day, double value)
    {
        if (value > 0)
        {
            _crowd[(int)ratio][day] = Math.Log(value);
        }
    }

    /// <summary>Average daily turnover, or NaN unless the coin traded on every one of the days.</summary>
    public double AverageTurnover(int day, int days)
    {
        double sum = 0;
        for (int d = day - days + 1; d <= day; d++)
        {
            if (!_turnover.TryGetValue(d, out double value))
            {
                return double.NaN;
            }

            sum += value;
        }

        return sum / days;
    }

    /// <summary>Sample deviation of daily log returns, or NaN when fewer than <paramref name="needed"/> are known.</summary>
    public double Volatility(int day, int days, int needed)
    {
        List<double> returns = [];
        for (int d = day - days + 1; d <= day; d++)
        {
            if (_close.TryGetValue(d, out double now) && _close.TryGetValue(d - 1, out double before))
            {
                returns.Add(Math.Log(now / before));
            }
        }

        if (returns.Count < needed)
        {
            return double.NaN;
        }

        double mean = returns.Average();
        return Math.Sqrt(returns.Sum(x => (x - mean) * (x - mean)) / (returns.Count - 1));
    }

    /// <summary>How far the recent average log ratio stands above this coin's own long average.</summary>
    public double Crowding(CrowdRatio ratio, int day, int recentDays, int recentNeeded, int baselineDays, int baselineNeeded) =>
        Average(ratio, day, recentDays, recentNeeded) - Average(ratio, day, baselineDays, baselineNeeded);

    private double Average(CrowdRatio ratio, int day, int days, int needed)
    {
        double sum = 0;
        int count = 0;
        for (int d = day - days + 1; d <= day; d++)
        {
            if (_crowd[(int)ratio].TryGetValue(d, out double value))
            {
                sum += value;
                count++;
            }
        }

        return count < needed ? double.NaN : sum / count;
    }
}

/// <summary>The two ratios Binance publishes for every perpetual.</summary>
public enum CrowdRatio
{
    /// <summary>Accounts that are net long over accounts that are net short. Every account counts once.</summary>
    Accounts,

    /// <summary>Long over short position size held by the 20% of accounts with the largest balances.</summary>
    TopTraderPositions,
}
