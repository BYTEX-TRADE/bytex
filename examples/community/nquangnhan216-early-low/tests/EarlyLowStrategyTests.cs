using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace EarlyLow.Tests;

// Every test is one or two weeks of hourly candles run through the engine, with the outcome worked out by hand.
//
// The plain week: Monday's first candle spans 90 to 100, and every other candle is flat at 100. The low (90) is
// Monday's, the middle of the range is 95 and the decision close is 100, so the rule buys. The stop is 10 away, 1% of
// 10,000 USDT is 100, so the size is 10 BTC. A flat candle has no distance to its high or low, so a market order fills
// at its close. The fee is 0.2%.
public class EarlyLowStrategyTests
{
    private const int DecisionCandle = 71; // closes Thursday 00:00
    private const int Tuesday = 30;
    private const int Friday = 100;
    private const int LastCandle = 167; // closes Monday 00:00

    /// <summary>2024-01-01T00:00:00Z, a Monday.</summary>
    private const long Monday = 1_704_067_200L;

    private static readonly CurrencyPair Btc = new(new InstrumentSpec
    {
        Id = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MakerFee = 0.002m,
        TakerFee = 0.002m,
    });

    private static readonly CandleSeries Hourly = new(Btc.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private readonly SortedDictionary<int, (decimal Open, decimal High, decimal Low, decimal Close)> _candles = [];

    public EarlyLowStrategyTests()
    {
        for (int hour = 0; hour <= LastCandle; hour++)
        {
            _candles[hour] = (100m, 100m, 100m, 100m);
        }

        _candles[0] = (100m, 100m, 90m, 100m);
    }

    [Fact]
    public void It_buys_on_thursday_and_sells_when_the_week_ends()
    {
        _candles[LastCandle] = (105m, 105m, 105m, 105m);

        BacktestResult result = Run();

        PositionReportRow trade = Assert.Single(result.Positions);
        Assert.Equal(At(DecisionCandle), trade.TsOpened);
        Assert.Equal(At(LastCandle), trade.TsClosed);
        Assert.Equal(10m, trade.PeakQuantity.Value);
        Assert.Equal((100m, 105m), (trade.AvgPxOpen, trade.AvgPxClose));

        // 10 * (105 - 100) - 0.2% * (1000 + 1050)
        Assert.Equal(10_045.9m, Balance(result));
    }

    [Fact]
    public void It_stays_out_when_tuesday_trades_a_cent_below_mondays_low()
    {
        _candles[Tuesday] = (100m, 100m, 89.99m, 100m);

        Assert.Empty(Run().Positions);
    }

    [Fact]
    public void Touching_mondays_low_again_does_not_break_it()
    {
        _candles[Tuesday] = (100m, 100m, 90m, 100m);

        Assert.Single(Run().Positions);
    }

    [Fact]
    public void It_stays_out_when_the_close_is_exactly_the_middle_of_the_range()
    {
        _candles[DecisionCandle] = (95m, 95m, 95m, 95m);
        Assert.Empty(Run().Positions);

        _candles[DecisionCandle] = (95.01m, 95.01m, 95.01m, 95.01m);
        Assert.Single(Run().Positions);
    }

    [Fact]
    public void The_stop_sells_at_mondays_low_and_the_week_is_over()
    {
        _candles[Friday] = (100m, 100m, 85m, 95m);

        BacktestResult result = Run();

        PositionReportRow trade = Assert.Single(result.Positions);
        Assert.Equal(At(Friday), trade.TsClosed);
        Assert.Equal(90m, trade.AvgPxClose);

        // The planned 100, and the fees on top of it: 0.2% * (1000 + 900)
        Assert.Equal(10_000m - 100m - 3.8m, Balance(result));
    }

    [Fact]
    public void A_gap_through_the_stop_fills_at_the_open_and_loses_more_than_planned()
    {
        _candles[Friday] = (80m, 85m, 80m, 85m);

        Assert.Equal(80m, Assert.Single(Run().Positions).AvgPxClose);
    }

    [Fact]
    public void A_near_stop_is_limited_by_the_cash_in_the_account()
    {
        // The stop is 0.10 away: 1% at risk would be 1000 BTC. 98% of the account buys 98.
        _candles[0] = (100m, 100m, 99.9m, 100m);

        Assert.Equal(98m, Assert.Single(Run().Positions).PeakQuantity.Value);
    }

    [Theory]
    [InlineData(0)] // the week's low is unknown
    [InlineData(DecisionCandle)] // there is no close to decide on
    public void It_skips_a_week_without_the_candle_the_rule_needs(int missing)
    {
        _candles.Remove(missing);

        Assert.Empty(Run().Positions);
    }

    [Fact]
    public void It_sells_on_the_next_candle_when_sundays_last_one_is_missing()
    {
        _candles.Remove(LastCandle);
        _candles[LastCandle + 1] = (103m, 103m, 103m, 103m);

        PositionReportRow trade = Assert.Single(Run().Positions);

        Assert.Equal(At(LastCandle + 1), trade.TsClosed);
        Assert.Equal(103m, trade.AvgPxClose);
    }

    [Fact]
    public void Each_week_starts_with_a_new_range()
    {
        // The second week never leaves 200. Measured from the first week's 90 its close would be in the upper half.
        for (int hour = LastCandle + 1; hour <= (2 * LastCandle) + 1; hour++)
        {
            _candles[hour] = (200m, 200m, 200m, 200m);
        }

        Assert.Single(Run().Positions);
    }

    [Fact]
    public void The_control_enters_without_the_signal_and_stops_at_the_weeks_low()
    {
        _candles[Tuesday] = (100m, 100m, 80m, 100m);
        _candles[Friday] = (100m, 100m, 79m, 95m);

        PositionReportRow trade = Assert.Single(Run(requireSignal: false).Positions);

        Assert.Equal(5m, trade.PeakQuantity.Value); // 100 USDT over a distance of 20
        Assert.Equal(80m, trade.AvgPxClose);
    }

    [Theory]
    [InlineData(24, 24, 0.01, 0.98)] // decides before Monday is over
    [InlineData(168, 24, 0.01, 0.98)] // decides when the week has ended
    [InlineData(72, 0, 0.01, 0.98)]
    [InlineData(72, 24, 0, 0.98)]
    [InlineData(72, 24, 0.01, 0)]
    [InlineData(72, 24, 0.01, 1.01)] // more than the account holds
    public void It_refuses_settings_that_cannot_work(int decisionHour, int earlyHours, decimal risk, decimal cap)
    {
        EarlyLowConfig config = Config() with { DecisionHour = decisionHour, EarlyHours = earlyHours, RiskFraction = risk, MaxNotionalFraction = cap };

        Assert.Throws<ArgumentOutOfRangeException>(() => new EarlyLowStrategy(config));
    }

    private static EarlyLowConfig Config() => new() { StrategyId = new StrategyId("EarlyLow-001"), MarketKey = Btc.Id, CandleSeries = Hourly };

    private static UnixNanos At(int candle) => UnixNanos.FromSeconds(Monday + ((candle + 1) * 3600L));

    private static decimal Balance(BacktestResult result) => result.Currencies.Single(c => c.Currency == Currencies.USDT).EndingBalance;

    private BacktestResult Run(bool requireSignal = true)
    {
        using BacktestEngine engine = new();
        engine.AddInstrument(Btc);
        engine.AddVenue(new SimulatedVenueConfig { Venue = Btc.Venue, AccountType = AccountType.Cash, StartingBalances = [new Money(10_000m, Currencies.USDT)] });
        engine.AddData(_candles.Select(c => (IData)new Bar(
            Hourly, Btc.MakePrice(c.Value.Open), Btc.MakePrice(c.Value.High), Btc.MakePrice(c.Value.Low), Btc.MakePrice(c.Value.Close), Btc.MakeQuantity(100_000m), At(c.Key), At(c.Key))));
        engine.AddStrategy(new EarlyLowStrategy(Config() with { RequireSignal = requireSignal }));
        engine.Run();
        return engine.GetResult();
    }
}
