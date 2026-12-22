using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Core.TradingRuntime;
using RebalancePremium.Tool;

namespace RebalancePremium.Tests;

/// <summary>The strategy in the real engine on made-up prices, one price per coin and day unless a test says otherwise.</summary>
public sealed class StrategyTests
{
    private const int Warmup = 70;
    private const int CandlesPerDay = 6;
    private static readonly DateOnly Start = new(2020, 1, 1);
    private static readonly string[] Coins = ["AAAUSDT", "BBBUSDT", "BTCUSDT"];

    [Fact]
    public void Drift_buys_equal_parts_once_and_never_trades_again()
    {
        IReadOnlyList<OrderFilled> fills = Run(BasketLayer.Drift, 40, (coin, day) => coin == 0 && day > 5 ? 300m : 100m);

        Assert.Equal(3, fills.Count);
        Assert.All(fills, f => Assert.Equal(33_000m, f.LastQty.Value * f.LastPx.Value, 0));
    }

    [Fact]
    public void Rebalance_sells_the_winner_before_it_buys_the_losers()
    {
        IReadOnlyList<OrderFilled> later = [.. Run(BasketLayer.Rebalance, 20, (coin, day) => coin == 0 && day > 5 ? 200m : 100m).Skip(3)];

        Assert.Equal(3, later.Count);
        Assert.Equal((OrderSide.Sell, "AAAUSDT"), (later[0].OrderSide, later[0].MarketKey.Symbol.Value));
        Assert.All(later.Skip(1), f => Assert.Equal(OrderSide.Buy, f.OrderSide));
        Assert.All(later.Skip(1), f => Assert.Equal(later[0].EventTime.Add(TimeSpan.FromHours(4)), f.EventTime));
    }

    [Fact]
    public void Rebalance_leaves_a_coin_inside_its_band_alone()
    {
        Assert.Equal(3, Run(BasketLayer.Rebalance, 20, (coin, day) => coin == 0 && day > 5 ? 125m : 100m).Count);
    }

    [Theory]
    [InlineData(BasketLayer.Rebalance)]
    [InlineData(BasketLayer.DrawdownBrake)]
    public void Decisions_do_not_change_when_the_future_does(BasketLayer layer)
    {
        const int Changed = 45;

        // Each coin swings on its own beat and wider every ten days, so weights and exposure keep moving.
        static decimal Known(int coin, int day) => 100m + Math.Max(1, day / 10) * 8m * ((day * (coin + 3) + coin) % 7);
        IReadOnlyList<OrderFilled> one = Run(layer, 60, Known);
        IReadOnlyList<OrderFilled> other = Run(layer, 60, (coin, day) => day <= Changed ? Known(coin, day) : 500m - 40m * ((day + coin) % 5));

        // The candle that opens at midnight of day 45 still carries that day's price, so its fill is the last common one.
        UnixNanos end = Figures.Midnight(Start.AddDays(Changed));
        Assert.True(one.Count(f => f.EventTime <= end) > 10);
        Assert.Equal(one.Where(f => f.EventTime <= end).Select(Describe), other.Where(f => f.EventTime <= end).Select(Describe));
        Assert.NotEqual(one.Select(Describe), other.Select(Describe));
    }

    [Fact]
    public void Every_fill_is_at_the_open_of_the_candle_after_the_decision_not_at_the_close_it_was_decided_on()
    {
        // Candles open 1% above the previous close, so a fill at the known close would show.
        IReadOnlyList<OrderFilled> fills = Run(BasketLayer.Rebalance, 20, (coin, day) => coin == 0 && day > 5 ? 200m : 100m, openGap: 1.01m);

        Assert.All(fills, f => Assert.Contains(f.LastPx.Value, new[] { 101m, 202m }));
    }

    [Fact]
    public void A_collapsing_coin_is_sold_and_not_bought_back()
    {
        static decimal Collapse(int coin, int day) => coin == 0 ? 100m / (decimal)Math.Pow(2d, Math.Max(0, Math.Min(day, 10) - 5)) : 100m;
        IReadOnlyList<OrderFilled> averaged = Run(BasketLayer.Rebalance, 30, Collapse);
        IReadOnlyList<OrderFilled> guarded = Run(BasketLayer.CollapseGuard, 30, Collapse);

        Assert.True(Of(averaged, 0).Count(f => f.OrderSide == OrderSide.Buy) > 2);
        Assert.Equal(OrderSide.Sell, Of(guarded, 0).Last().OrderSide);
        Assert.Equal(0m, Of(guarded, 0).Sum(f => f.OrderSide == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value));
    }

    [Fact]
    public void A_market_wide_crash_is_not_a_collapse()
    {
        IReadOnlyList<OrderFilled> fills = Run(BasketLayer.CollapseGuard, 30, (_, day) => day > 5 ? 40m : 100m);

        Assert.Equal(3, fills.Count);
    }

    [Fact]
    public void A_halted_coin_is_left_alone_while_the_others_go_on()
    {
        IReadOnlyList<OrderFilled> fills = Run(BasketLayer.Rebalance, 30, (coin, day) => coin == 0 && day > 8 ? 0m : coin == 1 && day > 15 ? 250m : 100m);

        // 330 of each were bought at 100. The halt itself causes no trade. When the second coin reaches 250, it and the
        // third are worth 330 x 350 together, and half of that is 231 of the one and 577 of the other.
        Assert.Equal(5, fills.Count);
        Assert.Single(Of(fills, 0));
        Assert.InRange(Of(fills, 1).Last().LastQty.Value, 95m, 105m);
        Assert.InRange(Of(fills, 2).Last().LastQty.Value, 240m, 255m);
    }

    [Fact]
    public void An_announced_exit_is_taken_on_its_date()
    {
        IReadOnlyList<OrderFilled> fills = Run(BasketLayer.Drift, 30, (_, _) => 100m, c => c with
        {
            AnnouncedExits = new Dictionary<string, DateOnly> { ["AAAUSDT"] = Start.AddDays(10) },
        });

        OrderFilled exit = Of(fills, 0).Last();
        Assert.Equal(OrderSide.Sell, exit.OrderSide);
        Assert.Equal(Figures.Midnight(Start.AddDays(10)).Add(TimeSpan.FromHours(4)), exit.EventTime);
        Assert.Equal(0m, Of(fills, 0).Sum(f => f.OrderSide == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value));
    }

    [Fact]
    public void A_new_selection_sells_what_left_the_list_and_resets_the_rest()
    {
        IReadOnlyList<OrderFilled> fills = Run(BasketLayer.Drift, 30, (coin, day) => coin == 1 && day > 5 ? 200m : 100m, c => c with
        {
            Universe = [new UniversePeriod(Start, ["AAAUSDT", "BBBUSDT"]), new UniversePeriod(Start.AddDays(10), ["BBBUSDT", "BTCUSDT"])],
        });

        Assert.Equal(["AAAUSDT buy", "BBBUSDT buy", "AAAUSDT sell", "BBBUSDT sell", "BTCUSDT buy"],
            fills.Select(f => $"{f.MarketKey.Symbol} {(f.OrderSide == OrderSide.Buy ? "buy" : "sell")}"));
    }

    [Theory]
    [InlineData(40, 0.25, 0.01, 0.50)]
    [InlineData(0.01, 0.25, 0.97, 1.0)]
    public void Volatility_target_scales_down_a_wild_basket_and_never_borrows_for_a_calm_one(double swing, double target, double least, double most)
    {
        // All coins move together, so diversification cannot hide the risk.
        IReadOnlyList<OrderFilled> fills = Run(BasketLayer.VolatilityTarget, 2, (_, day) => 100m + (day % 2 == 0 ? 0m : (decimal)swing), c => c with
        {
            MaxWeight = 1m,
            VolatilityTarget = (decimal)target,
        });

        double invested = (double)fills.Sum(f => f.LastQty.Value * f.LastPx.Value) / 100_000d;
        Assert.InRange(invested, least, most);
    }

    private static IEnumerable<OrderFilled> Of(IReadOnlyList<OrderFilled> fills, int coin) => fills.Where(f => f.MarketKey.Symbol.Value == Coins[coin]);

    private static string Describe(OrderFilled f) => $"{f.EventTime} {f.MarketKey.Symbol} {f.OrderSide} {f.LastQty} at {f.LastPx}";

    /// <summary>
    /// Runs the strategy. <paramref name="price"/> gives the close of every candle of a day, counted from the start of the
    /// run and negative before it; zero means the coin has no candle that day.
    /// </summary>
    private static IReadOnlyList<OrderFilled> Run(
        BasketLayer layer, int days, Func<int, int, decimal> price, Func<RebalancePremiumConfig, RebalancePremiumConfig>? change = null, decimal openGap = 1m)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "test",
            StopOnRuntimeModuleFault = true,
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = false, SaveState = false },
        });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Archive.Venue,
            AccountType = AccountType.Margin,
            OmsType = OmsType.Netting,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 1m,
            FeeModel = new RateFeeModel(0.0015m, 0.0015m),
        });
        for (int coin = 0; coin < Coins.Length; coin++)
        {
            CandleSeries series = Archive.Series(Coins[coin]);
            engine.AddInstrument(new CurrencyPair(new InstrumentSpec
            {
                Id = series.MarketKey,
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Spot,
                BaseCurrency = Currency.FromCode(Coins[coin][..3]),
                QuoteCurrency = Currencies.USDT,
                PricePrecision = 4,
                SizePrecision = 3,
                PriceIncrement = new Price(0.0001m, 4),
                SizeIncrement = new Quantity(0.001m, 3),
            }));
            engine.AddData(Candles(series, coin, days, price, openGap));
        }

        RebalancePremiumConfig config = new()
        {
            StrategyId = new StrategyId("RebalancePremium-001"),
            Venue = Archive.Venue.Value,
            Universe = [new UniversePeriod(Start, Coins)],
            Layer = layer,
        };
        engine.AddStrategy(new RebalancePremiumStrategy(change?.Invoke(config) ?? config));
        List<OrderFilled> fills = [];
        engine.TradingRuntime.MessageBus.Subscribe("events.*", message =>
        {
            if (message is OrderFilled fill)
            {
                fills.Add(fill);
            }
        });
        engine.Run(Figures.Midnight(Start), Figures.Midnight(Start.AddDays(days)));
        Assert.Empty(engine.GetResult().FaultedStrategies);
        return fills;
    }

    private static IEnumerable<IData> Candles(CandleSeries series, int coin, int days, Func<int, int, decimal> price, decimal openGap)
    {
        for (int candle = -Warmup * CandlesPerDay; candle < days * CandlesPerDay; candle++)
        {
            // The candle that closes at midnight belongs to the new day, whose price is then known.
            int day = (int)Math.Floor((candle + 1) / (double)CandlesPerDay);
            decimal close = price(coin, day);
            if (close == 0m)
            {
                continue;
            }

            Price Px(decimal value) => new(decimal.Round(value, 4), 4);
            decimal open = close * openGap;
            UnixNanos time = Figures.Midnight(Start).Add(TimeSpan.FromHours(4 * (candle + 1)));
            yield return new Bar(series, Px(open), Px(open), Px(close), Px(close), new Quantity(1_000_000m, 3), time, time);
        }
    }
}
