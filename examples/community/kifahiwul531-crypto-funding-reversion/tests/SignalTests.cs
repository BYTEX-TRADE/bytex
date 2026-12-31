using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Xunit;
using static Bytex.Community.FundingReversion.Tests.Scenario;

namespace Bytex.Community.FundingReversion.Tests;

public sealed class SignalTests
{
    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, -1)]
    [InlineData(true, 1)]
    [InlineData(true, -1)]
    public void OpenPositionsReceiveOrPayExactlyOnceBeforeNormalization(bool isLong, int rateSign)
    {
        decimal entry = isLong ? 9_886m : 10_114m;
        decimal quantity = isLong ? 0.202m : 0.197m; // floor(2000 / entry, 0.001)
        decimal signed = isLong ? quantity : -quantity;
        FundingRateUpdate settlement = Rate(24, rateSign * 0.00003m, 7);
        List<IData> data = [.. Setup(isLong), Fill(17, isLong)];
        for (int hour = 18; hour < 24; hour++)
        {
            data.Add(Candle(hour, entry, entry + 1m, entry - 1m, entry));
        }

        data.Add(settlement);
        BacktestResult result = Run(data);
        PositionReportRow position = Assert.Single(result.Positions);
        Assert.Equal(isLong ? PositionSide.Long : PositionSide.Short, position.EntrySide);
        Assert.Equal(entry, position.AvgPxOpen);
        Assert.Equal(quantity, position.PeakQuantity.Value);
        Assert.Equal(Fill(17).EventTime, position.TsOpened);
        Assert.Equal("funding-normalized", position.ExitReason);
        Assert.Equal(settlement.EventTime, position.TsClosed);

        FundingReportRow payment = Assert.Single(result.Funding);
        decimal expected = decimal.Round(-signed * entry * settlement.Rate, 8, MidpointRounding.ToEven);
        Assert.Equal(signed, payment.Quantity);
        Assert.Equal(entry, payment.Price);
        Assert.Equal(expected, payment.Amount);
        Assert.Equal("USDT", payment.Currency.Code);
        Assert.Equal(settlement.EventTime, payment.Timestamp);
        Assert.Contains("funding", result.Applied);
        Assert.Equal(2, result.Fills.Count);
        Assert.Equal(LiquiditySide.Maker, result.Fills[0].LiquiditySide);
        Assert.Equal(LiquiditySide.Taker, result.Fills[1].LiquiditySide);
        decimal exit = result.Fills[1].LastPx.Value;
        decimal fees = decimal.Round(entry * quantity * 0.0002m, 8) + decimal.Round(exit * quantity * 0.0005m, 8);
        CurrencyStatistics stats = Assert.Single(result.Currencies);
        Assert.Equal(fees, stats.TotalCommissions);
        Assert.Equal(10_000m + signed * (exit - entry) - fees + expected, stats.EndingBalance);
    }

    [Fact]
    public void PriceStretchRateFloorZScoreAndRegimeMustAllAgree()
    {
        List<IData> setup = Setup();
        Assert.Equal(3, Run(setup).Orders.Count);
        Assert.Empty(Run(setup, Settings with { MaxAdx = 49m }).Orders);
        Assert.Empty(Run(setup, Settings with { StretchAtr = 1.2m }).Orders);
        Assert.Empty(Run(setup, Settings with { MinAbsRate = 0.00021m }).Orders);
        Assert.Empty(Run(setup, Settings with { EntryZ = 21m }).Orders);
        Assert.Empty(Run(setup, Settings with { EmaPeriod = 18 }).Orders);
        Assert.Empty(Run(setup, Settings with { FundingWindow = 3 }).Orders);
        Assert.Empty(Run(setup, Settings with { MaxNotional = 50m }).Orders);
        Assert.Empty(Run([.. Baseline(), Rate(16, -0.0002m), Stretch(16)]).Orders);
        Assert.Empty(Run([.. Baseline(), Rate(16, 0.0002m), Stretch(16, true)]).Orders);
        Assert.Empty(Run([.. Baseline(), Rate(16, 0.0002m), Stretch(16) with { IsRevision = true }]).Orders);
    }

    [Fact]
    public void RsiVetoIsIndependentOfTheStretchAndAdxFilters()
    {
        // A small pullback before the upside shock leaves RSI below 100 while the price is still stretched.
        List<IData> data = Baseline();
        data[^1] = Candle(15, 10_000m, 10_010m, 9_990m, 9_990m);
        data.Add(Rate(16, 0.0002m));
        data.Add(Stretch(16));
        Assert.Equal(3, Run(data).Orders.Count);
        Assert.Empty(Run(data, Settings with { RsiExtreme = 100m }).Orders);
    }

    [Fact]
    public void MissingStaleDuplicateAndFutureRatesNeverCreateAnExtraObservation()
    {
        Assert.Empty(Run([.. Baseline(), Stretch(16), Rate(24, 0.0002m), Stretch(24)]).Orders);
        Assert.Empty(Run([.. Baseline(), Rate(16, 0.0002m), Stretch(24)]).Orders);
        Assert.Empty(Run([.. Baseline(), Rate(16, 0.0002m), Stretch(23)]).Orders);
        Assert.Empty(Run([.. Baseline(), Rate(16, 0m), Rate(16, 0.0002m, 5), Stretch(16)]).Orders);
        Assert.Empty(Run([.. Baseline(), Rate(24, 0.0002m) with { CreatedTime = Rate(16, 0m).CreatedTime }, Stretch(16)]).Orders);
        Assert.Empty(Run([.. Baseline(), Rate(17, 0.0002m), Stretch(17)]).Orders);
        Assert.Empty(Run([.. Baseline().OfType<Bar>().Cast<IData>(), Stretch(16)]).Orders);
    }

    [Fact]
    public void PersistentCrowdingKeepsThePositionThroughTheFirstSettlement()
    {
        var first = Rate(24, 0.0004m);
        var second = Rate(32, 0m);
        BacktestResult result = Run([.. Setup(), Fill(17), first, second]);
        Assert.Equal(first.EventTime, Assert.Single(result.Funding).Timestamp);
        Assert.Equal(second.EventTime, Assert.Single(result.Positions).TsClosed);
        Assert.Equal("funding-normalized", result.Positions[0].ExitReason);
        Assert.Equal(2, result.Fills.Count);
    }

    [Fact]
    public void UntouchedRetestExpiresAfterOneBarAndDoesNotRearmWithinTheSlot()
    {
        Bar untouched = Candle(17, 10_100m, 10_110m, 10_090m, 10_100m);
        BacktestResult result = Run([.. Setup(), untouched, Stretch(18), Fill(19)]);
        Assert.Empty(result.Fills);
        Assert.Equal(3, result.Orders.Count);
        Assert.All(result.Orders, order =>
        {
            Assert.Equal(OrderStatus.Canceled, order.Status);
            Assert.Equal(untouched.EventTime, order.TsLast);
        });
    }
}
