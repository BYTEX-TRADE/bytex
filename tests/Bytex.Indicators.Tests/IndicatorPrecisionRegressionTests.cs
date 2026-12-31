using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public sealed class IndicatorPrecisionRegressionTests
{
    [Fact]
    public void Issue3085_Trade_weights_keep_tiny_products_and_large_representable_means()
    {
        VolumeWeightedAveragePrice vwap = new();
        var time = Make.Epoch2024;
        TradeTick Trade(decimal price) => new(Make.Instrument, new Price(price, 14), new Quantity(1e-15m, 15),
            AggressorSide.Buyer, new TradeId("trade"), time, time);
        vwap.Update(Trade(1e-14m));
        Assert.Equal(1e-14m, vwap.Value);
        vwap.Update(Trade(3e-14m));
        Assert.Equal(2e-14m, vwap.Value);

        DateOnly next = new(2025, 1, 1);
        vwap.UpdateRaw(1e28m, 10m, next.AddDays(-1));
        Assert.Equal(1e28m, vwap.Value);
        vwap.UpdateRaw(2m, decimal.MaxValue, next);
        Assert.Equal(2m, vwap.Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => vwap.UpdateRaw(10m, -1m, next.AddDays(1)));
        Assert.Equal(2m, vwap.Value);
        vwap.UpdateRaw(4m, decimal.MaxValue, next);
        Assert.Equal(3m, vwap.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue3136_A_gap_cannot_flip_onto_a_stale_band_on_the_wrong_side(bool rising)
    {
        var trend = new Supertrend();
        for (int i = 0; i < 10; i++) { trend.Update(Make.Bar(100.1m, 99.9m, rising ? 100.1m : 99.9m)); }
        decimal close = rising ? 101m : 99m;
        trend.Update(rising ? Make.Bar(110m, 100m, close) : Make.Bar(100m, 90m, close));
        Assert.True(trend.Flipped);
        Assert.Equal(rising ? -1 : 1, trend.Direction);
        decimal stop = trend.Value;
        Assert.True(rising ? stop > close : stop < close);
        trend.Update(Make.Bar(101m, 99m, 100m));
        Assert.False(trend.Flipped);
        Assert.True(rising ? trend.Value <= stop : trend.Value >= stop);
    }

    [Fact]
    public void Issue3221_Regression_with_representable_extreme_slope_keeps_rolling()
    {
        LinearRegression fit = new(3);
        fit.UpdateRaw(decimal.MinValue);
        fit.UpdateRaw(0m);
        fit.UpdateRaw(decimal.MaxValue);
        Assert.Equal(decimal.MaxValue, fit.Slope);
        Assert.Equal(decimal.MinValue, fit.Intercept);
        Assert.Equal(decimal.MaxValue, fit.Value);
        Assert.Equal(1m, fit.RSquared);
        fit.UpdateRaw(0m);
        Assert.Equal(0m, fit.Slope);
        Assert.Equal(0m, fit.RSquared);
        fit.UpdateRaw(decimal.MinValue);
        Assert.Equal(decimal.MinValue, fit.Slope);
    }

    [Fact]
    public void Issue3263_Unknown_parameters_never_turn_into_defaults()
    {
        BuiltinIndicatorFactory factory = new();
        foreach (string name in factory.Names)
        {
            var error = Assert.Throws<ArgumentException>(() => factory.Create(name, new Dictionary<string, string> { ["peroid"] = "19" }));
            Assert.Contains("peroid", error.Message, StringComparison.Ordinal);
        }
        Assert.Equal("SMA(19)", factory.Create("SMA", new Dictionary<string, string> { ["period"] = "19" }).Name);
        Assert.Equal("SMA(20)", factory.Create("SMA", new Dictionary<string, string>()).Name);
    }
}
