using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace TakerFlowRotation.Tests;

/// <summary>
/// The strategy inside the engine, on a made-up market small enough to know the answer: thirty coins at a price of 100,
/// in which coin number i is bought aggressively with a share of 40% plus i halves of a percent.
/// </summary>
public class StrategyTests
{
    private const int Coins = 30;
    private const int Days = 130;
    private static readonly Venue Binance = new("BINANCE");
    private static readonly DateTimeOffset FirstDay = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);   // a Monday

    /// <summary>What the made-up market does. Each member can be bent by a test.</summary>
    private sealed record Market
    {
        public Func<int, int, decimal> Share { get; init; } = (coin, _) => 0.40m + (coin * 0.005m);

        public Func<int, int, int, decimal> Price { get; init; } = (_, _, _) => 100m;

        public Func<int, int, bool> Trades { get; init; } = (_, _) => true;

        public int CoinCount { get; init; } = Coins;
    }

    [Fact]
    public void Buys_the_strongest_eight_and_shorts_the_weakest_eight_for_the_same_money()
    {
        BacktestResult result = Run(new Market());
        List<FillReportRow> first = FirstPortfolio(result);

        Assert.Equal(Enumerable.Range(22, 8).Select(Name), first.Where(f => f.Side == OrderSide.Buy).Select(Symbol).Order(StringComparer.Ordinal));
        Assert.Equal(Enumerable.Range(0, 8).Select(Name), first.Where(f => f.Side == OrderSide.Sell).Select(Symbol).Order(StringComparer.Ordinal));
        Assert.All(first, f => Assert.Equal(6_250m, f.LastQty.Value * f.LastPx.Value));   // 100,000 / 16
    }

    [Fact]
    public void The_first_portfolio_is_built_on_the_first_Monday_after_ninety_days()
    {
        // Ninety days end on 30 March 2024, a Saturday, so the next Monday is 1 April. Sent at 01:00:01, filled in the
        // candle that ends at 02:00.
        BacktestResult result = Run(new Market());
        Assert.Equal(new DateTimeOffset(2024, 4, 1, 1, 0, 1, TimeSpan.Zero), result.Orders.Min(o => o.CreatedTime).ToDateTimeOffset());
        Assert.Equal(new DateTimeOffset(2024, 4, 1, 2, 0, 0, TimeSpan.Zero), result.Fills[0].EventTime.ToDateTimeOffset());
    }

    [Fact]
    public void An_order_fills_at_the_first_price_after_it_was_sent()
    {
        // Every hour opens at 100 plus the hour and closes a half higher, so each price names its own moment.
        BacktestResult result = Run(new Market { Price = (_, _, halfHours) => 100m + (halfHours * 0.5m) });
        Assert.All(FirstPortfolio(result), f => Assert.Equal(101m, f.LastPx.Value));   // the open of 01:00
    }

    [Fact]
    public void Changing_the_future_changes_no_order_already_sent()
    {
        const int Turn = 105;
        Market calm = new() { Share = Wander, Price = (coin, day, _) => 100m + ((coin + day) % 7) };
        Market shaken = calm with
        {
            Share = (coin, day) => day < Turn ? Wander(coin, day) : 1m - Wander(coin, day),
            Price = (coin, day, _) => day < Turn ? 100m + ((coin + day) % 7) : 40m + (coin * 3m),
        };

        UnixNanos turn = UnixNanos.FromDateTimeOffset(FirstDay.AddDays(Turn));
        List<string> before = OrdersUntil(Run(calm), turn);
        Assert.NotEmpty(before);
        Assert.Equal(before, OrdersUntil(Run(shaken), turn));
        Assert.NotEqual(OrdersUntil(Run(calm), UnixNanos.MaxValue), OrdersUntil(Run(shaken), UnixNanos.MaxValue));

        static decimal Wander(int coin, int day) => 0.40m + ((((coin * 7) + (day * 11)) % 41) * 0.005m);
    }

    [Fact]
    public void A_coin_that_stops_trading_is_closed_the_day_after()
    {
        // Coin 29 is held long from 1 April (day 91) and trades for the last time on day 93.
        BacktestResult result = Run(new Market { Trades = (coin, day) => coin != 29 || day <= 93 });
        List<FillReportRow> fills = [.. result.Fills.Where(f => Symbol(f) == Name(29))];
        Assert.Equal([OrderSide.Buy, OrderSide.Sell], fills.Select(f => f.Side));
        Assert.Equal(fills[0].LastQty, fills[1].LastQty);
        Assert.Equal(FirstDay.AddDays(95).AddHours(1).AddSeconds(1), fills[1].EventTime.ToDateTimeOffset());
    }

    [Fact]
    public void Holds_cash_when_there_are_too_few_coins_to_rank() =>
        Assert.Empty(Run(new Market { CoinCount = 23 }).Orders);

    [Fact]
    public void A_short_that_doubles_is_cut_back_to_its_intended_size()
    {
        // Coin 0 is short and goes from 100 to 250 on day 93, a Wednesday: 2.5 times its size in one step.
        BacktestResult result = Run(new Market { Price = (coin, day, _) => coin == 0 && day >= 93 ? 250m : 100m });
        FillReportRow cut = result.Fills.First(f => Symbol(f) == Name(0) && f.Side == OrderSide.Buy);
        Assert.Equal(FirstDay.AddDays(93).AddHours(2), cut.EventTime.ToDateTimeOffset());

        // Equity is 100,000 less 62.5 coins times 150 lost, so the intended size is 90,625 / 16 at a price of 250.
        Assert.Equal(62.5m - 22.6m, cut.LastQty.Value);
    }

    [Fact]
    public void The_brake_halves_the_next_portfolio_after_a_twenty_percent_loss()
    {
        // The eight longs lose half their value on day 93 and stay there: 25,000 of 100,000 is gone.
        BacktestResult result = Run(new Market { Price = (coin, day, _) => coin >= 22 && day >= 93 ? 50m : 100m });
        Dictionary<string, decimal> held = Holdings(result, FirstDay.AddDays(99));
        Assert.InRange(held[Name(0)] * -100m, 2_333m, 2_344m);   // 75,000 / 32, rounded down to a tenth of a coin
        Assert.InRange(held[Name(29)] * 50m, 2_333m, 2_344m);
    }

    [Fact]
    public void The_same_run_twice_gives_the_same_fills() =>
        Assert.Equal(OrdersUntil(Run(new Market()), UnixNanos.MaxValue), OrdersUntil(Run(new Market()), UnixNanos.MaxValue));

    private static BacktestResult Run(Market market)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "test" });
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Binance,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            DefaultLeverage = 5m,
            FeeModel = new PercentFeeModel(0m),
        });

        List<IData> data = [];
        for (int coin = 0; coin < market.CoinCount; coin++)
        {
            Instrument perpetual = Contract(Name(coin), 1);
            Instrument buying = Contract(Name(coin) + TakerFlowRotationStrategy.BuySuffix, 2);
            Instrument selling = Contract(Name(coin) + TakerFlowRotationStrategy.SellSuffix, 2);
            engine.AddInstrument(perpetual);
            engine.AddInstrument(buying);
            engine.AddInstrument(selling);
            for (int day = 0; day < Days; day++)
            {
                if (!market.Trades(coin, day))
                {
                    continue;
                }

                foreach (int hour in new[] { 0, 1, 23 })
                {
                    decimal open = market.Price(coin, day, 2 * hour);
                    decimal close = market.Price(coin, day, (2 * hour) + 1);
                    data.Add(Candle(perpetual, SamplingMethod.Hour, FirstDay.AddDays(day).AddHours(hour + 1), open, close, 10_000_000m));
                }

                decimal share = market.Share(coin, day);
                data.Add(Candle(buying, SamplingMethod.Day, FirstDay.AddDays(day + 1), 100m, 100m, 1_000_000_000m * share));
                data.Add(Candle(selling, SamplingMethod.Day, FirstDay.AddDays(day + 1), 100m, 100m, 1_000_000_000m * (1m - share)));
            }
        }

        engine.AddData(data);
        engine.AddStrategy(new TakerFlowRotationStrategy(new TakerFlowConfig()));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    private static Bar Candle(Instrument instrument, SamplingMethod method, DateTimeOffset closes, decimal open, decimal close, decimal volume)
    {
        UnixNanos time = UnixNanos.FromDateTimeOffset(closes);
        CandleSeries series = new(instrument.Id, new SamplingRule(1, method, PriceType.Last));
        return new Bar(series, instrument.MakePrice(open), instrument.MakePrice(Math.Max(open, close)), instrument.MakePrice(Math.Min(open, close)),
            instrument.MakePrice(close), instrument.MakeQuantity(volume), time, time);
    }

    private static CryptoPerpetual Contract(string symbol, byte sizeDigits) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(symbol), Binance),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = sizeDigits,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(sizeDigits == 1 ? 0.1m : 0.01m, sizeDigits),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
    });

    private static List<FillReportRow> FirstPortfolio(BacktestResult result) =>
        [.. result.Fills.TakeWhile(f => f.EventTime == result.Fills[0].EventTime)];

    private static Dictionary<string, decimal> Holdings(BacktestResult result, DateTimeOffset at) =>
        result.Fills.Where(f => f.EventTime <= UnixNanos.FromDateTimeOffset(at)).GroupBy(Symbol)
            .ToDictionary(g => g.Key, g => g.Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value));

    /// <summary>Everything sent before a moment, by order number: the report itself lists orders in no fixed order.</summary>
    private static List<string> OrdersUntil(BacktestResult result, UnixNanos time) =>
        [.. result.Orders.Where(o => o.CreatedTime < time).Select(o => $"{o.CreatedTime} {o.ClientOrderId} {o.MarketKey} {o.Side} {o.Quantity}").Order(StringComparer.Ordinal)];

    private static string Name(int coin) => string.Create(CultureInfo.InvariantCulture, $"C{coin:00}USDT");

    private static string Symbol(FillReportRow fill) => fill.MarketKey.Symbol.Value;
}
