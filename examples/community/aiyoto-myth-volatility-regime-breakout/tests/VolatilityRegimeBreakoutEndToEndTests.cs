using Bytex.Backtest;
using Bytex.Community.VolatilityRegimeBreakout.Prep;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Community.VolatilityRegimeBreakout.Tests;

public sealed class VolatilityRegimeBreakoutEndToEndTests
{
    private static (BacktestResult Result, VolatilityRegimeBreakoutStrategy Strategy) RunOnBars(
        Instrument instrument,
        CandleSeries series,
        IReadOnlyList<Bar> bars)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "determinism-check" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Id.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());

        VolatilityRegimeBreakoutStrategy strategy = new(new VolatilityRegimeBreakoutConfig
        {
            StrategyId = new StrategyId("VolRegimeBreakout-Test"),
            MarketKey = instrument.Id,
            CandleSeries = series,
        });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Multi_regime_backtest_is_deterministic_trades_and_observes_jump_shocks()
    {
        Instrument instrument = Program.CreateBtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        IReadOnlyList<Bar> bars = Program.GenerateMultiRegimeBars(instrument, series, count: 1_440, seed: Program.DefaultSeed);

        (BacktestResult first, VolatilityRegimeBreakoutStrategy strat1) = RunOnBars(instrument, series, bars);
        (BacktestResult second, VolatilityRegimeBreakoutStrategy strat2) = RunOnBars(instrument, series, bars);

        Assert.Empty(first.FaultedStrategies);
        Assert.Equal(first.Iterations, second.Iterations);
        Assert.Equal(first.TotalOrders, second.TotalOrders);
        Assert.Equal(first.TotalPositions, second.TotalPositions);
        Assert.Equal(first.Fills, second.Fills);
        Assert.Equal(first.Accounts, second.Accounts);
        Assert.True(first.TotalOrders > 0, "strategy should execute trades in orderly trend regimes");
        Assert.True(strat1.JumpShockBarsObserved > 0, "multi-regime series should exercise the JumpShock detector");
        Assert.Equal(strat1.JumpShockBarsObserved, strat2.JumpShockBarsObserved);
        Assert.Equal(strat1.EntriesSubmitted, strat2.EntriesSubmitted);
    }

    [Fact]
    public void Pure_jump_shock_series_blocks_all_new_entries()
    {
        Instrument instrument = Program.CreateBtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        List<Bar> bars = [];
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = series.Spec.IntervalNanos;

        // Every bar is an upward gap with almost zero intraday range -> JumpShare ~ 1.0 >> 0.65.
        decimal price = 50_000m;
        for (int i = 0; i < 160; i++)
        {
            decimal gap = i % 2 == 0 ? 1.035m : 0.985m;
            decimal open = price * gap;
            decimal close = open * 1.0005m;
            decimal high = close * 1.0002m;
            decimal low = open * 0.9998m;
            ts = ts.AddNanos(interval);
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close), instrument.MakeQuantity(20m), ts, ts));
            price = close;
        }

        (BacktestResult result, VolatilityRegimeBreakoutStrategy strategy) = RunOnBars(instrument, series, bars);

        Assert.Equal(0, result.TotalOrders);
        Assert.Equal(0, strategy.EntriesSubmitted);
        Assert.True(strategy.JumpShockBarsObserved > 50);
    }
}
