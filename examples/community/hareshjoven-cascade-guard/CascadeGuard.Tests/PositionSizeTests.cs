using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using StressReplay;

namespace CascadeGuard.Tests;

/// <summary>The example document on hand-written bars: a climb, a dip that sets up the entry, then a fall through the stop.</summary>
public class PositionSizeTests
{
    private const decimal Balance = Replay.StartingBalance;

    [Theory]
    [InlineData(1, 2, 0.50)]  // the document's own settings
    [InlineData(1, 4, 0.25)]  // a stop twice as far away buys half the position
    [InlineData(0.5, 2, 0.25)]
    [InlineData(2, 1, 0.95)]  // would be twice the balance; the ceiling holds it at 95%
    public void The_stop_sets_the_size(double riskPercent, double stopPercent, double shareOfBalance)
    {
        BacktestResult result = Run((decimal)riskPercent, (decimal)stopPercent);

        FillReportRow entry = result.Fills[0];
        decimal bought = result.Fills.TakeWhile(f => f.Side == OrderSide.Buy).Sum(f => f.LastQty.Value * f.LastPx.Value);
        Assert.Equal(OrderSide.Buy, entry.Side);
        Assert.InRange(bought / Balance, (decimal)shareOfBalance - 0.001m, (decimal)shareOfBalance + 0.001m);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(1, 4)]
    [InlineData(0.5, 2)]
    public void A_stop_out_costs_the_chosen_share_of_the_balance_before_fees(double riskPercent, double stopPercent)
    {
        BacktestResult result = Run((decimal)riskPercent, (decimal)stopPercent);

        decimal cash = result.Fills.Sum(f => (f.Side == OrderSide.Buy ? -1m : 1m) * f.LastQty.Value * f.LastPx.Value);
        Assert.Equal(0m, result.Fills.Sum(f => (f.Side == OrderSide.Buy ? 1m : -1m) * f.LastQty.Value));
        Assert.InRange(-cash / Balance * 100m, (decimal)riskPercent * 0.99m, (decimal)riskPercent * 1.01m);
    }

    private static BacktestResult Run(decimal riskPercent, decimal stopPercent)
    {
        List<decimal> closes = [100_000m];
        void Step(decimal change) => closes.Add(closes[^1] + change);
        for (int i = 0; i < 900; i++)
        {
            Step(i % 2 == 0 ? 30m : -10m);
        }

        for (int i = 0; i < 14; i++)
        {
            Step(-50m);
        }

        for (int i = 0; i < 6; i++)
        {
            Step(40m);
        }

        Step(-8_000m);
        for (int i = 0; i < 5; i++)
        {
            Step(0m);
        }

        CryptoPerpetual market = Market();
        CandleSeries series = MarketHistory.SeriesFor(market.Id, 5);
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Bar[] bars = [.. closes.Skip(1).Select((close, i) =>
        {
            decimal open = closes[i];
            UnixNanos at = UnixNanos.FromDateTimeOffset(start.AddMinutes(5 * (i + 1)));
            return new Bar(series, market.MakePrice(open), market.MakePrice(Math.Max(open, close)), market.MakePrice(Math.Min(open, close)), market.MakePrice(close), market.MakeQuantity(1000m), at, at);
        })];
        UnixNanos first = UnixNanos.FromDateTimeOffset(start);
        MarketHistory history = new(market, series, bars, [new FundingRateUpdate(market.Id, 0m, null, first, first)]);

        return Replay.Run(CascadeGuardPlugin.ExampleDocumentJson(), history, new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["riskPercent"] = riskPercent,
            ["stopPercent"] = stopPercent,
            ["targetPercent"] = 10m, // out of the way: every run ends at the stop
        }).Result;
    }

    private static CryptoPerpetual Market() => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol("BTCUSDT-PERP"), new Venue("BYBIT")),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currencies.BTC,
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 1,
        SizePrecision = 3,
        PriceIncrement = new Price(0.1m, 1),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MarginInit = 1m,
        MarginMaint = 0.005m,
        MakerFee = 0m,
        TakerFee = 0m,
    });
}
