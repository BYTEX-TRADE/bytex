using Xunit;

namespace Chuyyakamil.ResidualMomentum.Tests;

public sealed class MarketModelTests
{
    private static readonly decimal[] Btc = [0.01m, 0.02m, 0.03m, 0.04m];
    private static readonly decimal[] Coin = [0.02m, 0.01m, 0.04m, 0.03m];

    // By hand: Sxx = Syy = 0.0005, Sxy = 0.0003, so beta = 0.6, alpha = 0.025 - 0.6 * 0.025 = 0.01,
    // residual sum = 0.0005 - 0.6 * 0.0003 = 0.00032, variance = 0.00032 / 2 = 0.00016,
    // se(alpha)^2 = 0.00016 * (1/4 + 0.025^2 / 0.0005) = 0.00024.
    [Fact]
    public void Fit_matches_the_hand_calculation()
    {
        CoinFit fit = MarketModel.Fit(Coin, Btc)!;

        Assert.Equal(0.6m, fit.Beta, 12);
        Assert.Equal(0.01m, fit.Alpha, 12);
        Assert.Equal(0.36m, fit.RSquared, 12);
        Assert.Equal(0.0126491106m, fit.ResidualVol, 10);
        Assert.Equal(0.6454972244m, fit.TStat, 10);
    }

    [Fact]
    public void Adding_more_btc_to_the_coin_changes_beta_and_nothing_else_about_its_own_drift()
    {
        decimal[] geared = Coin.Zip(Btc, (c, b) => c + (2m * b)).ToArray();

        CoinFit plain = MarketModel.Fit(Coin, Btc)!;
        CoinFit more = MarketModel.Fit(geared, Btc)!;

        Assert.Equal(plain.Beta + 2m, more.Beta, 12);
        Assert.Equal(plain.TStat, more.TStat, 10);
        Assert.Equal(plain.ResidualVol, more.ResidualVol, 12);
    }

    [Fact]
    public void A_coin_that_only_copies_btc_has_no_fit()
    {
        Assert.Null(MarketModel.Fit(Btc.Select(b => 1.5m * b).ToArray(), Btc));
        Assert.Null(MarketModel.Fit([0m, 0m, 0m, 0m], Btc));
        Assert.Null(MarketModel.Fit(Coin, [0.01m, 0.01m, 0.01m, 0.01m]));
    }

    [Fact]
    public void Unpaired_returns_are_refused() =>
        Assert.Throws<ArgumentException>(() => MarketModel.Fit(Coin, [0.01m, 0.02m, 0.03m]));

    // Mean 0.025, variance 0.0005 / 3, so t = 0.025 / sqrt(0.0005 / 12) = 3.8729833462.
    [Fact]
    public void Raw_control_is_a_plain_t_statistic_without_beta()
    {
        CoinFit fit = MarketModel.FitRaw(Coin)!;

        Assert.Equal(0m, fit.Beta);
        Assert.Equal(3.8729833462m, fit.TStat, 10);
    }
}
