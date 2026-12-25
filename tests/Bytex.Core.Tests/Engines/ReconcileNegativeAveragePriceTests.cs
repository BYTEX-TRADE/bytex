using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: prices below zero are valid for some contracts, and Position already measures returns against the
// absolute entry. Reconciliation treated a reported average that was not positive as missing, so a venue
// position opened below zero was dropped, or adopted at an unrelated quote.
public class ReconcileNegativeAveragePriceTests
{
    private static UnixNanos At(int seconds) => TestOrders.T0 + TimeSpan.FromSeconds(seconds);

    [Fact]
    public void A_reported_position_opened_below_zero_is_adopted_at_the_venues_average_price()
    {
        ExecHarness h = new();
        PositionStatusReport report = new(
            TestIds.BinanceAccount,
            TestIds.BtcUsdt,
            PositionSide.Long,
            Quantity.Parse("0.250"),
            At(9),
            At(10),
            Guid.NewGuid(),
            AvgPxOpen: -20m);

        h.Engine.ReconcileMassStatus(new ExecutionMassStatus(
            h.Client.ClientId, TestIds.BinanceAccount, TestIds.Binance, [], [], [report], At(10), Guid.NewGuid()));

        Position position = Assert.Single(h.Cache.PositionsOpen());
        Assert.Equal(-20m, position.AvgPxOpen);
    }
}
