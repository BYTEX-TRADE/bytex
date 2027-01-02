using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Xunit;

namespace Community.SellPressureExhaustion.Tests;

public sealed class SellPressureTests
{
    // A 99.00 close caps the order at 99.49. 10.05126 BTC costs 999.9998574;
    // the next 0.00001 BTC step would exceed the 1,000 USDT notional budget.
    private const decimal FullSize = 10.05126m;
    private static readonly MarketKey Market = new(new Symbol("BTCUSDT"), new Venue("SIM"));
    private static readonly CandleSeries Series = new(Market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    [Fact]
    public void Floor_breach_exits_at_the_next_open_and_never_on_the_signal_bar()
    {
        // B's low is 98.20. At hour 13 the low breaks it but the close equals it.
        // The hour 14 close of 98.10 confirms the breach; the exit must use hour 15's 97.50 open.
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 98.20m),
            Candle(14, 98.70m, 98.10m), Candle(15, 97.50m, 99m)]);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 15, 97.50m, FullSize));
        Assert.Equal("floor-breach", Assert.Single(result.Positions).ExitReason);
        Assert.Equal(0, result.Trades.OpenPositions);
    }

    [Fact]
    public void Skip_attenuation_keeps_the_floor_exit_rule()
    {
        // The second block's two red bodies exceed half the first block's pressure, so only the ablation enters.
        Bar[] setup = Setup();
        setup[6] = Candle(7, 98.5m, 97.9m, 10m);
        setup[7] = Candle(8, 97.9m, 97.3m, 10m);
        Assert.Empty(Run(setup).Orders);
        BacktestResult result = Run([.. setup, Candle(13, 98.80m, 98.6m),
            Candle(14, 98.70m, 97.1m), Candle(15, 97.00m, 99m)], skipAttenuation: true);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 15, 97.00m, FullSize));
        Assert.Equal("floor-breach", Assert.Single(result.Positions).ExitReason);
    }

    [Fact]
    public void Floor_breach_takes_priority_when_the_time_stop_is_due_on_the_same_bar()
    {
        Bar[] held = Enumerable.Range(14, 10).Select(hour => Candle(hour, 99m, 99m)).ToArray();
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 99m), .. held,
            Candle(24, 99m, 98.10m), Candle(25, 97.50m, 98m)]);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 25, 97.50m, FullSize));
        Assert.Equal("floor-breach", Assert.Single(result.Positions).ExitReason);
    }

    [Fact]
    public void The_entry_bar_counts_as_the_first_held_bar()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 99.5m),
            Candle(14, 99.5m, 100m), Candle(15, 100.50m, 100m)], timeStop: 2);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 15, 100.50m, FullSize));
        Assert.Equal("time-stop", Assert.Single(result.Positions).ExitReason);
    }

    [Fact]
    public void The_time_stop_retries_next_open_after_an_unfilled_time_stop_exit()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 99.5m, 2_000m),
            Candle(14, 99.5m, 100m), Candle(15, 100.50m, 100m, 0m),
            Candle(16, 101.00m, 101.50m, 1_000m)], timeStop: 2, share: 0.1m);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 16, 101m, FullSize));
        Assert.Equal("time-stop", Assert.Single(result.Positions).ExitReason);
        Assert.Equal(3, result.Orders.Count);
        Assert.Collection(result.Orders,
            buy => Assert.Equal(OrderStatus.Filled, buy.Status),
            emptyExit => Assert.Equal(OrderStatus.Expired, emptyExit.Status),
            retryExit => Assert.Equal(OrderStatus.Filled, retryExit.Status));
    }

    [Fact]
    public void The_time_stop_retries_partial_next_open_fills_until_the_remainder_closes()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 99.5m, 2_000m),
            Candle(14, 99.5m, 100m), Candle(15, 100.50m, 100m, 20m),
            Candle(16, 101.00m, 101.50m, 20m), Candle(17, 102.00m, 102.50m, 20m),
            Candle(18, 103.00m, 103.50m, 2_000m)],
            timeStop: 2, share: 0.01m);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 15, 100.50m, 0.20m),
            sell => CheckFill(sell, OrderSide.Sell, 16, 101.00m, 0.20m),
            sell => CheckFill(sell, OrderSide.Sell, 17, 102.00m, 0.20m),
            sell => CheckFill(sell, OrderSide.Sell, 18, 103.00m, 9.45126m));
        var position = Assert.Single(result.Positions);
        Assert.Equal("time-stop", position.ExitReason);
        Assert.Equal(FullSize, position.PeakQuantity.Value);
        Assert.Equal(0m, position.Quantity.Value);
        Assert.Equal(5, result.Orders.Count);
        Assert.Equal(3, result.Orders.Count(order => order.Status == OrderStatus.Expired));
    }

    [Fact]
    public void A_reentered_position_gets_its_own_time_stop_clock()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 99.5m, 2_000m),
            Candle(14, 99.5m, 100m), Candle(15, 100.50m, 100m), .. Setup(16),
            Candle(28, 98.80m, 99.5m, 2_000m), Candle(29, 99.5m, 100m),
            Candle(30, 100.50m, 100.70m)], timeStop: 2);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 15, 100.50m, FullSize),
            buy => CheckFill(buy, OrderSide.Buy, 28, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 30, 100.50m, FullSize));
        Assert.Equal(new[] { "time-stop", "time-stop" }, result.Positions.Select(position => position.ExitReason));
    }

    [Fact]
    public void The_entry_limit_does_not_chase_an_open_above_its_cap()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 100m, 98.8m)]);

        Assert.Empty(result.Fills);
        var order = Assert.Single(result.Orders);
        Assert.Equal(TimeInForce.AtTheOpen, order.TimeInForce);
        Assert.Equal(99.49m, order.Price?.Value);
        Assert.Equal(FullSize, order.Quantity.Value);
        Assert.Equal(OrderStatus.Expired, order.Status);
    }

    [Fact]
    public void Opening_at_the_limit_is_eligible_and_one_bar_means_the_entry_bar()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 99.49m, 99.50m, 20_000m),
            Candle(14, 98.50m, 99m, 20_000m)], timeStop: 1, share: 0.001m);
        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 99.49m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 14, 98.50m, FullSize));
        Assert.Equal("time-stop", Assert.Single(result.Positions).ExitReason);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(300)]
    public void A_partial_buy_expires_without_topping_up_and_only_the_filled_size_is_sold(int volume)
    {
        // 0.030 BTC is even below the 5 USDT entry minimum; closing the full residual is reduce-only.
        decimal filled = volume / 1000m;
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 99m, volume),
            Candle(14, 99m, 99.50m, 20_000m), Candle(15, 100.50m, 100m, 20_000m)],
            timeStop: 2, share: 0.001m);
        Assert.Collection(result.Orders,
            entry => Assert.Equal(OrderStatus.Expired, entry.Status),
            exit => Assert.Equal(OrderStatus.Filled, exit.Status));
        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, filled),
            sell => CheckFill(sell, OrderSide.Sell, 15, 100.50m, filled));
        Assert.Equal(0, result.Trades.OpenPositions);
    }

    [Fact]
    public void A_partial_entry_bar_floor_breach_triggers_an_exit_at_the_next_open()
    {
        // Only 3,000 × 0.001 = 3 BTC can fill. The 98.10 close is below the frozen 98.20 floor.
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 98.10m, 3_000m),
            Candle(14, 97.50m, 98m, 20_000m)], share: 0.001m);

        Assert.Collection(result.Orders,
            entry =>
            {
                Assert.Equal(Time(12), entry.CreatedTime);
                Assert.Equal(FullSize, entry.Quantity.Value);
                Assert.Equal(3m, entry.FilledQuantity.Value);
                Assert.Equal(OrderStatus.Expired, entry.Status);
                Assert.Equal(entry.ClientOrderId, result.Fills[0].ClientOrderId);
            },
            exit =>
            {
                Assert.Equal(Time(13), exit.CreatedTime);
                Assert.Equal(3m, exit.Quantity.Value);
                Assert.Equal(OrderStatus.Filled, exit.Status);
                Assert.Equal(exit.ClientOrderId, result.Fills[1].ClientOrderId);
            });
        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, 3m),
            sell => CheckFill(sell, OrderSide.Sell, 14, 97.50m, 3m));
        var position = Assert.Single(result.Positions);
        Assert.Equal(3m, position.PeakQuantity.Value);
        Assert.Equal("floor-breach", position.ExitReason);
        Assert.Equal(0, result.Trades.OpenPositions);
    }

    [Fact]
    public void The_entry_minimum_uses_rounded_lots_at_the_submitted_limit()
    {
        // At a 99.49 limit, 0.05025 BTC costs 4.9993725 USDT and 0.05026 costs 5.0003674.
        // Checking the latter at the signal close (99.00) would incorrectly reject it at 4.97574.
        Bar[] bars = [.. Setup(), Candle(13, 99.49m, 99.50m)];
        Assert.Empty(Run(bars, budget: 5m).Orders);
        var accepted = Assert.Single(Run(bars, budget: 5.001m).Orders);
        Assert.Equal(0.05026m, accepted.Quantity.Value);
        Assert.Equal(99.49m, accepted.Price?.Value);
        Assert.Equal(OrderStatus.Filled, accepted.Status);
    }

    [Fact]
    public void A_missing_hour_invalidates_an_otherwise_complete_twelve_bar_setup()
    {
        // Twelve observations, but the second six start one hour late. A count-only window would buy.
        Bar[] split = [.. Setup()[..6], .. Setup(2)[6..], Candle(14, 98.80m, 99m)];
        Assert.Empty(Run(split).Orders);
    }

    [Fact]
    public void A_missing_entry_bar_cancels_the_stale_buy_before_the_next_observed_open()
    {
        // Both later opens would be marketable, but the only eligible bar was hour 13.
        BacktestResult result = Run([.. Setup(), Candle(14, 98.80m, 99m), Candle(15, 99m, 99.50m)]);
        Assert.Empty(result.Fills);
        Assert.Equal(OrderStatus.Canceled, Assert.Single(result.Orders).Status);
    }

    [Fact]
    public void A_gap_while_invested_triggers_an_exit_at_the_next_available_open()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 99m),
            Candle(15, 99m, 99.50m), Candle(16, 99.60m, 100m)]);
        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 16, 99.60m, FullSize));
        Assert.Equal("data-gap", Assert.Single(result.Positions).ExitReason);
    }

    [Fact]
    public void A_gap_reason_wins_when_the_gap_bar_also_closes_below_the_floor()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 99m),
            Candle(15, 98.80m, 98.10m), Candle(16, 97.50m, 98m)]);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, FullSize),
            sell => CheckFill(sell, OrderSide.Sell, 16, 97.50m, FullSize));
        Assert.Equal("data-gap", Assert.Single(result.Positions).ExitReason);
    }

    [Fact]
    public void A_gap_must_not_liquidate_a_different_strategys_inventory()
    {
        BacktestResult result = Run([Candle(1, 99m, 99m), Candle(2, 99m, 99m),
            Candle(4, 99m, 99m), Candle(5, 99m, 99m)], other: new OtherBuyer());
        Assert.Equal(OrderSide.Buy, Assert.Single(result.Orders).Side);
        Assert.Equal(1m, Assert.Single(result.Positions).Quantity.Value);
    }

    private sealed class OtherBuyer : Strategy
    {
        public OtherBuyer() : base(new StrategyConfig { StrategyId = new StrategyId("Other-002") }) { }

        protected override void OnStart() => SubscribeBars(Series);

        protected override void OnBar(Bar bar)
        {
            if (bar.EventTime == Time(1))
            {
                SubmitOrder(OrderFactory.Limit(Market, OrderSide.Buy, new Quantity(1m, 8),
                    new Price(100m, 2), TimeInForce.AtTheOpen));
            }
        }
    }

    [Theory]
    [InlineData(9900, 9950, 9600, 1, 1)]
    [InlineData(9901, 9950, 9600, 0, 0)]
    [InlineData(9900, 9949, 9600, 0, 1)]
    [InlineData(9900, 9950, 9599, 0, 0)]
    public void Entry_thresholds_are_inclusive_but_not_one_tick_beyond(
        int split, int secondRed, int low, int orders, int ordersWithoutAttenuation)
    {
        // Two 1% red bodies versus two 0.5% bodies, exactly 20 BTC each. The final close is 100.
        Bar[] bars = [Candle(1, 100m, 99m, 10m), Candle(2, 100m, 99m, 10m),
            Candle(3, 99m, 99m), Candle(4, 99m, 99m), Candle(5, 99m, 99m), Candle(6, 99m, split / 100m),
            Candle(7, 100m, 99.50m, 10m), Candle(8, 100m, secondRed / 100m, 10m),
            Candle(9, 99m, 99m) with { Low = new Price(low / 100m, 2) },
            Candle(10, 99m, 99m), Candle(11, 99m, 99m), Candle(12, 99m, 100m)];
        Assert.Equal(orders, Run(bars).Orders.Count);
        Assert.Equal(ordersWithoutAttenuation, Run(bars, skipAttenuation: true).Orders.Count);
    }

    [Fact]
    public void Moving_one_lot_off_a_red_bar_flips_only_the_attenuation_gate()
    {
        // Same prices, same total volume in each block. D1/V1 = 0.02/20 = 0.001;
        // D2/V2 = 0.015/30 = 0.0005. Red volume remains above 20 in either run.
        Bar[] bars = [Candle(1, 100m, 99m, 10m), Candle(2, 100m, 99m, 10m),
            Candle(3, 99m, 99m), Candle(4, 99m, 99m), Candle(5, 99m, 99m), Candle(6, 99m, 99m),
            Candle(7, 100m, 99.25m, 15m), Candle(8, 100m, 99.25m, 15m),
            Candle(9, 99m, 99m), Candle(10, 99m, 99m), Candle(11, 99m, 99m), Candle(12, 99m, 100m),
            Candle(13, 100m, 100m)];
        Assert.Equal(OrderStatus.Filled, Assert.Single(Run(bars).Orders).Status);

        bars[7] = bars[7] with { Volume = new Quantity(14.99999m, 8) };
        bars[8] = bars[8] with { Volume = new Quantity(100.00001m, 8) };
        Assert.Empty(Run(bars).Orders);
        Assert.Equal(OrderStatus.Filled, Assert.Single(Run(bars, skipAttenuation: true).Orders).Status);
    }

    [Theory]
    [InlineData("warmup")]
    [InlineData("gap")]
    [InlineData("no-volume")]
    [InlineData("less-volume")]
    [InlineData("one-first-red")]
    [InlineData("one-red-candle")]
    [InlineData("stronger-down-bodies")]
    [InlineData("no-reclaim")]
    [InlineData("too-far-from-floor")]
    public void Skipping_attenuation_removes_only_the_body_per_volume_test(string scenario)
    {
        Bar[] bars = Setup();
        Bar[] changed = scenario switch
        {
            "warmup" => bars[1..],
            "gap" => [.. bars[..7], .. bars[8..]],
            "no-volume" => [.. bars[..6], Candle(7, 98.50m, 98.40m, 0m), .. bars[7..]],
            "less-volume" => [.. bars[..6], Candle(7, 98.50m, 98.40m, 9m), Candle(8, 98.40m, 98.30m, 9m), .. bars[8..]],
            "one-first-red" => [bars[0], Candle(2, 99m, 99m), .. bars[2..]],
            "one-red-candle" => [.. bars[..6], Candle(7, 98.50m, 98.30m, 30m), Candle(8, 98.40m, 98.40m), .. bars[8..]],
            "stronger-down-bodies" => [.. bars[..6], Candle(7, 101m, 98.40m, 10m), .. bars[7..]],
            "no-reclaim" => [.. bars[..11], Candle(12, 98.8m, 98.50m)],
            "too-far-from-floor" => [.. bars[..8], bars[8] with { Low = new Price(94m, 2) }, .. bars[9..]],
            _ => throw new ArgumentException("Unknown fixture.", nameof(scenario)),
        };
        Assert.Empty(Run(changed).Orders);
        if (scenario == "stronger-down-bodies")
        {
            Assert.Single(Run(changed, skipAttenuation: true).Orders);
        }
        else
        {
            Assert.Empty(Run(changed, skipAttenuation: true).Orders);
        }
    }

    [Fact]
    public void A_partial_exit_retries_only_the_remainder_even_after_price_recovers()
    {
        BacktestResult result = Run([.. Setup(), Candle(13, 98.80m, 98.10m, 30m),
            Candle(14, 98.00m, 100.00m, 10m), Candle(15, 101.00m, 102.00m, 50m)], share: 0.1m);

        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 98.80m, 3m),
            sell => CheckFill(sell, OrderSide.Sell, 14, 98m, 1m),
            sell => CheckFill(sell, OrderSide.Sell, 15, 101m, 2m));
        Assert.Equal("floor-breach", Assert.Single(result.Positions).ExitReason);
    }

    [Fact]
    public void A_nearby_floor_does_not_bound_the_loss_on_a_shock_and_a_two_open_exit()
    {
        // study.py, shock seed 6, bars 348..362 on the test clock. No generator or study run required.
        static Bar Row(int hour, decimal open, decimal high, decimal low, decimal close, decimal volume) =>
            Candle(hour, open, close, volume) with { High = new Price(high, 2), Low = new Price(low, 2) };

        BacktestResult result = Run([
            Row(1, 47633.98m, 47734.01m, 47467.27m, 47734.01m, 25m),
            Row(2, 47734.01m, 48574.13m, 47590.81m, 48359.33m, 34m),
            Row(3, 48359.33m, 48378.67m, 48122.37m, 48248.10m, 30m),
            Row(4, 48248.10m, 48392.84m, 47321.74m, 47562.98m, 14m),
            Row(5, 47562.98m, 47700.91m, 46873.33m, 46887.59m, 5m),
            Row(6, 46887.59m, 46911.03m, 46446.85m, 46465.60m, 15m),
            Row(7, 46465.60m, 46521.35m, 46126.41m, 46279.74m, 17m),
            Row(8, 46279.74m, 46936.90m, 46210.33m, 46751.79m, 10m),
            Row(9, 46751.79m, 46929.44m, 46125.32m, 46274.92m, 41m),
            Row(10, 46274.92m, 46460.02m, 46247.16m, 46427.63m, 44m),
            Row(11, 46427.63m, 46850.12m, 46330.14m, 46845.48m, 45m),
            Row(12, 46845.48m, 47051.60m, 46653.41m, 46704.94m, 49m),
            Row(13, 46704.94m, 46933.79m, 42366.06m, 42529.52m, 50m),
            Row(14, 42529.52m, 42997.34m, 42329.64m, 42929.30m, 19m),
            Row(15, 42929.30m, 43028.03m, 42873.50m, 43002.28m, 32m)], share: 0.001m);

        // The close crosses 46,125.32 after entry. The first sale can use only 19 * 0.001 BTC.
        Assert.Collection(result.Fills,
            buy => CheckFill(buy, OrderSide.Buy, 13, 46704.94m, 0.02130m),
            sell => CheckFill(sell, OrderSide.Sell, 14, 42529.52m, 0.01900m),
            sell => CheckFill(sell, OrderSide.Sell, 15, 42929.30m, 0.00230m));
        Assert.Equal(Time(12), result.Orders[0].CreatedTime);
        Assert.Equal(OrderStatus.Expired, result.Orders[1].Status);
        Assert.Equal(0.00230m, result.Orders[2].Quantity.Value);
        var position = Assert.Single(result.Positions);
        Assert.Equal("floor-breach", position.ExitReason);
        Assert.Equal(808.060880m + 98.737390m - 994.815222m - 1.90161349m, position.RealizedPnl.Amount);
        Assert.Equal(0, result.Trades.OpenPositions);
    }

    private static void CheckFill(FillReportRow fill, OrderSide side, int hour, decimal price, decimal size)
    {
        Assert.Equal(side, fill.Side);
        Assert.Equal(Time(hour), fill.EventTime);
        Assert.Equal(price, fill.LastPx.Value);
        Assert.Equal(size, fill.LastQty.Value);
        Assert.Equal(LiquiditySide.Taker, fill.LiquiditySide);
        Assert.Equal(decimal.Round(price * size * 0.001m, 8, MidpointRounding.ToEven), fill.Commission.Amount);
    }

    // A declines 1.5%; its two red bodies are about 1% apiece. B's two red bodies are about 0.1%
    // apiece, with equal red volume. It finishes at 99 > 98.50. These are hand-selected inputs.
    private static Bar[] Setup(int first = 1) =>
    [
        Candle(first, 100m, 99m, 10m), Candle(first + 1, 99m, 98m, 10m),
        Candle(first + 2, 98m, 98.1m), Candle(first + 3, 98.1m, 98.2m), Candle(first + 4, 98.2m, 98.3m), Candle(first + 5, 98.3m, 98.5m),
        Candle(first + 6, 98.5m, 98.4m, 10m), Candle(first + 7, 98.4m, 98.3m, 10m),
        Candle(first + 8, 98.3m, 98.6m), Candle(first + 9, 98.6m, 98.7m), Candle(first + 10, 98.7m, 98.8m), Candle(first + 11, 98.8m, 99m),
    ];

    private static UnixNanos Time(int hour) => UnixNanos.FromMilliseconds(1_704_067_200_000L + hour * 3_600_000L);

    private static Bar Candle(int hour, decimal open, decimal close, decimal volume = 100m) => new(
        Series, new Price(open, 2), new Price(Math.Max(open, close) + 0.1m, 2),
        new Price(Math.Min(open, close) - 0.1m, 2), new Price(close, 2), new Quantity(volume, 8), Time(hour), Time(hour));

    private static BacktestResult Run(Bar[] bars, int timeStop = 12, decimal? share = null, Strategy? other = null,
        decimal budget = 1_000m, bool skipAttenuation = false)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { StopOnRuntimeModuleFault = true });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Market.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
            BarVolumeShare = share,
        });
        engine.AddInstrument(new CurrencyPair(new InstrumentSpec
        {
            Id = Market,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 8,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.00001m, 8),
            MinQuantity = new Quantity(0.00001m, 8),
            MinNotional = new Money(5m, Currencies.USDT),
            MakerFee = 0.001m,
            TakerFee = 0.001m,
        }));
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new SellPressureStrategy(new SellPressureConfig
        {
            StrategyId = new StrategyId("SellPressure-001"),
            MarketKey = Market,
            CandleSeries = Series,
            EntryBudget = budget,
            TimeStopBars = timeStop,
            SkipAttenuation = skipAttenuation,
        }));
        if (other is not null)
        {
            engine.AddStrategy(other);
        }
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }
}
