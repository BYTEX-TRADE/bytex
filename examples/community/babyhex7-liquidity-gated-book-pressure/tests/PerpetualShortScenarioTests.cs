using Babyhex7.LiquidityGatedBookPressure;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Babyhex7.LiquidityGatedBookPressure.Tests;

// The short side on a USDT-margined perpetual (margin account), mirrored from the long scenarios.
//
// Minutes 0-6: a symmetric book around 10,000.0. From minute 7 the mid drops to 9,950.0 and the book turns ask-heavy,
// which breaks the 3-minute low with ask pressure, so the strategy signals short once.
//
// Parent: min(0.005 * 100000 / (0.004 * 9950), 0.5 * 100000 / 9950) = min(12.56..., 5.02512...) = 5.025 (step 0.001).
public sealed class PerpetualShortScenarioTests
{
    private const string PerpJson =
        """{"kind":"CryptoPerpetual","id":"bx-market:v2/BINANCE/BTCUSDT-PERP","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"swap","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":1,"sizePrecision":3,"priceIncrement":"0.1","sizeIncrement":"0.001","multiplier":"1","lotSize":"0.001","maxQuantity":"1000.000","minQuantity":"0.001","minNotional":"50.00000000 USDT","maxPrice":"4529764.0","minPrice":"556.8","marginInit":0.05,"marginMaint":0.025,"marginSource":"venueWideDefault","makerFee":0.0002,"takerFee":0.0005,"eventTime":0,"createdTime":0}""";

    private static readonly DateTimeOffset Start = new(2024, 1, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_gated_short_entry_is_sliced_against_the_visible_bids()
    {
        // After the drop: bids 9949.9 - 0.1k hold 1 each (10 visible), asks 9950.1 + 0.1k hold 300 each.
        // Child cap = min(within 1 bp of 9950, 25% of 10 visible = 2.5). Within 1 bp (down to 9949.005) the bids hold
        // more than 2.5, so every child is at most 2.5 and the 5.025 parent needs three of them.
        // Exit check for a short reads the asks: all ten levels (up to 9951.0) are within 5 bps and hold 3,000.
        // The depth gate is off: bids this thin against their earlier median would (rightly) refuse the breakout.
        BacktestResult result = Run(askSize: 300m, bidSize: 1m, depthQualityRatio: 0m);

        List<FillReportRow> sells = [.. result.Fills.Where(f => f.Side == OrderSide.Sell)];
        Assert.Equal(5.025m, sells.Sum(f => f.LastQty.Value));
        Assert.True(sells.Select(f => f.ClientOrderId).Distinct().Count() >= 3, "5.025 in children of at most 2.5 needs three orders");
        Assert.All(sells, f => Assert.True(f.LastQty.Value <= 2.5m, $"child fill {f.LastQty} is larger than the cap"));
        Assert.All(sells, f => Assert.True(f.LastPx.Value >= 9949.0m, $"child sold at {f.LastPx}, below the visible ladder"));
    }

    [Fact]
    public void A_short_is_refused_when_the_visible_asks_could_not_buy_it_back()
    {
        // Asks hold 0.3 a level: 3 visible within 5 bps, less than the 5.025 position. Bids hold 0.1 a level, so the
        // pressure is still on the ask side and the signal fires. Depth gate off: only the exit check can refuse.
        BacktestResult result = Run(askSize: 0.3m, bidSize: 0.1m, depthQualityRatio: 0m);

        Assert.Empty(result.Fills);
    }

    [Fact]
    public void Shorts_are_not_taken_unless_allowed()
    {
        BacktestResult result = Run(askSize: 300m, bidSize: 1m, depthQualityRatio: 0m, allowShort: false);

        Assert.Empty(result.Fills);
    }

    private static BacktestResult Run(decimal askSize, decimal bidSize, decimal depthQualityRatio, bool allowShort = true)
    {
        Instrument instrument = InstrumentJson.Deserialize(PerpJson);
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Venue,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BookType = BookType.L2,
        });
        engine.AddData(Books(instrument.Id, askSize, bidSize));
        engine.AddStrategy(new LiquidityGatedBookPressure(new LiquidityGatedBookPressureConfig
        {
            StrategyId = new StrategyId("LGBP-PERP-TEST"),
            MarketKey = instrument.Id,
            AllowShort = allowShort,
            WarmupMinutes = 5,
            BreakoutMinutes = 3,
            TrendMinutes = 0,
            VolMinutes = 3,
            PressureSmoothing = 1,
            DepthQualityRatio = depthQualityRatio,
            DepthWindowMinutes = 4,
        }));
        engine.Run();
        return engine.GetResult();
    }

    private static List<IData> Books(MarketKey market, decimal askSize, decimal bidSize)
    {
        List<IData> books = [];
        ulong sequence = 0;
        for (int second = 0; second < 8 * 60; second++)
        {
            bool after = second >= 7 * 60;
            decimal bestAsk = after ? 9950.1m : 10000.1m;
            decimal bestBid = after ? 9949.9m : 9999.9m;
            decimal asks = after ? askSize : 100m;
            decimal bids = after ? bidSize : 100m;
            List<BookLevel> askLevels = [];
            List<BookLevel> bidLevels = [];
            for (int k = 0; k < 10; k++)
            {
                askLevels.Add(new BookLevel(new Price(bestAsk + 0.1m * k, 1), new Quantity(asks, 3)));
                bidLevels.Add(new BookLevel(new Price(bestBid - 0.1m * k, 1), new Quantity(bids, 3)));
            }

            UnixNanos ts = UnixNanos.FromDateTimeOffset(Start.AddSeconds(second));
            books.Add(new OrderBookDepth(market, bidLevels, askLevels, RecordFlags.Snapshot, ++sequence, ts, ts));
        }

        return books;
    }
}
