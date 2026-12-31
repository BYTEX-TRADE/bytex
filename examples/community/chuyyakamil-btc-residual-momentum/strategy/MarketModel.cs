using Bytex.Indicators;

namespace Chuyyakamil.ResidualMomentum;

/// <summary>One coin's daily returns explained by BTC: r = alpha + beta * btc + residual.</summary>
/// <param name="Alpha">Daily return left over once the BTC part is removed.</param>
/// <param name="Beta">Hedge ratio: how much BTC to sell per unit of the coin.</param>
/// <param name="TStat">Alpha divided by its standard error.</param>
/// <param name="ResidualVol">Daily standard deviation of what BTC does not explain.</param>
/// <param name="RSquared">Share of the coin's variance that BTC explains, 0 to 1.</param>
public sealed record CoinFit(decimal Alpha, decimal Beta, decimal TStat, decimal ResidualVol, decimal RSquared);

public static class MarketModel
{
    /// <summary>Ordinary least squares. Null when either series is flat or the fit leaves no residual.</summary>
    public static CoinFit? Fit(IReadOnlyList<decimal> coin, IReadOnlyList<decimal> btc)
    {
        int n = coin.Count;
        if (n != btc.Count || n < 3)
        {
            throw new ArgumentException("The fit needs at least three paired returns.", nameof(coin));
        }

        decimal meanX = btc.Sum() / n;
        decimal meanY = coin.Sum() / n;
        decimal sxx = 0m, syy = 0m, sxy = 0m;
        for (int i = 0; i < n; i++)
        {
            decimal dx = btc[i] - meanX;
            decimal dy = coin[i] - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        if (sxx == 0m || syy == 0m)
        {
            return null;
        }

        decimal beta = sxy / sxx;
        decimal residual = syy - (beta * sxy);
        return Finish(meanY - (beta * meanX), beta, residual, syy, (1m / n) + (meanX * meanX / sxx), n - 2);
    }

    /// <summary>The control: the same statistic on the raw return, with BTC left in and no hedge.</summary>
    public static CoinFit? FitRaw(IReadOnlyList<decimal> coin)
    {
        int n = coin.Count;
        decimal mean = coin.Sum() / n;
        decimal syy = coin.Sum(y => (y - mean) * (y - mean));
        return Finish(mean, 0m, syy, syy, 1m / n, n - 1);
    }

    private static CoinFit? Finish(decimal alpha, decimal beta, decimal residual, decimal total, decimal leverage, int freedom)
    {
        // Decimal rounding can leave a perfect fit a hair below zero.
        if (residual <= total * 0.000000000001m)
        {
            return null;
        }

        decimal variance = residual / freedom;
        return new CoinFit(alpha, beta, alpha / DecimalMath.Sqrt(variance * leverage), DecimalMath.Sqrt(variance), 1m - (residual / total));
    }
}
