using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace FixedForFloating.Tests;

/// <summary>The strategy in the real engine, on an invented market whose every hour is known.</summary>
public sealed class BacktestTests
{
    private const decimal Price = 40_000m;

    private static readonly Venue Binance = new("BINANCE");
    private static readonly DateTimeOffset Start = new(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset FarListed = Start.AddDays(59);
    private static readonly CryptoPerpetual Perpetual = new(Spec("BTCUSDT-PERP", InstrumentClass.Swap));
    private static readonly CryptoFuture Near = Future("BTCUSDT_220325", new DateTimeOffset(2022, 3, 25, 8, 0, 0, TimeSpan.Zero));
    private static readonly CryptoFuture Far = Future("BTCUSDT_220624", new DateTimeOffset(2022, 6, 24, 8, 0, 0, TimeSpan.Zero));

    /// <summary>One invented hour. Funding of 0.03% every 8 hours is well above a 0.2% premium.</summary>
    private sealed record Hour(DateTimeOffset Close, decimal PerpetualPrice, decimal Premium, decimal Volume, decimal Funding, decimal PerpetualVolume = 10_000m);

    [Fact]
    public void Receives_funding_on_a_matched_position()
    {
        BacktestResult result = Run(Market(days: 40));

        Assert.NotEmpty(result.Funding);
        Assert.All(result.Funding, payment => Assert.True(payment.Rate > 0m && payment.Quantity < 0m && payment.Amount > 0m));
        Assert.Equal(0m, Net(result.Fills));
        Assert.Equal(1.25m, Net(result.Fills.Where(f => f.MarketKey == Near.Id)), 1);
    }

    [Fact]
    public void Waits_for_a_full_look_back_of_funding()
    {
        BacktestResult result = Run(Market(days: 40));
        Assert.Equal(Start.AddDays(15).AddHours(1), result.Orders[0].CreatedTime.ToDateTimeOffset());
    }

    [Fact]
    public void Fills_at_the_open_after_the_decision()
    {
        // Every bar opens 0.1% above the close before it, so filling at the decision's own close would show.
        BacktestResult result = Run(Market(days: 40), gap: 1.001m);
        FillReportRow first = result.Fills.First(f => f.MarketKey == Perpetual.Id);
        Assert.Equal(Price * 1.001m, first.LastPx.Value);
        Assert.Equal(result.Orders[0].CreatedTime + TimeSpan.FromHours(1), first.EventTime);
    }

    [Fact]
    public void Nothing_after_an_hour_can_change_the_orders_sent_by_then()
    {
        // The cut falls inside the first entry, while clips are still going out.
        DateTimeOffset cut = Start.AddDays(15).AddHours(3);
        List<Hour> market = Market(days: 40);
        List<Hour> changed = [.. market.Select(h => h.Close <= cut ? h : h with { PerpetualPrice = h.PerpetualPrice * 0.7m, Premium = 0.1m, Volume = 1m, Funding = -0.001m })];

        BacktestResult before = Run(market);
        BacktestResult after = Run(changed);

        string[] sent = Sent(before, cut);
        Assert.NotEmpty(sent);
        Assert.Equal(sent, Sent(after, cut));
        Assert.NotEqual(Sent(before, DateTimeOffset.MaxValue), Sent(after, DateTimeOffset.MaxValue));
    }

    [Fact]
    public void Rolls_before_expiry_without_touching_the_perpetual()
    {
        BacktestResult result = Run(Market(days: 110));
        DateTimeOffset roll = Near.Expiration.ToDateTimeOffset().AddDays(-3);
        FillReportRow[] rolled = [.. result.Fills.Where(f => f.EventTime.ToDateTimeOffset() >= roll.AddDays(-1))];

        Assert.Contains(rolled, f => f.MarketKey == Far.Id);
        Assert.Equal(0m, Net(result.Fills.Where(f => f.MarketKey == Near.Id)));
        Assert.All(rolled.Where(f => f.MarketKey == Near.Id), f => Assert.True(f.EventTime.ToDateTimeOffset() <= roll.AddDays(1.5)));

        // Only the change in size, from equity earned since the entry, goes through the perpetual.
        decimal turned = rolled.Where(f => f.MarketKey == Perpetual.Id).Sum(f => f.LastQty.Value);
        Assert.True(turned < 0.1m, $"{turned} BTC of the perpetual traded in the roll");
        Assert.Equal(0m, Net(result.Fills));
    }

    [Fact]
    public void Corrects_the_hedge_when_the_dated_leg_only_partly_fills()
    {
        DateTimeOffset entry = Start.AddDays(15).AddHours(1);
        List<Hour> market = [.. Market(days: 40).Select(h => h.Close == entry.AddHours(1) ? h with { Volume = 0.5m } : h)];
        BacktestResult result = Run(market);

        Assert.NotEqual(0m, Net(result.Fills.Where(f => f.EventTime.ToDateTimeOffset() <= entry.AddHours(1))));
        Assert.Equal(0m, Net(result.Fills.Where(f => f.EventTime.ToDateTimeOffset() <= entry.AddHours(2))), 3);
    }

    [Fact]
    public void The_stop_closes_both_legs_and_waits()
    {
        // The premium falls by 4% of the price for one day: a loss on the spread whatever the coin does.
        DateTimeOffset shock = Start.AddDays(20);
        List<Hour> market = [.. Market(days: 40).Select(h => h.Close >= shock && h.Close < shock.AddDays(1) ? h with { Premium = -0.038m } : h)];
        BacktestResult result = Run(market);

        Assert.All(result.Positions.Take(2), p => Assert.Equal("stop", p.ExitReason));
        DateTimeOffset flat = result.Positions.Take(2).Max(p => p.TsClosed!.Value.ToDateTimeOffset());
        DateTimeOffset again = result.Orders.First(o => o.CreatedTime.ToDateTimeOffset() > flat).CreatedTime.ToDateTimeOffset();
        Assert.True(again >= shock.AddDays(14));
    }

    [Fact]
    public void The_account_limit_ends_trading_for_good()
    {
        DateTimeOffset shock = Start.AddDays(20);
        List<Hour> market = [.. Market(days: 60).Select(h => h.Close >= shock && h.Close < shock.AddDays(1) ? h with { Premium = -0.25m } : h)];
        BacktestResult result = Run(market, new FixedForFloatingConfig { Perpetuals = [Perpetual.Id], SwapStop = 1m });

        Assert.All(result.Positions, p => Assert.Equal("drawdown", p.ExitReason));
        Assert.True(result.Orders[^1].CreatedTime.ToDateTimeOffset() < shock.AddDays(2));
        Assert.Equal(0m, Net(result.Fills));
    }

    [Fact]
    public void A_perpetual_that_stops_trading_costs_one_clip_of_hedge_and_then_the_swap()
    {
        DateTimeOffset entry = Start.AddDays(15).AddHours(1);
        BacktestResult result = Run([.. Market(days: 25).Select(h => h.Close > entry ? h with { PerpetualVolume = 0m } : h)]);

        decimal[] unhedged = [.. Enumerable.Range(1, 48).Select(hour => Price * Math.Abs(Net(result.Fills.Where(f => f.EventTime.ToDateTimeOffset() <= entry.AddHours(hour)))))];
        Assert.InRange(unhedged.Max(), 9_000m, 10_000m);
        PositionReportRow dated = Assert.Single(result.Positions);
        Assert.Equal("broken-leg", dated.ExitReason);
        Assert.Equal(TimeSpan.FromHours(6), dated.TsClosed!.Value - dated.TsOpened);
    }

    [Fact]
    public void A_contract_still_held_on_its_last_day_is_sold_whole()
    {
        // The near contract is too thin to roll out of from the exit day on, and trades again on its last day.
        DateTimeOffset lastDay = Near.Expiration.ToDateTimeOffset().AddDays(-1);
        BacktestResult result = Run([.. Market(days: 100).Select(h => h.Close >= lastDay.AddDays(-4) && h.Close <= lastDay ? h with { Volume = 0.2m } : h)]);

        Assert.True(Net(result.Fills.Where(f => f.MarketKey == Near.Id && f.EventTime.ToDateTimeOffset() <= lastDay)) > 0.5m);
        PositionReportRow near = result.Positions.First(p => p.MarketKey == Near.Id);
        Assert.Equal("last-day", near.ExitReason);
        Assert.Equal(lastDay.AddHours(1), near.TsClosed!.Value.ToDateTimeOffset());
    }

    [Fact]
    public void A_leg_that_outgrows_the_account_is_cut_back_with_its_hedge()
    {
        // A rise of 60% takes each leg from 50% to 80% of an account that has made next to nothing from it.
        DateTimeOffset rise = Start.AddDays(20);
        BacktestResult result = Run([.. Market(days: 25).Select(h => h.Close >= rise ? h with { PerpetualPrice = Price * 1.6m } : h)]);

        Assert.Equal(1.25m, Net(result.Fills.Where(f => f.MarketKey == Near.Id && f.EventTime.ToDateTimeOffset() < rise)), 1);
        Assert.InRange(Net(result.Fills.Where(f => f.MarketKey == Near.Id)) * Price * 1.6m, 49_000m, 51_500m);
        Assert.Equal(0m, Net(result.Fills));
    }

    [Theory]
    [InlineData(400, 0.25)]
    [InlineData(2, 0.1)]
    public void An_order_is_at_most_a_tenth_of_the_account_and_a_twentieth_of_the_volume(int volume, double largest)
    {
        BacktestResult result = Run([.. Market(days: 25).Select(h => h with { Volume = volume })]);
        Assert.Equal((decimal)largest, result.Fills.Max(f => f.LastQty.Value), 2);
        Assert.Equal(1.25m, Net(result.Fills.Where(f => f.MarketKey == Near.Id)), 1);
    }

    [Fact]
    public void Does_not_trade_on_a_price_that_has_gone_stale()
    {
        // Trading stops an hour before the first decision, with a day of normal volume behind it.
        DateTimeOffset halt = Start.AddDays(15);
        Assert.Empty(Run([.. Market(days: 16).Select(h => h.Close > halt ? h with { Volume = 0m } : h)]).Orders);
    }

    private static List<Hour> Market(int days) =>
        [.. Enumerable.Range(1, days * 24).Select(hour => new Hour(Start.AddHours(hour), Price, 0.002m, 400m, 0.0003m))];

    private static BacktestResult Run(List<Hour> market, FixedForFloatingConfig? config = null, decimal gap = 1m)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "test" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 10m,
        });
        foreach (Instrument instrument in new Instrument[] { Near, Far, Perpetual })
        {
            engine.AddInstrument(instrument);
        }

        engine.AddData(market.Where(h => At(h.Close) < Near.Expiration).Select(h => (IData)Candle(Near, h, h.Premium, h.Volume, gap)));
        engine.AddData(market.Where(h => h.Close >= FarListed).Select(h => (IData)Candle(Far, h, h.Premium * 3m, h.Volume, gap)));
        engine.AddData(market.Select(h => (IData)Candle(Perpetual, h, 0m, h.PerpetualVolume, gap)));
        engine.AddData(market.Where(h => h.Close.Hour % 8 == 0).Select(h => (IData)new FundingRateUpdate(Perpetual.Id, h.Funding, null, At(h.Close), At(h.Close))));
        engine.AddStrategy(new FixedForFloatingStrategy(config ?? new FixedForFloatingConfig { Perpetuals = [Perpetual.Id] }));
        engine.Run();
        return engine.GetResult();
    }

    private static Bar Candle(Instrument instrument, Hour hour, decimal premium, decimal volume, decimal gap)
    {
        Price close = instrument.MakePrice(hour.PerpetualPrice * (1m + premium));
        Price open = instrument.MakePrice(close.Value * gap);
        return new Bar(FixedForFloatingStrategy.HourlyBars(instrument.Id), open, open.Value > close.Value ? open : close, open.Value < close.Value ? open : close, close, new Quantity(volume, 3), At(hour.Close), At(hour.Close));
    }

    private static decimal Net(IEnumerable<FillReportRow> fills) =>
        fills.Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value);

    private static string[] Sent(BacktestResult result, DateTimeOffset until) =>
        [.. result.Orders.Where(o => o.CreatedTime.ToDateTimeOffset() <= until).Select(o => $"{o.CreatedTime} {o.MarketKey} {o.Side} {o.Quantity}")];

    private static UnixNanos At(DateTimeOffset time) => UnixNanos.FromDateTimeOffset(time);

    private static CryptoFuture Future(string symbol, DateTimeOffset delivery) =>
        new(Spec(symbol, InstrumentClass.Future), Currencies.BTC, At(Start), At(delivery));

    private static InstrumentSpec Spec(string symbol, InstrumentClass kind) => new()
    {
        Id = new MarketKey(new Symbol(symbol), Binance),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = kind,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 1,
        PriceIncrement = new Price(0.1m, 1),
        SizePrecision = 3,
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        TakerFee = 0.001m,
    };
}
