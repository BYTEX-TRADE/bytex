using System.Text;
using Bytex.Backtest;
using Bytex.Community.FundingReversion.Prep;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;
using static Bytex.Community.FundingReversion.Tests.Scenario;

namespace Bytex.Community.FundingReversion.Tests;

public sealed class ExecutionTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void RestingExitsWorkIntrabarAndCancelTheirSibling(bool isLong, bool stop)
    {
        decimal entry = isLong ? 9_886m : 10_114m;
        int direction = isLong ? 1 : -1;
        decimal exit = stop ? entry - direction * 140m : 10_000m - direction * 20m;
        Bar cross = Candle(18, entry, Math.Max(exit, entry) + 1m, Math.Min(exit, entry) - 1m, entry);
        BacktestResult result = Run([.. Setup(isLong), Fill(17, isLong), cross]);
        var position = Assert.Single(result.Positions);
        Assert.Equal(exit, position.AvgPxClose);
        Assert.Equal(stop ? "atr-stop" : "ema", position.ExitReason);
        Assert.Equal(cross.EventTime, position.TsClosed);
        Assert.Equal(2, result.Fills.Count);
        OrderReportRow sibling = Assert.Single(result.Orders, o => o.Status == OrderStatus.Canceled);
        Assert.Equal(stop ? OrderType.Limit : OrderType.StopMarket, sibling.Type);
    }

    [Fact]
    public void StopDoesNotAssumeAFillAtTheTriggerAcrossAGap()
    {
        Bar gap = Candle(18, 10_300m, 10_330m, 10_280m, 10_305m);
        BacktestResult result = Run([.. Setup(), Fill(17), gap]);
        Assert.Equal(10_254m, Assert.Single(result.Orders, o => o.Type == OrderType.StopMarket).TriggerPrice!.Value.Value);
        Assert.Equal(gap.Open.Value, Assert.Single(result.Positions).AvgPxClose);
    }

    [Fact]
    public void PartialEntryCancelsTheRemainderAndProtectsOnlyWhatFilled()
    {
        // 1% of 5 BTC is available on the entry bar, less than the requested 0.197.
        BacktestResult result = Run([.. Setup(), Fill(17, volume: 5m), Candle(18, 10_114m, 10_300m, 10_110m, 10_150m)]);
        Assert.Equal(0.05m, Assert.Single(result.Positions).PeakQuantity.Value);
        Assert.Equal(2, result.Fills.Count);
        Assert.All(result.Fills, f => Assert.Equal(0.05m, f.LastQty.Value));
        Assert.Equal(0.05m, Assert.Single(result.Orders, o => o.Type == OrderType.StopMarket).Quantity.Value);
        Assert.Equal("atr-stop", result.Positions[0].ExitReason);
    }

    [Fact]
    public void StopOnlyRatchetsAfterTheCloseAndSurvivesAPullback()
    {
        var config = Settings with { BreakevenAtr = 0.5m, TrailAtr = 0.5m };
        Bar reversal = Candle(21, 10_065m, 10_085m, 10_055m, 10_085m);
        BacktestResult result = Run([
            .. Setup(), Fill(17),
            Candle(18, 10_114m, 10_117m, 10_064m, 10_070m), // 10070 + 35 -> 10105
            Candle(19, 10_070m, 10_088m, 10_038m, 10_045m), // 10045 + 35 -> 10080
            Candle(20, 10_045m, 10_075m, 10_035m, 10_065m), // 10100 would loosen it
            reversal,
        ], config);
        PositionReportRow position = Assert.Single(result.Positions);
        Assert.Equal("atr-stop", position.ExitReason);
        Assert.Equal(10_080m, position.AvgPxClose);
        Assert.Equal(reversal.EventTime, position.TsClosed);
        Assert.True(position.RealizedPnl.Amount > 0m);
    }

    [Fact]
    public void TimeStopRunsFromFillAndFundingGapsFlattenAnOpenTrade()
    {
        List<IData> data = [.. Setup(), Fill(17)];
        for (int hour = 18; hour <= 24; hour++)
        {
            data.Add(Candle(hour, 10_114m, 10_115m, 10_113m, 10_114m));
        }

        var timed = Assert.Single(Run(data, Settings with { MaxHoldHours = 2 }).Positions);
        Assert.Equal("time", timed.ExitReason);
        Assert.Equal(Candle(19).EventTime, timed.TsClosed);
        var stale = Assert.Single(Run(data).Positions);
        Assert.Equal("stale-funding", stale.ExitReason);
        Assert.Equal(Candle(24).EventTime, stale.TsClosed);
    }

    [Fact]
    public void ExternalStopCancellationFlattensAtTheNextClose()
    {
        using BacktestEngine engine = Engine([.. Setup(), Fill(17)]);
        engine.Run(streaming: true);
        var stop = Assert.Single(engine.Cache.OrdersOpen(), o => o.Type == OrderType.StopMarket);
        engine.TradingRuntime.MessageBus.Send(Endpoints.OrderPolicyExecute,
            new CancelOrder(stop.ModuleHostId, stop.StrategyId, stop.MarketKey, stop.ClientOrderId,
                stop.VenueOrderId, null, Guid.Empty, engine.Clock.Timestamp));
        Assert.Equal(OrderStatus.Canceled, stop.Status);
        engine.AddData([Candle(18, 10_114m, 10_125m, 10_110m, 10_119m)]);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        Assert.Equal("missing-stop", Assert.Single(result.Positions).ExitReason);
        Assert.Empty(engine.Cache.OrdersOpen());
    }

    [Theory]
    [InlineData(AccountType.Cash)]
    [InlineData(AccountType.Margin)]
    public void SpotOrMissingSettlementBalanceCannotFundAnEntry(AccountType accountType)
    {
        using var engine = new BacktestEngine();
        bool cash = accountType == AccountType.Cash;
        // A symbol alone cannot establish that the stored instrument actually pays funding.
        engine.AddInstrument(cash ? new CurrencyPair(new InstrumentSpec
        {
            Id = Settings.MarketKey,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC,
            QuoteCurrency = Currencies.USDT,
            PricePrecision = 1,
            PriceIncrement = new Price(0.1m, 1),
            SizePrecision = 3,
            SizeIncrement = new Quantity(0.001m, 3),
        }) : Binance2025.Contract);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Settings.MarketKey.Venue,
            AccountType = accountType,
            StartingBalances = [new Money(10_000m, cash ? Currencies.USDT : Currencies.USD)],
        });
        engine.AddStrategy(new FundingReversion(Settings));
        engine.AddData([.. Setup(), Fill(17)]);
        engine.Run();
        Assert.Empty(engine.GetResult().FaultedStrategies);
        Assert.Empty(engine.Cache.Orders());
    }

    [Fact]
    public void ShutdownClearsPendingOrdersAndFlattensAnOpenPosition()
    {
        BacktestResult waiting = Run(Setup());
        Assert.All(waiting.Orders, order => Assert.Equal(OrderStatus.Canceled, order.Status));
        BacktestResult holding = Run([.. Setup(), Fill(17)]);
        Assert.Equal("shutdown", Assert.Single(holding.Positions).ExitReason);
        Assert.Equal(2, holding.Fills.Count);
    }

    [Fact]
    public void CooldownStartsAtTheLossAndEndsAtTheConfiguredHour()
    {
        List<IData> data = [.. Setup(), Fill(17), Candle(18, 10_114m, 10_270m, 10_110m, 10_260m), Candle(19)];
        AddSecondShock(data);
        var config = Settings with { MaxAdx = 100m, StretchAtr = 0.3m, RsiExtreme = 55m };
        BacktestResult blocked = Run(data, config with { CooldownHours = 7 });
        Assert.True(Assert.Single(blocked.Positions).RealizedPnl.Amount < 0m);
        BacktestResult allowed = Run(data, config with { CooldownHours = 6 });
        Assert.Equal(2, allowed.Positions.Count);
        Assert.Equal(Stretch(24).EventTime, Assert.Single(allowed.Orders,
            o => o.SizingReferencePrice.HasValue && o.CreatedTime > Candle(18).EventTime).CreatedTime);
    }

    [Fact]
    public void PeakEquityBreakerLatchesEvenWhenEquityIsAboveStartingCash()
    {
        List<IData> data = [
            .. Setup(), Fill(17),
            Candle(18, 10_114m, 10_115m, 10_030m, 10_040m),
            Candle(19, 10_040m, 10_105m, 10_035m, 10_100m),
        ];
        AddSecondShock(data);
        var config = Settings with
        {
            MaxDrawdown = 0.001m,
            BreakevenAtr = 3m,
            MaxAdx = 100m,
            StretchAtr = 0.3m,
            CooldownHours = 0,
        };
        // The 60-point pullback costs 0.197 * 60 = 11.82 USDT from a profitable peak.
        BacktestResult result = Run(data, config);
        PositionReportRow closed = Assert.Single(result.Positions);
        Assert.Equal("drawdown", closed.ExitReason);
        Assert.Equal(Candle(19).EventTime, closed.TsClosed);
        Assert.True(Assert.Single(result.Currencies).EndingBalance > 10_000m);
        Assert.Equal(2, Run(data, config with { MaxDrawdown = 0.05m }).Positions.Count);
    }

    private static void AddSecondShock(List<IData> data)
    {
        for (int hour = 20; hour < 24; hour++)
        {
            data.Add(Candle(hour));
        }

        data.Add(Rate(24, 0.0008m));
        data.Add(Stretch(24));
        data.Add(Candle(25, 10_100m, 10_150m, 10_090m, 10_120m));
    }

    [Fact]
    public void ResetReplaysTheSameOrdersFundingAccountsAndEquityIncludingIds()
    {
        using BacktestEngine engine = Engine([.. Setup(), Fill(17), Rate(24, 0.00003m)]);
        byte[] Replay()
        {
            engine.Run();
            BacktestResult result = engine.GetResult();
            Assert.Empty(result.FaultedStrategies);
            Assert.Single(result.Funding);
            Assert.Equal(2, result.Fills.Count);
            return ReportComparison.ReplayBytes(Encoding.UTF8.GetBytes(ReportWriter.ToJson(result)));
        }

        byte[] expected = Replay();
        engine.Reset();
        Assert.Empty(engine.Cache.Orders());
        Assert.Equal(expected, Replay());
        engine.Reset();
        Assert.Equal(expected, Replay());
    }
}
