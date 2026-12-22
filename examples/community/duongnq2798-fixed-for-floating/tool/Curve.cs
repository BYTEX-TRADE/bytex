using Bytex.Core.Model.Primitives;

namespace FixedForFloating.Tool;

/// <summary>Return, drawdown and Sharpe ratio of one part of an equity curve.</summary>
internal sealed class Curve
{
    /// <summary>First instant of the holdout.</summary>
    public static readonly UnixNanos Holdout = UnixNanos.Parse("2025-01-01T00:00:00Z");

    private readonly List<(UnixNanos Time, decimal Equity)> _points;

    public Curve(decimal start, IEnumerable<(UnixNanos Time, decimal Equity)> points)
    {
        Start = start;
        _points = [.. points];
    }

    public decimal Start { get; }

    public decimal End => _points.Count == 0 ? Start : _points[^1].Equity;

    public decimal Return => (End / Start) - 1m;

    /// <summary>The part before the holdout, or the holdout itself starting from the equity it inherits.</summary>
    public Curve Part(bool development)
    {
        List<(UnixNanos Time, decimal Equity)> before = [.. _points.TakeWhile(p => p.Time < Holdout)];
        return development ? new Curve(Start, before) : new Curve(before.Count == 0 ? Start : before[^1].Equity, _points.Skip(before.Count));
    }

    public IEnumerable<(int Year, decimal Return)> Years()
    {
        decimal opening = Start;
        foreach (IGrouping<int, (UnixNanos Time, decimal Equity)> year in _points.GroupBy(p => p.Time.ToDateTimeOffset().Year))
        {
            decimal closing = year.Last().Equity;
            yield return (year.Key, (closing / opening) - 1m);
            opening = closing;
        }
    }

    /// <summary>Largest fall from a peak, in money and as a share of that peak.</summary>
    public (decimal Money, decimal Share) Drawdown()
    {
        decimal peak = Start;
        decimal money = 0m;
        decimal share = 0m;
        foreach ((_, decimal equity) in _points)
        {
            peak = Math.Max(peak, equity);
            money = Math.Max(money, peak - equity);
            share = Math.Max(share, (peak - equity) / peak);
        }

        return (money, share);
    }

    /// <summary>Daily returns, annualised with the root of 252 as the engine does, although this market has no days off.</summary>
    public double Sharpe()
    {
        List<double> returns = [];
        decimal previous = Start;
        foreach (decimal close in _points.GroupBy(p => p.Time.ToDateTimeOffset().Date).Select(day => day.Last().Equity))
        {
            returns.Add((double)((close / previous) - 1m));
            previous = close;
        }

        if (returns.Count < 2)
        {
            return 0d;
        }

        double mean = returns.Average();
        double deviation = Math.Sqrt(returns.Sum(r => (r - mean) * (r - mean)) / (returns.Count - 1));
        return deviation == 0d ? 0d : mean / deviation * Math.Sqrt(252d);
    }
}
