using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Price volume trend: cumulative volume * (close - previous close) / previous close.
public class PriceVolumeTrendTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // close   10    11      11    9.9     10.89
        // volume  100   200     300   100     1000
        // change        +10%    0     -10%    +10%
        // PVT     0     20      20    10      110
        PriceVolumeTrend pvt = new();
        (decimal Close, decimal Volume, decimal Expected)[] rows =
        [
            (10m, 100m, 0m),
            (11m, 200m, 20m),
            (11m, 300m, 20m),
            (9.9m, 100m, 10m),
            (10.89m, 1000m, 110m),
        ];

        foreach ((decimal close, decimal volume, decimal expected) in rows)
        {
            pvt.Update(Make.Bar(high: close + 1m, low: close - 1m, close: close, volume: volume));
            Assert.Equal(expected, pvt.Value);
        }
    }

    [Fact]
    public void Trades_use_price_as_the_close_and_size_as_the_volume()
    {
        PriceVolumeTrend pvt = new();

        pvt.Update(Make.Trade(price: 100m, size: 7m));
        pvt.Update(Make.Trade(price: 110m, size: 30m));

        Assert.Equal(3m, pvt.Value);
    }

    [Fact]
    public void A_quote_is_refused_and_a_raw_value_only_moves_the_reference()
    {
        PriceVolumeTrend pvt = new();
        Assert.Throws<NotSupportedException>(() => pvt.Update(Make.Quote(bid: 9m, ask: 11m)));

        pvt.Update(Make.Bar(high: 11m, low: 9m, close: 10m, volume: 100m));
        pvt.UpdateRaw(20m);
        Assert.Equal(0m, pvt.Value);

        // 22 is +10% from the raw reference of 20.
        pvt.Update(Make.Bar(high: 23m, low: 21m, close: 22m, volume: 50m));
        Assert.Equal(5m, pvt.Value);
    }

    [Fact]
    public void Reset_returns_the_running_total_to_zero()
    {
        PriceVolumeTrend pvt = new();
        pvt.Update(Make.Bar(high: 11m, low: 9m, close: 10m, volume: 100m));
        pvt.Update(Make.Bar(high: 12m, low: 10m, close: 11m, volume: 100m));
        Assert.Equal(10m, pvt.Value);

        pvt.Reset();
        Assert.False(pvt.HasInputs);
        Assert.False(pvt.IsInitialized);
        Assert.Equal(0m, pvt.Value);

        pvt.Update(Make.Bar(high: 101m, low: 99m, close: 100m, volume: 999m));
        Assert.Equal(0m, pvt.Value);
    }
}
