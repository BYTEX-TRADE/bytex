using System.Globalization;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Chuyyakamil.ResidualMomentum.Tests;

/// <summary>The strategy on the real engine, over made-up daily moves cut into six 4h bars.</summary>
public sealed class EngineTests
{
    private const int Lookback = 20;
    private const decimal Gap = 1.001m;

    // Second bar of day 30.
    private const int Crash = (30 * 6) + 1;
    private static readonly UnixNanos Origin = UnixNanos.Parse("2021-01-01T00:00:00Z");
    private static readonly string[] Coins = ["UP", "DOWN"];

    [Fact]
    public void Buys_own_strength_sells_own_weakness_and_hedges_with_btc()
    {
        using BacktestEngine engine = Run(Market(40));

        Assert.True(Net(engine, "UP") > 0m);
        Assert.True(Net(engine, "DOWN") < 0m);

        // UP has beta 1.5 and DOWN beta 1 at similar size, so what is left to hedge is long.
        Assert.True(Net(engine, "BTC") < 0m);
    }

    [Fact]
    public void Fills_happen_at_the_open_of_the_bar_after_the_signal()
    {
        Dictionary<string, List<Bar>> market = Market(40);
        using BacktestEngine engine = Run(market);

        Order first = engine.Cache.Orders().Where(o => o.MarketKey == Key("UP")).MinBy(o => o.CreatedTime)!;
        List<Bar> bars = market["UP"];
        int signal = bars.FindLastIndex(b => b.EventTime <= first.CreatedTime);

        Assert.Equal(TimeInForce.AtTheOpen, first.TimeInForce);
        Assert.Equal(Origin.Add(TimeSpan.FromDays(Lookback + 1)), bars[signal].EventTime);
        Assert.Equal(bars[signal + 1].Open.Value, first.AvgPx);
        Assert.NotEqual(bars[signal].Close.Value, first.AvgPx);
    }

    [Fact]
    public void Changing_the_future_leaves_earlier_orders_alone()
    {
        const int Cut = 30 * 6;
        Dictionary<string, List<Bar>> other = Market(40);
        foreach (List<Bar> bars in other.Values)
        {
            for (int i = Cut; i < bars.Count; i++)
            {
                Bar b = bars[i];
                bars[i] = b with { Open = Half(b.Open), High = Half(b.High), Low = Half(b.Low), Close = Half(b.Close) };
            }
        }

        UnixNanos end = other["BTC"][Cut - 1].EventTime.Add(TimeSpan.FromMinutes(1));
        using BacktestEngine a = Run(Market(40));
        using BacktestEngine b2 = Run(other);
        string[] first = Orders(a, end);

        Assert.NotEmpty(first);
        Assert.Equal(first, Orders(b2, end));
    }

    [Fact]
    public void A_crash_of_its_own_stops_the_coin_out_before_the_day_ends()
    {
        using BacktestEngine engine = Run(CrashedMarket(), c => c with { MaxDrawdown = 0.9m });
        Order exit = engine.Cache.Orders().Where(o => o.MarketKey == Key("UP")).MaxBy(o => o.CreatedTime)!;

        Assert.Equal(0m, Net(engine, "UP"));
        Assert.Equal(OrderSide.Sell, exit.Side);
        Assert.Equal(Origin.Add(TimeSpan.FromHours(4 * (Crash + 1))).Add(TimeSpan.FromSeconds(5)), exit.CreatedTime);
        Assert.True(Net(engine, "DOWN") < 0m);
    }

    [Fact]
    public void Drawdown_brake_flattens_everything()
    {
        using BacktestEngine engine = Run(CrashedMarket(), c => c with { MaxDrawdown = 0.02m });

        Assert.NotEmpty(engine.Cache.Orders());
        Assert.All(new[] { "BTC", "UP", "DOWN" }, name => Assert.Equal(0m, Net(engine, name)));
    }

    [Fact]
    public void A_coin_that_stops_trading_is_closed_at_its_last_price()
    {
        Dictionary<string, List<Bar>> market = Market(40);
        market["UP"].RemoveRange(30 * 6, market["UP"].Count - (30 * 6));

        using BacktestEngine engine = Run(market);

        Assert.Equal(0m, Net(engine, "UP"));
        Assert.True(Net(engine, "DOWN") < 0m);
    }

    [Fact]
    public void A_coin_that_stops_trading_during_the_day_is_closed_once_and_not_reopened()
    {
        Dictionary<string, List<Bar>> market = Market(40);
        market["UP"].RemoveRange((30 * 6) + 3, market["UP"].Count - (30 * 6) - 3);
        UnixNanos last = market["UP"][^1].EventTime;

        using BacktestEngine engine = Run(market);

        Order exit = Assert.Single(engine.Cache.Orders(), o => o.MarketKey == Key("UP") && o.CreatedTime > last.Add(TimeSpan.FromMinutes(1)));
        Assert.Equal(OrderSide.Sell, exit.Side);
        Assert.Equal(0m, Net(engine, "UP"));
    }

    [Theory]
    [InlineData("0.9", true)]
    [InlineData("0.02", false)]
    public void A_new_instance_restores_the_brake_and_the_stopped_coins(string limit, bool stopped)
    {
        Func<ResidualMomentumConfig, ResidualMomentumConfig> change = c => c with { MaxDrawdown = decimal.Parse(limit, CultureInfo.InvariantCulture) };
        using BacktestEngine first = Run(CrashedMarket(), change);
        IDictionary<string, byte[]> saved = Strategy(first).Save();

        using BacktestEngine second = Build(CrashedMarket(), change);
        ResidualMomentumStrategy fresh = Strategy(second);
        Assert.Equal((0m, 0L, ""), Book(fresh.Save()));
        second.Cache.SaveRuntimeModuleState(fresh.RuntimeModuleId, saved);
        fresh.Load();

        var (peak, pausedUntil, coins) = Book(fresh.Save());
        Assert.Equal(Book(saved), (peak, pausedUntil, coins));
        Assert.True(peak > 100_000m);
        Assert.Equal(stopped, pausedUntil == 0L);
        Assert.Equal(stopped ? Key("UP").ToString() : "", coins);
        if (!stopped)
        {
            Assert.True(pausedUntil > first.BacktestEnd!.Value.Value);
        }
    }

    [Fact]
    public void Closed_gate_keeps_the_book_flat()
    {
        using BacktestEngine engine = Run(Market(40), c => c with { MaxMeanRSquared = 0.01m });

        Assert.Empty(engine.Cache.Orders());
    }

    private static BacktestEngine Run(Dictionary<string, List<Bar>> market, Func<ResidualMomentumConfig, ResidualMomentumConfig>? change = null)
    {
        BacktestEngine engine = Build(market, change);
        engine.Run();
        return engine;
    }

    private static BacktestEngine Build(Dictionary<string, List<Bar>> market, Func<ResidualMomentumConfig, ResidualMomentumConfig>? change)
    {
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "test", StopOnRuntimeModuleFault = true });
        foreach (string name in market.Keys)
        {
            engine.AddInstrument(Perpetual(name));
        }

        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = new Venue("BINANCE"),
            AccountType = AccountType.Margin,
            OmsType = OmsType.Netting,
            StartingBalances = [new Money(100_000m, Currency.FromCode("USDT"))],
            DefaultLeverage = 5m,
        });
        engine.AddData(market.Values.SelectMany(b => b).Cast<IData>());

        ResidualMomentumConfig config = new()
        {
            StrategyId = new StrategyId("ResidualMomentum-001"),
            Btc = Series("BTC"),
            Coins = Coins.Select(Series).ToList(),
            LookbackDays = Lookback,
            EntryT = 1.5m,
            MaxMeanRSquared = 1m,
        };
        engine.AddStrategy(new ResidualMomentumStrategy(change?.Invoke(config) ?? config));
        return engine;
    }

    private static ResidualMomentumStrategy Strategy(BacktestEngine engine) => engine.ModuleHost.Strategies.OfType<ResidualMomentumStrategy>().Single();

    private static (decimal Peak, long PausedUntil, string Stopped) Book(IDictionary<string, byte[]> state)
    {
        using JsonDocument book = JsonDocument.Parse(state["book"]);
        JsonElement root = book.RootElement;
        return (root.GetProperty("Peak").GetDecimal(), root.GetProperty("PausedUntil").GetInt64(),
            string.Join(' ', root.GetProperty("Stopped").EnumerateArray().Select(c => c.GetString())));
    }

    /// <summary>BTC swings, UP gains 1% a day on top of 1.5 times BTC, DOWN loses 1% a day on top of BTC.</summary>
    private static Dictionary<string, List<Bar>> Market(int days)
    {
        decimal[] btc = [0.02m, -0.015m, 0.005m, -0.02m, 0.015m, -0.004m, 0.01m];
        decimal[] noise = [0.004m, -0.006m, 0.007m, -0.003m, -0.002m];
        return new Dictionary<string, List<Bar>>
        {
            ["BTC"] = Bars("BTC", days, d => btc[d % 7]),
            ["UP"] = Bars("UP", days, d => (1.5m * btc[d % 7]) + 0.01m + noise[d % 5]),
            ["DOWN"] = Bars("DOWN", days, d => btc[d % 7] - 0.01m + noise[(d + 2) % 5]),
        };
    }

    /// <summary>UP loses 60% inside one bar while BTC does nothing unusual.</summary>
    private static Dictionary<string, List<Bar>> CrashedMarket()
    {
        Dictionary<string, List<Bar>> market = Market(31);
        List<Bar> up = market["UP"];
        up[Crash] = up[Crash] with { Low = Scale(up[Crash].Low, 0.4m), Close = Scale(up[Crash].Close, 0.4m) };
        for (int i = Crash + 1; i < up.Count; i++)
        {
            Bar b = up[i];
            up[i] = b with { Open = Scale(b.Open, 0.4m), High = Scale(b.High, 0.4m), Low = Scale(b.Low, 0.4m), Close = Scale(b.Close, 0.4m) };
        }

        return market;
    }

    private static List<Bar> Bars(string name, int days, Func<int, decimal> dailyReturn)
    {
        List<Bar> bars = [];
        decimal close = 100m;
        for (int i = 0; i < days * 6; i++)
        {
            decimal open = close * Gap;
            close *= 1m + (dailyReturn(i / 6) / 6m);
            UnixNanos at = Origin.Add(TimeSpan.FromHours(4 * (i + 1)));
            bars.Add(new Bar(Series(name), P(open), P(Math.Max(open, close)), P(Math.Min(open, close)), P(close), new Quantity(1_000_000m, 3), at, at));
        }

        return bars;
    }

    private static string[] Orders(BacktestEngine engine, UnixNanos until) => engine.Cache.Orders()
        .Where(o => o.CreatedTime <= until)
        .Select(o => $"{o.CreatedTime} {o.MarketKey} {o.Side} {o.Quantity}")
        .Order(StringComparer.Ordinal)
        .ToArray();

    /// <summary>What was held just before the run ended. OnStop closes the rest at the final timestamp.</summary>
    private static decimal Net(BacktestEngine engine, string name) => engine.Cache.Orders()
        .Where(o => o.MarketKey == Key(name) && o.CreatedTime < engine.BacktestEnd)
        .Sum(o => o.IsBuy ? o.FilledQuantity.Value : -o.FilledQuantity.Value);

    private static Price P(decimal value) => new(value, 6);

    private static Price Scale(Price price, decimal by) => P(price.Value * by);

    private static Price Half(Price price) => Scale(price, 0.5m);

    private static MarketKey Key(string name) => new(new Symbol(name + "USDT"), new Venue("BINANCE"));

    private static CandleSeries Series(string name) => CandleSeries.Parse($"bx-candle:v2/BINANCE/{name}USDT/hour/4/last/provider");

    private static CryptoPerpetual Perpetual(string name) => new(new InstrumentSpec
    {
        Id = Key(name),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(name),
        QuoteCurrency = Currency.FromCode("USDT"),
        SettlementCurrency = Currency.FromCode("USDT"),
        PricePrecision = 6,
        SizePrecision = 3,
        PriceIncrement = new Price(0.000001m, 6),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
    });
}
