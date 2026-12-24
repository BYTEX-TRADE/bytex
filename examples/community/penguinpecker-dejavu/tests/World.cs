using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;

namespace Penguinpecker.Dejavu.Tests;

/// <summary>
/// A made-up market in which a test says what each exchange pays, what each coin does and where the crowd stands, and the real
/// engine runs the real strategy on it. The strategy waits sixty days for prices, so day 60 is the first on which it trades.
/// </summary>
internal sealed class World
{
    public static readonly DateTimeOffset Start = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public static readonly string[] Coins = ["BTC", "ETH", "SOL", "XRP", "DOGE", "BNB", "AVAX", "LINK", "AAA", "BBB", "CCC", "DDD"];
    public static readonly string[] Venues = ["BINANCE", "BYBIT", "KUCOIN", "HYPERLIQUID"];

    public int Days { get; init; } = 80;

    /// <summary>Yearly funding of a coin's perpetual on an exchange, on a day.</summary>
    public Func<string, string, int, double> Funding { get; init; } = (_, _, _) => 0;

    /// <summary>What a price is multiplied by on top of its own small noise, on a day.</summary>
    public Func<string, int, double> Drift { get; init; } = (_, _) => 1;

    /// <summary>Accounts long for each one short, on a day.</summary>
    public Func<string, int, double> Crowd { get; init; } = (coin, _) => 1 + (Array.IndexOf(Coins, coin) * 0.2);

    /// <summary>The day a coin's perpetual stops trading, if it does.</summary>
    public Func<string, int> Dies { get; init; } = _ => int.MaxValue;

    public double Dvol { get; init; } = 40;

    public DejavuConfig Config { get; init; } = new();

    public BacktestResult Run() => Run(out _);

    public BacktestResult Run(out Dejavu strategy)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "world", StopOnRuntimeModuleFault = true });
        foreach (string venue in Venues)
        {
            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = new Venue(venue),
                AccountType = AccountType.Margin,
                StartingBalances = [new Money(venue == Markets.Hub ? 700_000m : 100_000m, Currencies.USDT)],
                DefaultLeverage = 3m,
                Modules = [new Treasury()],
            });
        }

        List<IData> data = [];
        foreach (string coin in Coins)
        {
            Trade(engine, data, Markets.Perpetual(Markets.Hub, coin), coin, 0.0005m);
            for (int day = 1; day <= Days; day++)
            {
                data.Add(Markets.Bar(Markets.Crowd(coin), Day(day), (decimal)Crowd(coin, day), (decimal)Crowd(coin, day), (decimal)Crowd(coin, day), 1m));
            }

            engine.AddInstrument(Markets.Reading(Markets.Crowd(coin)));
        }

        foreach (string coin in new DejavuConfig().RouterCoins)
        {
            Trade(engine, data, Markets.Spot(coin), coin, 0.001m);
            foreach (string venue in Venues.Skip(1))
            {
                Trade(engine, data, Markets.Perpetual(venue, coin), coin, 0.0005m);
            }
        }

        engine.AddInstrument(Markets.Reading(Markets.Dvol));
        data.AddRange(Enumerable.Range(1, Days).Select(day => (IData)Markets.Bar(Markets.Dvol, Day(day), (decimal)Dvol, (decimal)Dvol, (decimal)Dvol, 1m)));
        engine.AddData(data);
        strategy = new Dejavu(Config with { StrategyId = new StrategyId("Dejavu-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    /// <summary>What is held at the end of a day, by market.</summary>
    public static Dictionary<MarketKey, decimal> Held(BacktestResult result, int day) => result.Fills
        .Where(f => f.EventTime < At(day + 1))
        .GroupBy(f => f.MarketKey)
        .ToDictionary(g => g.Key, g => g.Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value));

    public static UnixNanos At(int day) => UnixNanos.FromMilliseconds(Day(day));

    public decimal Price(string coin, int slot)
    {
        Random noise = new((Array.IndexOf(Coins, coin) * 100_003) + slot);
        double common = Math.Sin(slot / 5.0) * 0.03;
        return (decimal)((10 + Array.IndexOf(Coins, coin)) * (1 + common + ((noise.NextDouble() - 0.5) * 0.02)) * Drift(coin, slot / 3));
    }

    public static Instrument Describe(MarketKey market, string coin, decimal fee)
    {
        bool perpetual = Markets.IsPerpetual(market);
        InstrumentSpec spec = new()
        {
            Id = market,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = perpetual ? InstrumentClass.Swap : InstrumentClass.Spot,
            BaseCurrency = new Currency(coin, 8, 0, coin, CurrencyType.Crypto),
            QuoteCurrency = Currencies.USDT,
            PricePrecision = 6,
            PriceIncrement = new Price(0.000001m, 6),
            SizePrecision = 3,
            SizeIncrement = new Quantity(0.001m, 3),
            MarginInit = perpetual ? 0.02m : 1m,
            MarginMaint = perpetual ? 0.01m : 0m,
            MakerFee = fee,
            TakerFee = fee,
        };
        return perpetual ? new CryptoPerpetual(spec) : new CurrencyPair(spec);
    }

    private static long Day(int day) => Start.AddDays(day).ToUnixTimeMilliseconds();

    private void Trade(BacktestEngine engine, List<IData> data, MarketKey market, string coin, decimal fee)
    {
        bool perpetual = Markets.IsPerpetual(market);
        Instrument instrument = Describe(market, coin, fee);
        engine.AddInstrument(instrument);
        engine.AddInstrument(Markets.Reading(Markets.Closes(market)));
        for (int slot = 0; slot <= Days * 3; slot++)
        {
            if (perpetual && slot >= (long)Dies(coin) * 3)
            {
                break;
            }

            decimal price = Price(coin, slot);
            long time = Start.ToUnixTimeMilliseconds() + (slot * Markets.SlotMilliseconds);
            UnixNanos now = UnixNanos.FromMilliseconds(time);
            Quantity size = instrument.MakeQuantity(perpetual && slot >= ((long)Dies(coin) * 3) - 3 ? 1m : 10_000_000m); // hardly anybody is left on a contract's last day
            data.Add(new QuoteTick(market, instrument.MakePrice(price * 0.9999m), instrument.MakePrice(price * 1.0001m), size, size, now, now));
            data.Add(Markets.Bar(Markets.Closes(market), time, price, price, price, 1_000_000_000m));
            if (perpetual)
            {
                data.Add(new FundingRateUpdate(market, (decimal)(Funding(market.Venue.Value, coin, slot / 3) / 365 / 3), null, now, now));
            }
        }
    }
}
