using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;
using Xunit;

namespace DriftCheck.Tests;

public sealed class ReplayTests
{
    private static readonly Instrument _btc = TestData.BtcUsdt();
    private static readonly CandleSeries _series = new(_btc.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

    private static BacktestResult Replay(IEnumerable<decimal> prices, int gapAt = -1, decimal cap = 0.25m, decimal cash = 10000m, decimal volume = 1m, int revisionAt = -1, bool repeat = false)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(_btc);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(cash, Currencies.USDT)],
        });
        engine.AddStrategy(new DriftStrategy(new DriftConfig
        {
            StrategyId = new StrategyId("DriftCheck-001"),
            CandleSeries = _series,
            ConcentrationCap = cap,
        }));

        List<IData> bars = [];
        UnixNanos time = UnixNanos.FromDateTimeOffset(DateTimeOffset.UnixEpoch);
        foreach (decimal p in prices)
        {
            time = time.AddNanos(UnixNanos.NanosPerMinute * (bars.Count == gapAt ? 2 : 1));
            Price price = _btc.MakePrice(p);
            bars.Add(new Bar(_series, price, price, price, price, _btc.MakeQuantity(volume), time, time, bars.Count == revisionAt));
        }

        engine.AddData(bars);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        if (repeat)
        {
            engine.Reset();
            engine.Run();
            BacktestResult second = engine.GetResult();
            Assert.Empty(second.FaultedStrategies);
            Assert.Equal(result.Fills.Select(f => (f.Side, f.EventTime, f.LastQty, f.LastPx)),
                second.Fills.Select(f => (f.Side, f.EventTime, f.LastQty, f.LastPx)));
        }

        return result;
    }

    private static IEnumerable<decimal> Ramp(int n) => Enumerable.Range(0, n).Select(i => 100m + i * 0.1m);

    [Fact]
    public void TimeExitAndCooldownUseFillEvents()
    {
        BacktestResult result = Replay(Ramp(80));
        Assert.Equal([OrderSide.Buy, OrderSide.Sell, OrderSide.Buy, OrderSide.Sell], result.Fills.Select(x => x.Side).ToArray());
        Assert.All(result.Fills, f => Assert.Equal(0.01m, f.LastQty.Value));
        Assert.Equal(36 * UnixNanos.NanosPerMinute, result.Fills[1].EventTime.Value - result.Fills[0].EventTime.Value);
        Assert.Equal(7 * UnixNanos.NanosPerMinute, result.Fills[2].EventTime.Value - result.Fills[1].EventTime.Value);
        Assert.Equal(0, result.Trades.OpenPositions);
    }

    [Fact]
    public void AGapDuringWarmupRequiresFreshBars() => Assert.Empty(Replay(Ramp(35), gapAt: 15).Orders);

    [Fact]
    public void MissingBarsWhileLongTriggerAnExit()
    {
        BacktestResult run = Replay(Ramp(35), gapAt: 28);
        Assert.Equal(2, run.Fills.Count);
        Assert.Equal(30 * UnixNanos.NanosPerMinute, run.Fills[1].EventTime.Value);
    }

    [Fact]
    public void SpikeFilterChangesActualOrders()
    {
        decimal[] prices = [.. Enumerable.Range(0, 24).Select(i => 100m + i * 0.01m), 102.40m, 102.41m];
        Assert.Empty(Replay(prices).Fills);
        Assert.Equal(2, Replay(prices, cap: 1m).Fills.Count);
    }

    [Fact]
    public void InvalidCapIsRejected() => Assert.Throws<ArgumentOutOfRangeException>(() => Replay(Ramp(30), cap: 0m));

    [Fact]
    public void RevisionCannotCountAsAnExtraMinute() =>
        Assert.Empty(Replay(Ramp(25), revisionAt: 24).Orders);

    [Fact]
    public void GapAndZeroRequireAnotherFullWindow() =>
        Assert.Empty(Replay([.. Ramp(23), 0m, .. Ramp(24)]).Orders);

    [Fact]
    public void LowBalanceDoesNotCauseOneRejectedOrderPerBar()
    {
        BacktestResult result = Replay(Ramp(35), cash: 0.1m);
        Assert.Empty(result.Fills);
        Assert.Equal(2, result.Orders.Count);
        Assert.All(result.Orders, order => Assert.True(order.Status is OrderStatus.Rejected or OrderStatus.Denied));
    }

    [Fact]
    public void SmallVolumeNeverBuildsAnOversizedPosition()
    {
        BacktestResult run = Replay(Ramp(80), volume: 0.04m);
        Assert.NotEmpty(run.Fills);
        Assert.Contains(run.Fills, f => f.LastQty.Value < 0.01m);
        decimal held = 0m;
        foreach (FillReportRow fill in run.Fills)
        {
            held += fill.Side == OrderSide.Buy ? fill.LastQty.Value : -fill.LastQty.Value;
            Assert.InRange(held, 0m, 0.01m);
        }

        Assert.Equal(0m, held);
    }

    [Fact]
    public void LaterPricesCannotChangeTheFirstEntry()
    {
        FillReportRow rising = Replay(Ramp(40)).Fills.First();
        BacktestResult crash = Replay([.. Ramp(30), 90m, 89m]);
        Assert.Equal(rising.EventTime, crash.Fills[0].EventTime);
        Assert.Equal(rising.LastPx, crash.Fills[0].LastPx);
        Assert.Equal(31 * UnixNanos.NanosPerMinute, crash.Fills[1].EventTime.Value);
    }

    [Fact]
    public void ResetReproducesTheOrderSequence() => Assert.NotEmpty(Replay(Ramp(80), repeat: true).Fills);

    [Fact]
    public void WrongMarketIsRejectedBeforeSubscription()
    {
        DriftConfig config = new() { CandleSeries = CandleSeries.Parse("bx-candle:v2/SIM/ETHUSDT/minute/1/last/provider") };
        Assert.Throws<ArgumentException>(() => new DriftStrategy(config));
    }
}
