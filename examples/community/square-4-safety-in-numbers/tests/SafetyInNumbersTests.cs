using System.Reflection;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Square4.SafetyInNumbers.Tests;

/// <summary>
/// Runs the strategy in the Engine on made-up prices of coins called AAA, BBB and so on. Each story gives the closing
/// prices of candle k.
/// </summary>
public sealed class SafetyInNumbersTests
{
    private const decimal Down = 0.99m;

    private static decimal[] Same(decimal price) => [price, price, price];

    [Fact]
    public void A_dip_the_coins_share_is_bought_and_sold_at_the_top()
    {
        BacktestResult result = Run(k => Same(k is >= 10 and < 15 ? Down : 1m), 30).Result;

        Assert.Equal("AAA BBB CCC", Bought(result));
        Assert.All(result.Orders.Where(o => o.Side == OrderSide.Sell), o => Assert.Equal(0.999m, o.Price!.Value.Value));
        AssertNothingHeld(result);
    }

    [Fact]
    public void A_coin_that_falls_alone_is_not_bought() =>
        Assert.Equal("", Bought(Run(k => k < 10 ? Same(1m) : [0.98m, 1m, 1m], 30).Result));

    [Fact]
    public void Two_coins_are_too_few_to_compare() =>
        Assert.Equal("", Bought(Run(k => k < 10 ? [1m, 1m] : [Down, Down], 30, coins: 2).Result));

    [Fact]
    public void A_held_coin_that_falls_alone_is_sold_at_market_and_never_bought_again()
    {
        BacktestResult result = Run(HeldThenAlone, 60).Result;

        Assert.Equal("AAA BBB BBB CCC CCC", Bought(result));
        OrderReportRow exit = Assert.Single(result.Orders, o => o.Type == OrderType.Market);
        Assert.Equal("AAAUSDT", exit.MarketKey.Symbol.Value);
        AssertNothingHeld(result);
    }

    [Fact]
    public void A_restart_does_not_forget_the_coin_that_was_left()
    {
        IDictionary<string, byte[]> state = Run(HeldThenAlone, 60).State;

        Assert.Equal("BBB CCC", Bought(Run(k => Same(k is >= 10 and < 15 ? Down : 1m), 30, state: state).Result));
    }

    [Fact]
    public void A_coin_that_collapsed_while_not_held_is_not_picked_up_in_the_next_shared_dip()
    {
        BacktestResult result = Run(k => k < 10 ? Same(1m) : k < 30 ? [0.02m, 1m, 1m] : [0.02m, Down, Down], 40).Result;

        Assert.DoesNotContain("AAA", Bought(result), StringComparison.Ordinal);
    }

    [Fact]
    public void A_coin_that_fell_alone_and_came_back_can_be_bought_again()
    {
        BacktestResult result = Run(k => k is >= 10 and < 20 ? [0.96m, 1m, 1m] : Same(k is >= 30 and < 35 ? Down : 1m), 50).Result;

        Assert.Equal("AAA BBB CCC", Bought(result));
    }

    [Fact]
    public void After_thirty_days_it_sells_and_waits_for_a_full_recovery()
    {
        BacktestResult result = Run(k => Same(k < 10 ? 1m : Down), 3_100).Result;

        Assert.Equal("AAA BBB CCC", Bought(result));
        Assert.Equal(3, result.Orders.Count(o => o.Type == OrderType.Market));
        AssertNothingHeld(result);
    }

    [Theory]
    [InlineData(1_000_000, 1_000)] // plenty of volume: 10% of the 10,000 USDT account
    [InlineData(100, 96)] // hardly any: 1% of the 96 candles of the last day
    public void A_buy_is_at_most_a_tenth_of_the_account_and_a_hundredth_of_the_volume(int volume, int limit)
    {
        BacktestResult result = Run(k => Same(k is >= 200 and < 205 ? Down : 1m), 230, volume: volume).Result;

        OrderReportRow[] buys = [.. result.Orders.Where(o => o.Side == OrderSide.Buy)];
        Assert.NotEmpty(buys);
        Assert.All(buys, o => Assert.InRange(o.Quantity.Value * Down, limit * 0.9m, limit));
    }

    [Fact]
    public void Eight_coins_down_at_once_still_leave_half_of_the_account_alone()
    {
        BacktestResult result = Run(k => [.. Enumerable.Repeat(k < 10 ? 1m : Down, 8)], 30, coins: 8).Result;

        decimal spent = result.Orders.Where(o => o.Side == OrderSide.Buy).Sum(o => o.Quantity.Value * Down);
        Assert.InRange(spent, 4_900m, 5_000m);
    }

    [Fact]
    public void Prices_after_a_decision_do_not_change_it()
    {
        static decimal[] Known(int k) => Same(k is >= 10 and < 15 ? Down : 1m);
        BacktestResult one = Run(Known, 40).Result;
        BacktestResult other = Run(k => k <= 20 ? Known(k) : [0.5m, 1.2m, 0.7m], 40).Result;

        UnixNanos cut = Start.Add(TimeSpan.FromMinutes(15 * 20));
        Assert.Equal(Orders(one, cut), Orders(other, cut));
        Assert.NotEmpty(Orders(one, cut));
    }

    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static decimal[] HeldThenAlone(int k) => k switch
    {
        < 10 => Same(1m),
        < 15 => Same(Down),
        < 20 => [0.98m, 1m, 1m],
        < 30 => [0.96m, 1m, 1m],
        < 40 => Same(1m),
        < 45 => Same(Down),
        _ => Same(1m),
    };

    private static string Bought(BacktestResult result) =>
        string.Join(' ', result.Orders.Where(o => o.Side == OrderSide.Buy).Select(o => o.MarketKey.Symbol.Value[..3]).Order());

    private static string[] Orders(BacktestResult result, UnixNanos until) =>
        [.. result.Orders.Where(o => o.CreatedTime <= until).Select(o => $"{o.CreatedTime} {o.MarketKey} {o.Side} {o.Quantity} {o.Price}")];

    private static void AssertNothingHeld(BacktestResult result)
    {
        Assert.All(result.Positions, p => Assert.Equal(0m, p.Quantity.Value));
        Assert.All(result.Orders, o => Assert.False(o.Status is OrderStatus.Denied or OrderStatus.Rejected));
    }

    private static CurrencyPair Instrument(string name) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(name + "USDT"), new Venue("BINANCE")),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currency.FromCode(name),
        PricePrecision = 5,
        SizePrecision = 0,
        PriceIncrement = new Price(0.00001m, 5),
        SizeIncrement = new Quantity(1m, 0),
        MinQuantity = new Quantity(1m, 0),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static (BacktestResult Result, IDictionary<string, byte[]> State) Run(
        Func<int, decimal[]> closes, int candles, int coins = 3, int volume = 1_000_000, IDictionary<string, byte[]>? state = null)
    {
        CurrencyPair[] instruments = [.. Enumerable.Range(0, coins).Select(i => Instrument(new string((char)('A' + i), 3)))];
        CandleSeries[] series = [.. instruments.Select(i => new CandleSeries(i.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last)))];
        using BacktestEngine engine = new(new BacktestEngineConfig(), NullLoggerFactory.Instance);
        engine.AddVenue(new SimulatedVenueConfig { Venue = new Venue("BINANCE"), AccountType = AccountType.Cash, StartingBalances = [new Money(10_000m, Currencies.USDT)] });
        for (int c = 0; c < coins; c++)
        {
            Instrument coin = instruments[c];
            engine.AddInstrument(coin);
            List<IData> bars = [];
            for (int k = 1; k <= candles; k++)
            {
                decimal open = closes(k - 1)[c];
                decimal close = closes(k)[c];
                UnixNanos time = Start.Add(TimeSpan.FromMinutes(15 * k));
                bars.Add(new Bar(series[c], coin.MakePrice(open), coin.MakePrice(Math.Max(open, close)), coin.MakePrice(Math.Min(open, close)), coin.MakePrice(close), coin.MakeQuantity(volume), time, time));
            }

            engine.AddData(bars);
        }

        SafetyInNumbersStrategy strategy = new(new SafetyInNumbersConfig { StrategyId = new StrategyId("S-001"), CandleSeries = series });
        if (state is not null)
        {
            Hook("OnLoad").Invoke(strategy, [state]);
        }

        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), (IDictionary<string, byte[]>)Hook("OnSave").Invoke(strategy, [])!);
    }

    /// <summary>The Engine calls these two around a restart. They are protected, and a backtest has no restart.</summary>
    private static MethodInfo Hook(string name) =>
        typeof(SafetyInNumbersStrategy).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!;
}
