using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Sireadell.ThreeTimesHindsight.Tool;

namespace Sireadell.ThreeTimesHindsight.Tests;

public sealed class ToolTests
{
    [Theory]
    [InlineData("1583020800000,8523.61000000,8550.00,8500.00,8540.5,12.345678,1583024399999,1", 1_583_024_400_000_000_000L)]
    [InlineData("1735689600000000,8523.61,8550.00,8500.00,8540.5,12.345678,1735693199999999,1", 1_735_693_200_000_000_000L)]
    public void Candles_are_stamped_at_their_end_in_either_unit(string line, long at)
    {
        CurrencyPair btc = Coins.Spot("BTC");
        Bar bar = Binance.Candle(line, btc, Coins.Series(btc.Id))!.Value;
        Assert.Equal((at, 8523.61m, 8540.5m), (bar.EventTime.Value, bar.Open.Value, bar.Close.Value));
    }

    [Fact]
    public void A_price_with_too_many_decimals_stops_the_import()
    {
        CurrencyPair btc = Coins.Spot("BTC");
        Assert.Throws<InvalidOperationException>(() => Binance.Candle("1583020800000,8523.611,8550,8500,8540,1,0", btc, Coins.Series(btc.Id)));
        Assert.Null(Binance.Candle("open_time,open,high,low,close,volume", btc, Coins.Series(btc.Id)));
    }

    [Fact]
    public void A_payment_keeps_its_time_and_rate()
    {
        FundingRateUpdate payment = Binance.Payment("1583020800003,8,-0.00012345", Coins.PerpKey("BTC"))!;
        Assert.Equal((1_583_020_800_003_000_000L, -0.00012345m), (payment.EventTime.Value, payment.Rate));
        Assert.Null(Binance.Payment("calc_time,funding_interval_hours,last_funding_rate", Coins.PerpKey("BTC")));
    }

    [Fact]
    public void Drawdown_is_measured_from_the_best_so_far()
    {
        Performance p = Performance.Of(100m, [110m, 99m, 121m]);
        Assert.Equal((21m, 10m), (p.ReturnPercent, p.DrawdownPercent));
        Assert.False(Performance.Of(100m, [90m]).Beats(p));
    }
}
