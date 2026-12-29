using System.Collections;
using System.Reflection;
using Bytex.Core.Engines;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;
using Bytex.Core.Timing;

namespace Bytex.Core.Tests.Timing;

public class ScheduleBoundaryTests
{
    [Fact]
    public void Full_Gregorian_cycle_survives_intermediate_nanosecond_overflow()
    {
        var first = UnixNanos.Parse("1700-01-01T00:00:00Z");
        var last = UnixNanos.Parse("2100-01-01T00:00:00Z");
        var cycle = TimeSpan.FromDays(146097);
        Assert.Equal(cycle, last - first);
        Assert.Equal(-cycle, first - last);
        Assert.Equal(last, first + cycle);
        Assert.Equal(first, last - cycle);
        Assert.Throws<OverflowException>(() => last.Add(cycle));
    }

    [Fact]
    public void Earliest_tick_includes_its_subtick_before_the_range_check()
    {
        const string earliest = "1677-09-21T00:12:43.145224192Z";
        Assert.Equal(earliest, new UnixNanos(long.MinValue).ToString());
        Assert.Equal(long.MinValue, UnixNanos.Parse(earliest).Value);
        Assert.False(UnixNanos.TryParse("1677-09-21T00:12:43.145224191Z", out _));
        for (long i = 0; i < 201; i++)
        {
            foreach (long value in new[] { long.MinValue + i, -i, long.MaxValue - i })
            {
                Assert.Equal(value, UnixNanos.Parse(new UnixNanos(value).ToString()).Value);
            }
        }
    }

    [Fact]
    public void Out_of_range_day_intervals_cannot_wrap_to_a_shorter_period()
    {
        static long Days(int n) => new SamplingRule(n, SamplingMethod.Day, PriceType.Last).IntervalNanos;
        Assert.Equal(106751L * UnixNanos.NanosPerDay, Days(106751));
        Assert.Throws<OverflowException>(() => Days(106752));
        Assert.Throws<OverflowException>(() => Days(213504));
    }

    [Fact]
    public void Resume_counts_every_boundary_including_now_and_refuses_an_impossible_next_time()
    {
        var now = UnixNanos.Parse("2100-01-01T00:00:00Z");
        TimerSchedule phase = new(UnixNanos.Parse("1700-01-01T00:00:00Z").Value, UnixNanos.NanosPerDay);
        Assert.Equal((now + TimeSpan.FromDays(1), 146098L), TimerResumption.NextFrom(phase, now));
        Assert.Throws<OverflowException>(() => TimerResumption.NextFrom(new(long.MaxValue - 50, 100), UnixNanos.MaxValue));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Invalid_interval_does_not_replace_an_alarm(bool immediately)
    {
        using LiveClock live = new();
        foreach (var clock in new IClock[] { new TestClock(), live })
        {
            var when = clock.Timestamp + TimeSpan.FromMinutes(10);
            clock.SetTimeAlert("alarm", when);
            Assert.Throws<OverflowException>(() => clock.SetTimer("alarm", TimeSpan.MaxValue, fireImmediately: immediately));
            Assert.Equal(when, clock.NextTime("alarm"));
        }
    }

    [Fact]
    public void Replacement_past_stop_clears_the_old_slot_including_on_resume()
    {
        using LiveClock live = new();
        TestClock test = new();
        var period = TimeSpan.FromMinutes(2);
        foreach (var clock in new IClock[] { test, live })
        {
            var at = clock.Timestamp + period;
            clock.SetTimeAlert("t", at);
            clock.SetTimer("t", period, at, at);
            Assert.Null(clock.NextTime("t"));
            clock.SetTimer("t", period, at, at.AddNanos(-1), fireImmediately: true);
            Assert.DoesNotContain("t", clock.TimerNames);
            clock.SetTimer("t", period, at, at, fireImmediately: true);
            Assert.Equal(at, clock.NextTime("t"));
        }
        live.Resume(new Dictionary<string, TimerSchedule> { ["t"] = new((live.Timestamp + period).Value, 2 * UnixNanos.NanosPerMinute) });
        live.SetTimer("t", period, stop: live.Timestamp);
        Assert.Null(live.NextTime("t"));
    }

    [Fact]
    public void Short_window_never_fires_beyond_an_inclusive_stop()
    {
        TestClock clock = new();
        clock.SetTimer("t", TimeSpan.FromSeconds(10), stop: UnixNanos.FromSeconds(5));
        Assert.Empty(clock.AdvanceTime(UnixNanos.FromSeconds(100)));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(50L)]
    public void Final_representable_firing_expires_without_computing_an_impossible_time(long offset)
    {
        var due = UnixNanos.MaxValue.AddNanos(-offset);
        TestClock clock = new(due.AddNanos(-100));
        clock.SetTimer("t", TimeSpan.FromTicks(1), stop: due);
        Assert.Equal(due, Assert.Single(clock.AdvanceTime(due)).Event.EventTime);
        Assert.Empty(clock.TimerNames);
    }

    [Fact]
    public void A_time_bar_closes_at_the_last_whole_second()
    {
        var close = UnixNanos.MaxValue.FloorTo(UnixNanos.NanosPerSecond);
        TestClock clock = new(close - TimeSpan.FromSeconds(1));
        List<Bar> bars = [];
        TimeBarAggregator builder = new(TestInstruments.BtcUsdt(),
            new(TestIds.BtcUsdt, new SamplingRule(1, SamplingMethod.Second, PriceType.Last), CandleOrigin.Computed),
            bars.Add, clock);
        builder.HandleTradeTick(new TradeTick(TestIds.BtcUsdt, Price.Parse("100"), Quantity.Parse("1"),
            AggressorSide.Buyer, new TradeId("last"), clock.Timestamp, clock.Timestamp));
        clock.AdvanceAndRun(close);
        Assert.Equal(close, Assert.Single(bars).EventTime);
        Assert.Empty(clock.TimerNames);
    }

    [Fact]
    public void Far_future_alerts_and_repeats_keep_a_pending_wait()
    {
        using LiveClock clock = new();
        clock.SetTimeAlert("alert", clock.Timestamp + TimeSpan.FromDays(60));
        clock.SetTimer("repeat", TimeSpan.FromDays(91));
        // A dead wait still leaves a registered name. Observe the actual wait task at
        // its first suspension without waiting three months or relying on finalization.
        var timers = (IDictionary)typeof(LiveClock).GetField("_timers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(clock)!;
        foreach (object timer in timers.Values)
        {
            var previous = SynchronizationContext.Current;
            try
            {
                SynchronizationContext.SetSynchronizationContext(new InlineContext());
                var run = timer.GetType().GetMethod("RunAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var wait = (Task)run.Invoke(timer, null)!;
                Assert.False(wait.IsCompleted, wait.Exception?.ToString());
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }
        Assert.Equal(2, clock.TimerCount);
    }

    private sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    [Fact]
    public void Negative_zero_is_a_valid_zero_quantity_but_a_negative_size_is_not()
    {
        var zero = new decimal(0, 0, 0, true, 3);
        Assert.Equal(Quantity.Zero(3), new Quantity(zero, 3));
        Assert.True(Quantity.TryParse("-0.000", out var parsed));
        Assert.Equal("0.000", parsed.ToString());
        Assert.Equal(Quantity.Zero(3), TestInstruments.BtcUsdt().MakeQuantity(-0.0004m, roundDown: false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Quantity(-0.0004m, 3));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Volume_and_value_aggregators_reject_nonpositive_steps_before_any_update(int step)
    {
        CandleSeries Series(SamplingMethod method) => new(TestIds.BtcUsdt, new(step, method, PriceType.Last));
        var symbol = TestInstruments.BtcUsdt();
        Assert.Throws<ArgumentException>(() => new VolumeBarAggregator(symbol, Series(SamplingMethod.Volume), _ => { }, new TestClock()));
        Assert.Throws<ArgumentException>(() => new ValueBarAggregator(symbol, Series(SamplingMethod.Value), _ => { }, new TestClock()));
    }
}
