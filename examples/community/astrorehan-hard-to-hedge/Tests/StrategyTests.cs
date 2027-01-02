using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Astrorehan.HardToHedge.Tests;

/// <summary>Runs the strategy in the Engine on made-up indexes that stay at 100. A test pushes the contract away from them in some minutes.</summary>
public sealed class StrategyTests
{
    private const int Push = 60;
    private static readonly SamplingRule _minutes = CandleSeries.Parse("bx-candle:v2/X/X/minute/1/last/provider").Spec;

    private static readonly HardToHedgeConfig _config = new()
    {
        StrategyId = new StrategyId("HARDTOHEDGE-001"),
        MedianMinutes = 30,
        MedianNeeded = 30,
        MaximumMinutes = 60,
        Position = 1_000m,
    };

    /// <summary>Price of the contract at the end of a minute and the units it traded in it. Without trades there is no candle.</summary>
    private delegate (decimal Price, decimal Volume) Market(int minute);

    private static Market Pushed(decimal price, int until, decimal volume = 1_000m) => minute => (minute >= Push && minute < until ? price : 100m, volume);

    private static List<(string Symbol, int Minute, decimal Size, decimal Price)> Fills(HardToHedgeConfig config, params Market[] markets) => Fills(config, minute => 100m, markets);

    private static List<(string Symbol, int Minute, decimal Size, decimal Price)> Fills(HardToHedgeConfig config, Func<int, decimal> index, params Market[] markets)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "hard-to-hedge-test" });
        foreach (string venue in new[] { "BINANCE", "INDEX" })
        {
            engine.AddVenue(new SimulatedVenueConfig
            {
                Venue = new Venue(venue),
                AccountType = AccountType.Margin,
                StartingBalances = venue == "INDEX" ? [] : [new Money(10_000m, Currencies.USDT)],
                DefaultLeverage = 10m,
            });
        }

        List<IData> data = [];
        for (int i = 0; i < markets.Length; i++)
        {
            CryptoPerpetual contract = Contract("BINANCE", $"C{i}USDT");
            CryptoPerpetual value = Contract("INDEX", $"C{i}USDT");
            engine.AddInstrument(contract);
            engine.AddInstrument(value);
            for (int minute = 1; minute <= 200; minute++)
            {
                (decimal close, decimal volume) = markets[i](minute);
                if (volume > 0m)
                {
                    data.Add(Candle(contract.Id, minute, markets[i](minute - 1).Price, close, volume));
                }

                if (index(minute) > 0m)
                {
                    data.Add(Candle(value.Id, minute, index(minute), index(minute), 0m));
                }
            }
        }

        engine.AddData(data.OrderBy(x => x.CreatedTime));
        engine.AddStrategy(new HardToHedgeStrategy(config));
        engine.Run();
        return [.. engine.GetResult().Fills
            .Select(x => (x.MarketKey.Symbol.Value, (int)(x.EventTime.Value / UnixNanos.NanosPerMinute), x.Side == OrderSide.Buy ? x.LastQty.Value : -x.LastQty.Value, x.LastPx.Value))
            .OrderBy(x => x.Item2).ThenBy(x => x.Item1, StringComparer.Ordinal)];
    }

    private static Bar Candle(MarketKey key, int endMinute, decimal open, decimal close, decimal volume)
    {
        UnixNanos end = new(endMinute * UnixNanos.NanosPerMinute);
        return new Bar(new CandleSeries(key, _minutes), P(open), P(Math.Max(open, close)), P(Math.Min(open, close)), P(close), new Quantity(volume, 3), end, end);
    }

    private static Price P(decimal value) => new(value, 2);

    private static CryptoPerpetual Contract(string venue, string symbol) => new(new InstrumentSpec
    {
        Id = MarketKey.Parse($"bx-market:v2/{venue}/{symbol}"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = 0.10m,
        MarginMaint = 0.05m,
    });

    [Theory]
    [InlineData(98, 1)]
    [InlineData(102, -1)]
    public void Takes_the_other_side_until_price_and_value_meet(int price, int side)
    {
        // Seen when minute 60 ends, filled at the opening price of the next candle, which ends at 61. Back to normal when minute 70 ends.
        decimal size = side * Math.Round(1_000m / price, 3, MidpointRounding.ToZero);
        Assert.Equal([("C0USDT", Push + 1, size, (decimal)price), ("C0USDT", 71, -size, 100m)], Fills(_config, Pushed(price, until: 70)));
    }

    [Fact]
    public void A_small_gap_opens_nothing() => Assert.Empty(Fills(_config, Pushed(99.1m, until: 70)));

    [Fact]
    public void A_contract_that_follows_its_index_opens_nothing() =>
        Assert.Empty(Fills(_config, minute => minute >= Push ? 90m : 100m, Pushed(90m, until: int.MaxValue)));

    [Fact]
    public void A_gap_that_has_become_normal_ends_the_trade_and_is_no_new_signal()
    {
        // The contract stays 2% away. The trade ends when half of the 30 minutes before have the new gap, and no other follows.
        var fills = Fills(_config, Pushed(98m, until: int.MaxValue));

        Assert.Equal(2, fills.Count);
        Assert.Equal(Push + 16, fills[^1].Minute, 2d);
    }

    [Fact]
    public void Time_ends_a_trade_and_a_gap_that_is_still_wide_opens_the_next()
    {
        var fills = Fills(_config with { MaximumMinutes = 5 }, Pushed(98m, until: 70));

        Assert.Equal([61, 66, 67, 71], fills.Select(x => x.Minute));
    }

    [Fact]
    public void Contracts_do_not_wait_for_each_other()
    {
        var fills = Fills(_config, Pushed(98m, until: 70), Pushed(103m, until: 65), Pushed(100m, until: 65));

        Assert.Equal([("C0USDT", 61), ("C1USDT", 61), ("C1USDT", 66), ("C0USDT", 71)], fills.Select(x => (x.Symbol, x.Minute)));
    }

    [Fact]
    public void A_position_filled_in_part_is_completed()
    {
        // A tenth of 40 units is 4 a minute, and about 10.2 are wanted.
        var fills = Fills(_config, minute => (minute is >= Push and < 70 ? 98m : 100m, 40m));

        Assert.Equal([4m, 4m, 2.204m, -4m, -4m, -2.204m], fills.Select(x => x.Size));
    }

    [Fact]
    public void An_opening_order_that_found_no_trade_is_cancelled_when_the_gap_is_gone()
    {
        // Nothing trades from minute 61 to 80, and at 62 the index has come down to the price.
        Assert.Empty(Fills(_config, minute => minute >= 62 ? 98m : 100m, minute => (minute >= Push ? 98m : 100m, minute is > Push and <= 80 ? 0m : 1_000m)));
    }

    [Fact]
    public void What_is_missing_of_a_position_is_not_bought_after_the_gap_is_gone()
    {
        // 4 of about 10.2 are bought in minute 61. Then nothing trades until 81, and at 63 the gap is gone.
        var fills = Fills(_config, minute => minute >= 63 ? 98m : 100m, minute => (minute >= Push ? 98m : 100m, minute is > 61 and <= 80 ? 0m : 40m));

        Assert.Equal([("C0USDT", 61, 4m, 98m), ("C0USDT", 81, -4m, 98m)], fills);
    }

    [Fact]
    public void Without_trades_it_waits_for_the_next_one()
    {
        // Nothing trades from minute 66 to 100. The price is back at 101, and only then the position can be closed.
        var fills = Fills(_config with { MaximumMinutes = 20 }, minute => (minute is >= Push and < 66 ? 98m : 100m, minute is > 65 and <= 100 ? 0m : 1_000m));

        Assert.Equal([61, 101], fills.Select(x => x.Minute));
        Assert.Equal(0m, fills.Sum(x => x.Size));
    }

    [Fact]
    public void Without_a_value_of_the_index_nothing_opens()
    {
        Assert.Empty(Fills(_config, minute => minute is >= Push and < 70 ? 0m : 100m, Pushed(98m, until: 70)));
        Assert.Empty(Fills(_config with { StaleMinutes = 0 }, minute => 100m, minute => (minute is >= Push and < 70 ? 98m : 100m, minute is >= Push and < 70 ? 0m : 1_000m)));
    }

    [Fact]
    public void Nothing_opens_on_the_last_day_of_a_contract()
    {
        var fills = Fills(_config with { LastDays = ["C0USDT 1970-01-01", "C1USDT 1970-01-02"] }, Pushed(98m, until: 70), Pushed(98m, until: 70));

        Assert.Equal(["C1USDT", "C1USDT"], fills.Select(x => x.Symbol));
    }

    [Fact]
    public void Rewriting_the_future_changes_no_earlier_fill()
    {
        static Market Wave(int rewriteFrom) => minute => (100m + Math.Round((decimal)(4d * Math.Sin(minute * (minute < rewriteFrom ? 0.31 : 0.47))), 2), 1_000m);
        const int Cut = 120;

        var known = Fills(_config, Wave(int.MaxValue));
        var rewritten = Fills(_config, Wave(Cut));

        // A fill at the end of minute 120 was decided at 119 and has the price of 119.
        Assert.True(known.Count(x => x.Minute <= Cut) > 4);
        Assert.Equal(known.Where(x => x.Minute <= Cut), rewritten.Where(x => x.Minute <= Cut));
        Assert.NotEqual(known, rewritten);
    }
}
