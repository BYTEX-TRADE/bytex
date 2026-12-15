using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Time bars are stamped with their CLOSE time by default (MarketDataServiceConfig.TimeBarsTimestampOnClose = true,
// docs/concepts/data.md; the Binance/Bybit adapters stamp closeTime + 1 ms the same way). So the last bar of a UTC day,
// which covers 23:59-00:00, carries EventTime 00:00:00 of the NEXT day. VWAP is documented as resetting daily (UTC),
// so that bar's volume belongs to the day it traded in, not to the next session.
public class VwapCloseStampedBarDayTests
{
    private static readonly UnixNanos Day2 = Make.Epoch2024.AddNanos(UnixNanos.NanosPerDay);
    private const long Minute = 60L * 1_000_000_000L;

    [Fact(Skip = "BUG: #789 - VWAP puts the last close-stamped bar of a day into the next day")]
    public void The_last_bar_of_a_day_stamped_on_its_close_stays_in_that_days_vwap()
    {
        VolumeWeightedAveragePrice vwap = new();

        // 1-minute bars (Make.CandleSeries), stamped on close:
        // A: 23:58-23:59 day 1, stamped Day2 - 1 min, typical (101 + 99 + 100) / 3 = 100, volume 1
        // B: 23:59-00:00 day 1, stamped Day2 exactly, typical (111 + 109 + 110) / 3 = 110, volume 1
        // C: 00:00-00:01 day 2, stamped Day2 + 1 min, typical (201 + 199 + 200) / 3 = 200, volume 1
        vwap.Update(Make.Bar(high: 101m, low: 99m, close: 100m, volume: 1m, ts: Day2.AddNanos(-Minute)));
        vwap.Update(Make.Bar(high: 111m, low: 109m, close: 110m, volume: 1m, ts: Day2));

        // Day 1 VWAP over A and B: (100 * 1 + 110 * 1) / (1 + 1) = 105
        Assert.Equal(105m, vwap.Value);

        vwap.Update(Make.Bar(high: 201m, low: 199m, close: 200m, volume: 1m, ts: Day2.AddNanos(Minute)));

        // Day 2 VWAP is C alone: 200 * 1 / 1 = 200
        Assert.Equal(200m, vwap.Value);
    }
}
