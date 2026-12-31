using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Renxlice.VpinKellyGuard;

namespace VpinKellyGuard.Tests;

public sealed class StrategyIntegrationTests
{
    [Fact]
    public void Vpin_entry_gate_blocks_toxic_cascade_entries_compared_to_ungated_control()
    {
        Instrument instrument = TestInstruments.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));
        List<Bar> bars = BuildCalmThenToxicSelloffBars(instrument, series);

        VpinKellyGuardStrategy gated = RunWithBars(instrument, series, bars, enableVpinGate: true, enableVpinEmergencyExit: true);
        VpinKellyGuardStrategy ungated = RunWithBars(instrument, series, bars, enableVpinGate: false, enableVpinEmergencyExit: false);

        Assert.True(gated.EntrySignalsDetected > 0, "Scenario must generate mean-reversion entry signals.");
        Assert.True(gated.VpinBlockedEntries > 0, "VPIN entry gate must block entries during high-toxicity waterfall.");
        Assert.Equal(0L, ungated.VpinBlockedEntries);
    }

    [Fact]
    public void Vpin_cancels_resting_passive_bid_when_toxic_flow_arrives_before_fill()
    {
        Instrument instrument = TestInstruments.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));
        List<Bar> bars = BuildRestingBidThenToxicSpikeBars(instrument, series);

        VpinKellyGuardStrategy strategy = RunWithBars(
            instrument,
            series,
            bars,
            enableVpinGate: true,
            enableVpinEmergencyExit: true,
            usePassiveLimit: true,
            passiveBidAtrOffset: 1.5m);

        Assert.True(strategy.VpinCanceledRestingBids > 0, "VPIN guard must pull a resting passive bid when toxic flow arrives.");
    }

    [Fact]
    public void Vpin_emergency_exit_flattens_open_long_during_adverse_toxic_flow_spike()
    {
        Instrument instrument = TestInstruments.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));
        List<Bar> bars = BuildEntryThenToxicDumpBars(instrument, series);

        VpinKellyGuardStrategy strategy = RunWithBars(
            instrument,
            series,
            bars,
            enableVpinGate: true,
            enableVpinEmergencyExit: true,
            usePassiveLimit: false,
            stopAtrMultiple: 25m);

        Assert.True(strategy.VpinEmergencyExits > 0, "VPIN emergency exit must flatten an open long when adverse toxic flow spikes.");
    }

    private static VpinKellyGuardStrategy RunWithBars(
        Instrument instrument,
        CandleSeries series,
        IReadOnlyList<Bar> bars,
        bool enableVpinGate,
        bool enableVpinEmergencyExit,
        bool usePassiveLimit = true,
        decimal passiveBidAtrOffset = 0.25m,
        decimal stopAtrMultiple = 3.0m)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestInstruments.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            FillModel = new FillModel(seed: 7),
        });
        engine.AddData(bars.Cast<IData>());

        VpinKellyGuardStrategy strategy = new(new VpinKellyConfig
        {
            StrategyId = new StrategyId("VpinKelly-Int"),
            MarketKey = instrument.Id,
            CandleSeries = series,
            MeanPeriod = 15,
            AtrPeriod = 10,
            TrendEmaPeriod = 30,
            EntryZScore = 1.5m,
            TrendTolerancePercent = 0.15m,
            UsePassiveLimitExecution = usePassiveLimit,
            PassiveBidAtrOffset = passiveBidAtrOffset,
            EntryOrderTtlBars = 6,
            VpinBucketVolume = 100m,
            VpinWindowBuckets = 8,
            VpinRecentBuckets = 3,
            VpinBvcSteepness = 4.0m,
            VpinEntryCeiling = 0.40m,
            VpinPanicThreshold = 0.50m,
            VpinAdverseFlowMin = 0.20m,
            RoundTripCostBps = 20m,
            MinEdgeToCostRatio = 1.0m,
            StopAtrMultiple = stopAtrMultiple,
            EnableVpinGate = enableVpinGate,
            EnableVpinEmergencyExit = enableVpinEmergencyExit,
        });

        engine.AddStrategy(strategy);
        engine.Run();
        return strategy;
    }

    private static List<Bar> BuildCalmThenToxicSelloffBars(Instrument instrument, CandleSeries series)
    {
        List<Bar> bars = [];
        long startNs = new DateTimeOffset(2025, 2, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() * 1_000_000L;
        long stepNs = 15L * 60L * 1_000_000_000L;

        decimal price = 60_000m;
        for (int i = 0; i < 45; i++)
        {
            decimal open = price;
            decimal close = i % 2 == 0 ? price + 40m : price - 35m;
            decimal high = Math.Max(open, close) + 60m;
            decimal low = Math.Min(open, close) - 60m;
            UnixNanos ts = new(startNs + (i * stepNs));
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close), instrument.MakeQuantity(50m), ts, ts));
            price = close;
        }

        for (int i = 45; i < 65; i++)
        {
            decimal open = price;
            decimal close = price - 180m;
            UnixNanos ts = new(startNs + (i * stepNs));
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(open), instrument.MakePrice(close), instrument.MakePrice(close), instrument.MakeQuantity(220m), ts, ts));
            price = close;
        }

        return bars;
    }

    private static List<Bar> BuildRestingBidThenToxicSpikeBars(Instrument instrument, CandleSeries series)
    {
        List<Bar> bars = [];
        long startNs = new DateTimeOffset(2025, 2, 15, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() * 1_000_000L;
        long stepNs = 15L * 60L * 1_000_000_000L;

        decimal price = 60_000m;
        for (int i = 0; i < 45; i++)
        {
            decimal open = price;
            decimal close = i % 2 == 0 ? price + 20m : price - 18m;
            decimal high = Math.Max(open, close) + 120m;
            decimal low = Math.Min(open, close) - 120m;
            UnixNanos ts = new(startNs + (i * stepNs));
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close), instrument.MakeQuantity(45m), ts, ts));
            price = close;
        }

        // Pullback bar triggers resting passive Limit Buy well below close (1.5 * ATR below close).
        {
            decimal open = price;
            decimal close = price - 450m;
            UnixNanos ts = new(startNs + (45L * stepNs));
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(open + 100m), instrument.MakePrice(close - 50m), instrument.MakePrice(close), instrument.MakeQuantity(15m), ts, ts));
            price = close;
        }

        // Next bars surge upward with massive one-sided toxic volume -> bid does NOT fill, VPIN spikes > 0.40 -> resting bid is pulled!
        for (int i = 46; i < 52; i++)
        {
            decimal open = price + 20m;
            decimal close = open + 220m;
            UnixNanos ts = new(startNs + (i * stepNs));
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(close), instrument.MakePrice(open), instrument.MakePrice(close), instrument.MakeQuantity(350m), ts, ts));
            price = close;
        }

        return bars;
    }

    private static List<Bar> BuildEntryThenToxicDumpBars(Instrument instrument, CandleSeries series)
    {
        List<Bar> bars = [];
        long startNs = new DateTimeOffset(2025, 3, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() * 1_000_000L;
        long stepNs = 15L * 60L * 1_000_000_000L;

        decimal price = 60_000m;
        for (int i = 0; i < 45; i++)
        {
            decimal open = price;
            decimal close = i % 2 == 0 ? price + 20m : price - 18m;
            decimal high = Math.Max(open, close) + 120m;
            decimal low = Math.Min(open, close) - 120m;
            UnixNanos ts = new(startNs + (i * stepNs));
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close), instrument.MakeQuantity(45m), ts, ts));
            price = close;
        }

        {
            decimal open = price;
            decimal close = price - 450m;
            UnixNanos ts = new(startNs + (45L * stepNs));
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(open + 300m), instrument.MakePrice(close - 300m), instrument.MakePrice(close), instrument.MakeQuantity(15m), ts, ts));
            price = close;
        }

        for (int i = 46; i < 62; i++)
        {
            decimal open = price;
            decimal close = price - 120m;
            UnixNanos ts = new(startNs + (i * stepNs));
            bars.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(open), instrument.MakePrice(close), instrument.MakePrice(close), instrument.MakeQuantity(250m), ts, ts));
            price = close;
        }

        return bars;
    }
}
