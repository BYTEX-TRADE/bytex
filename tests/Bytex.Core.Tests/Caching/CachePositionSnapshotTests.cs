using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Caching;

// Why: R6.6 - a position snapshot keeps what an open position was worth at one moment, so a series of them taken
// while the price moves has to say when each was taken.
public class CachePositionSnapshotTests
{
    private static QuoteTick Quote(string bid, string ask, UnixNanos ts) =>
        new(TestIds.BtcUsdt, Price.Parse(bid), Price.Parse(ask), Quantity.Parse("1.000"), Quantity.Parse("1.000"), ts, ts);

    [Fact(Skip = "BUG: #1022 SnapshotPosition stamps every snapshot with the position's last fill time")]
    public void Snapshots_of_an_open_position_are_stamped_with_the_time_of_the_price_they_were_measured_at()
    {
        Cache cache = new();
        CurrencyPair instrument = TestInstruments.BtcUsdt();
        MarketOrder order = TestOrders.Market("O-1", instrument.Id, OrderSide.Buy, "1.000");
        UnixNanos opened = TestOrders.T0;
        Position position = new(instrument, TestEvents.Filled(order, "T-1", "1.000", "50000.00", positionId: new PositionId("P-1"), ts: opened));
        cache.AddPosition(position);

        UnixNanos later = opened + TimeSpan.FromMinutes(1);
        UnixNanos laterStill = opened + TimeSpan.FromMinutes(2);

        cache.AddQuoteTick(Quote("51000.00", "51001.00", later));
        PositionSnapshot first = cache.SnapshotPosition(position);
        cache.AddQuoteTick(Quote("52000.00", "52001.00", laterStill));
        PositionSnapshot second = cache.SnapshotPosition(position);

        Assert.Equal(51_000m, first.MarkPrice!.Value);
        Assert.Equal(52_000m, second.MarkPrice!.Value);
        Assert.Equal(later, first.TsSnapshot);
        Assert.Equal(laterStill, second.TsSnapshot);
    }
}
