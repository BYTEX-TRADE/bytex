using Bytex.Core.Model.Data;
using Sireadell.ClosedOnSunday.Tool;

namespace Sireadell.ClosedOnSunday.Tests;

public sealed class ToolTests
{
    private static readonly long Friday = Run.At(Run.Friday);

    [Theory]
    [InlineData("1577836800000,1.12100000,1.12250000,1.12010000,1.12200000,16792.38000000,1577840399999,18835.1,120")]
    [InlineData("1577836800000000,1.121,1.1225,1.1201,1.122,16792.38,1577840399999999,18835.1,120")]
    public void A_candle_is_read_in_either_unit_of_time(string line)
    {
        HourCandle candle = Archive.Parse(line)!.Value;
        Assert.Equal(("2020-01-01 00:00", 1.121m, 1.122m, 16792.38m, (4, 2)), (Tool.Markets.Stamp(candle.Start), candle.Open, candle.Close, candle.Volume, candle.Decimals));
        Bar bar = Tool.Markets.ToBar(Tool.Markets.Pair("EURUSDT", 4, 2), candle);
        Assert.Equal(1_577_840_400_000_000_000L, bar.EventTime.Value);   // the end of its hour
        Assert.Null(Archive.Parse("open_time,open,high,low,close,volume,close_time,quote_volume"));
        Assert.Throws<InvalidOperationException>(() => Tool.Markets.ToBar(Tool.Markets.Pair("EURUSDT", 3, 2), candle));
    }

    [Fact]
    public void A_candle_written_twice_counts_once_and_two_different_ones_are_an_error()
    {
        HourCandle one = Sample.Candle(5, 1m, 2m), next = Sample.Candle(6, 2m, 1m);
        (HourCandle[] candles, int twice) = Import.InOrder([next, one, one]);
        Assert.Equal([one, next], candles);
        Assert.Equal(1, twice);
        Assert.Throws<InvalidOperationException>(() => Import.InOrder([one, one with { Close = 3m }]));
    }

    [Fact]
    public void The_replay_cannot_see_a_candle_that_has_not_ended()
    {
        Tape tape = Run.Tapes([Run.Road(200, 1.25m)])["EURUSDT"];
        Assert.Equal(1.25m, tape.Close(Friday, Friday));
        Assert.Throws<InvalidOperationException>(() => tape.Close(Friday + 1, Friday));
        Assert.Throws<InvalidOperationException>(() => Replay.Cheaper(tape, Friday, Friday + 46, new Hours()));
    }

    [Theory]
    [InlineData(Run.Sunday + 1)]   // looks one hour ahead, into the candle that its order fills in
    [InlineData(Run.Monday)]       // knows Monday
    public void A_choice_that_knows_a_later_candle_is_found(int peek)
    {
        List<HourCandle>[] candles = [Run.Data(400, 4)];
        Tape tape = Run.Tapes(candles)["EURUSDT"];
        List<SavedOrder> orders = [];
        foreach (long friday in Replay.Fridays(tape, 0, new Hours()))
        {
            long later = friday + peek - Run.Friday;
            bool first = tape.Close(later, later) < tape.Close(friday, later) != (peek == Run.Monday);
            orders.AddRange(Replay.Week(tape, friday, first, 100m).Select(f => new SavedOrder("EURUSDT", f.Sent * Tool.Markets.Hour, f.End, f.Price, f.Coins)));
        }

        Arm arm = new("peeks", "rule", 0, 0, ["EURUSDT"], [100m], 0.05m, orders);
        Assert.False(Check.Verify(arm, Run.Tapes(candles)));
        Assert.Contains(Purchase.Weeks(arm, "EURUSDT"), w => !Check.Known(tape, w.Key, w.Value[0].Sent, new Hours()));
    }

    [Fact]
    public void A_wrong_price_a_second_purchase_and_a_missing_one_are_found()
    {
        List<HourCandle>[] candles = [Run.Data(20, 4)];
        Arm good = Run.InEngine(candles).Arm;
        Assert.True(Check.Verify(good, Run.Tapes(candles)));
        SavedOrder one = good.Orders[5];
        foreach (SavedOrder[] bad in new SavedOrder[][]
        {
            [.. good.Orders.Skip(1)],
            [.. good.Orders, one with { Sent = one.Sent + (20 * Tool.Markets.Hour), End = one.End + 20 }],
            [.. good.Orders.Select(o => o == one ? o with { Price = o.Price + 0.00001m } : o)],
            [.. good.Orders.Select(o => o == one ? o with { Sent = o.Sent - (3 * Tool.Markets.Hour) } : o)],
        })
        {
            Assert.False(Check.Verify(good with { Orders = bad }, Run.Tapes(candles)));
        }
    }

    [Fact]
    public void A_week_counts_once_however_many_markets_bought_in_it()
    {
        Purchase Of(string market, long friday, decimal gain) => new(market, friday, true, 1m / (1m + (gain / 10_000m)), 1m, 1m, null, null, 100m, 100m);
        Purchase[] all = [Of("A", 1, 10m), Of("B", 1, 20m), Of("C", 1, 30m), Of("A", 2, 0m), Of("A", 3, 10m)];
        Stat stat = Stat.Of(all, p => p.AgainstSplit);

        // The weeks are 20, 0 and 10: middle 10, deviation 10, t = 10 / 10 x sqrt(3).
        Assert.Equal((10.0, 1.7321, 3, 5, 80.0), (Math.Round(stat.Mean, 6), Math.Round(stat.T, 4), stat.Weeks, stat.Purchases, stat.Better));
    }

    [Fact]
    public void An_order_belongs_to_the_friday_before_it()
    {
        SavedOrder At(long hour) => new("EURUSDT", (hour * Tool.Markets.Hour) + 1_000_000_000L, hour + 1, 1m, 1m);
        Arm arm = new("x", "rule", 0, 0, ["EURUSDT"], [100m], 0.05m, [At(Friday - 1), At(Friday + 48), At(Friday + 167), At(Friday + 168)]);
        Assert.Equal([Friday - 168, Friday, Friday + 168], Purchase.Weeks(arm, "EURUSDT").Keys.Order());
        Assert.Equal(Friday + 72, Purchase.Weeks(arm with { Shift = 3, Orders = [At(Friday + 72 + 48)] }, "EURUSDT").Keys.Single());
    }

    [Fact]
    public void A_catalog_is_never_written_twice()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Dictionary<string, string> options = new() { ["catalog"] = Path.Combine(folder, "catalog"), ["weeks"] = "3" };
            Assert.Equal(0, Sample.Run(options));
            Assert.Throws<InvalidOperationException>(() => Sample.Run(options));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("EURUSDT", "EUR", "USDT")]
    [InlineData("USDTTRY", "USDT", "TRY")]
    [InlineData("PAXGUSDT", "PAXG", "USDT")]
    public void Both_sides_of_a_pair(string symbol, string bought, string paid) => Assert.Equal((bought, paid), Tool.Markets.Split(symbol));
}
