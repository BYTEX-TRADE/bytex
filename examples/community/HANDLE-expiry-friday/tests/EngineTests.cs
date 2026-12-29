using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Community.ExpiryFriday.Tests;

/// <summary>The strategy inside the real engine, on a price that rises every hour, so the trend is always up.</summary>
public sealed class EngineTests
{
    private static readonly MarketKey Market = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT");
    private static readonly CandleSeries Hourly = CandleSeries.Parse("bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider");

    private static List<(OrderSide Side, string Time)> Run(int hoursBefore, DateTimeOffset? tradeFrom = null)
    {
        CurrencyPair spot = new(new InstrumentSpec
        {
            Id = Market,
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = Currencies.BTC,
            PricePrecision = 2,
            SizePrecision = 5,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.00001m, 5),
            TakerFee = 0.001m,
            MakerFee = 0.001m,
        });
        List<IData> bars = [];
        DateTimeOffset start = new(2024, 3, 1, 0, 0, 0, TimeSpan.Zero);
        for (int i = 1; i <= 31 * 24; i++)
        {
            UnixNanos end = UnixNanos.FromDateTimeOffset(start.AddHours(i));
            decimal open = 100m + (i * 0.1m);
            bars.Add(new Bar(Hourly, spot.MakePrice(open), spot.MakePrice(open + 0.1m), spot.MakePrice(open), spot.MakePrice(open + 0.1m), spot.MakeQuantity(100_000m), end, end));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "expiry-friday-test" });
        engine.AddInstrument(spot);
        engine.AddVenue(new SimulatedVenueConfig { Venue = Market.Venue, StartingBalances = [new Money(10_000m, Currencies.USDT)] });
        engine.AddData(bars);
        engine.AddStrategy(new ExpiryFridayStrategy(new ExpiryFridayConfig
        {
            StrategyId = new StrategyId("ExpiryFriday-001"),
            MarketKey = Market,
            CandleSeries = Hourly,
            TrendDays = 3,
            HoursBefore = hoursBefore,
            TradeFrom = tradeFrom,
        }));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return [.. result.Fills.Select(f => (f.Side, f.EventTime.ToDateTimeOffset().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)))];
    }

    // Three daily closes are known at 00:00 on 4 March. The March 2024 expiry is Friday the 29th at 08:00, so the
    // window opens on Wednesday the 27th at 08:00. An order is sent at an hourly close, filled at the next candle's
    // open and stamped when that candle ends, one hour later.
    [Fact]
    public void Sells_48_hours_before_the_expiry_and_buys_back_at_it() =>
        Assert.Equal([(OrderSide.Buy, "03-04 01:00"), (OrderSide.Sell, "03-27 09:00"), (OrderSide.Buy, "03-29 09:00")], Run(48));

    [Fact]
    public void Without_the_calendar_it_never_sells() =>
        Assert.Equal([(OrderSide.Buy, "03-04 01:00")], Run(0));

    [Fact]
    public void Sends_nothing_before_the_trading_start() =>
        Assert.Equal([(OrderSide.Buy, "03-10 01:00")], Run(0, new DateTimeOffset(2024, 3, 10, 0, 0, 0, TimeSpan.Zero)));
}
