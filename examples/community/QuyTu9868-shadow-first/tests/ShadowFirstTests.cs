using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Community.ShadowFirst.Tests;

public sealed class ShadowFirstTests
{
    private static readonly Venue Sim = new("SIM");

    private static readonly CurrencyPair Btc = new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT"), Sim),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currencies.BTC,
        PricePrecision = 2,
        SizePrecision = 6,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.000001m, 6),
        MinQuantity = new Quantity(0.00001m, 6),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    // Channel periods 3 and 2, ATR 2, stop 2 ATR. Prices below are worked out by hand.
    private static readonly (decimal Open, decimal High, decimal Low, decimal Close)[] Path =
    [
        (100, 101, 99, 100), (100, 101, 99, 100), (100, 101, 99, 100),

        // Signal 1: close 104 above 101. Entry 104 + (106-104)/2 = 105, ATR 4, stop 97.
        (100, 106, 100, 104),

        // Low 96 reaches the stop at 97: the paper trade loses.
        (104, 104, 96, 98),
        (98, 99, 97, 98), (98, 99, 97, 98), (98, 99, 97, 98),

        // Signal 2: close 102 above 99. Entry 103, ATR 4.25, stop 94.5.
        (98, 104, 98, 102),
        (102, 120, 102, 118), (118, 121, 115, 120), (120, 121, 118, 119),

        // Close 113 below the 2-bar low of 115: exit at 113 + (112-113)/2 = 112.5, a winning paper trade.
        (119, 119, 112, 113),
        (113, 114, 112, 113), (113, 114, 112, 113), (113, 114, 112, 113),

        // Signal 3: close 118 above 114, right after a win.
        (113, 120, 113, 118),
    ];

    private static IReadOnlyList<FillReportRow> Run(int shadowLosses)
    {
        CandleSeries series = new(Btc.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        using BacktestEngine engine = new();
        engine.AddInstrument(Btc);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });

        UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
        engine.AddData(Path.Select((p, i) =>
        {
            UnixNanos ts = start.AddNanos(series.Spec.IntervalNanos * (i + 1));
            return (IData)new Bar(series, Btc.MakePrice(p.Open), Btc.MakePrice(p.High), Btc.MakePrice(p.Low),
                Btc.MakePrice(p.Close), Btc.MakeQuantity(1_000_000m), ts, ts);
        }));

        engine.AddStrategy(new ShadowFirst(new ShadowFirstConfig
        {
            StrategyId = new StrategyId("ShadowFirst-001"),
            MarketKey = Btc.Id,
            CandleSeries = series,
            EntryPeriod = 3,
            ExitPeriod = 2,
            AtrPeriod = 2,
            ShadowLosses = shadowLosses,
        }));
        engine.Run();

        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result.Fills;
    }

    private static decimal[] Prices(IEnumerable<FillReportRow> fills, OrderSide side) =>
        fills.Where(f => f.Side == side).Select(f => f.LastPx.Value).ToArray();

    [Fact]
    public void Without_the_filter_real_fills_match_the_paper_prices()
    {
        IReadOnlyList<FillReportRow> fills = Run(shadowLosses: 0);

        // Third buy: 118 + (120-118)/2 = 119, closed by the shutdown of the run.
        Assert.Equal([105m, 103m, 119m], Prices(fills, OrderSide.Buy));
        Assert.Equal([97m, 112.5m], Prices(fills, OrderSide.Sell).Take(2));
    }

    [Fact]
    public void After_one_paper_loss_only_the_next_signal_is_real()
    {
        IReadOnlyList<FillReportRow> fills = Run(shadowLosses: 1);

        // Signal 1 is skipped (no losses yet), signal 2 is taken, signal 3 is skipped (the win reset the count).
        Assert.Equal([103m], Prices(fills, OrderSide.Buy));
        Assert.Equal([112.5m], Prices(fills, OrderSide.Sell));

        // 1% of 100,000 over the 8.5 between entry and stop.
        Assert.Equal(1_000m / 8.5m, fills[0].LastQty.Value, 5);
    }

    [Fact]
    public void Too_few_paper_losses_send_no_order() => Assert.Empty(Run(shadowLosses: 2));
}
