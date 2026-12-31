using Babyhex7.LiquidityGatedBookPressure;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Babyhex7.LiquidityGatedBookPressure.Tests;

// End-to-end through the backtest engine's public API with scripted one-second books.
//
// Minutes 0-6: a symmetric book around 100.00 (imbalance 0). From minute 7 the mid jumps to 100.50 and the book turns
// bid-heavy, which breaks the 3-minute high with pressure, so the strategy signals once.
//
// With 100,000 USDT, a 40 bps minimum stop and a 50% notional cap, the parent is
// min(0.005 * 100000 / (0.004 * 100.50), 0.5 * 100000 / 100.50) = min(1243.78, 497.51243...) = 497.51243 (size step 1e-5).
public sealed class StrategyScenarioTests
{
    private const string InstrumentJsonText =
        """{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/BTCUSDT","rawSymbol":"BTCUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":5,"priceIncrement":"0.01","sizeIncrement":"0.00001","multiplier":"1","lotSize":"0.00001","minQuantity":"0.00001","marginInit":0,"marginMaint":0,"marginSource":"unrecorded","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}""";

    private static readonly DateTimeOffset Start = new(2024, 1, 1, 10, 0, 0, TimeSpan.Zero);

    private const decimal Parent = 497.51243m;

    [Fact]
    public void A_gated_entry_is_sliced_so_no_child_walks_past_the_slippage_bound()
    {
        // After the breakout: asks 100.51 + 0.01k, 100 each; bids 100.49 - 0.01k, 300 each.
        // Child cap = min(quantity within 1 bp of 100.50, 25% of 1000 visible).
        // Within 1 bp: bound 100.51005; level 100.51 whole (100), then x = (100.51005 * 100 - 10051) / (100.52 - 100.51005)
        // = 0.005 / 0.00995 = 0.50251..., so a child is at most 100.50251 and never reaches 100.53.
        BacktestResult result = Run(ExecutionMode.LiquidityGated, askSize: 100m, bidSize: 300m);

        List<FillReportRow> buys = [.. result.Fills.Where(f => f.Side == OrderSide.Buy)];
        Assert.Equal(Parent, buys.Sum(f => f.LastQty.Value));
        Assert.True(buys.Select(f => f.ClientOrderId).Distinct().Count() >= 5, "a 497.5 parent in children of at most 100.5 needs at least five orders");
        Assert.All(buys, f => Assert.True(f.LastQty.Value <= 100.50252m, $"child fill {f.LastQty} is larger than the cap"));
        Assert.All(buys, f => Assert.True(f.LastPx.Value <= 100.52m, $"child paid {f.LastPx}, past the second level"));
    }

    [Fact]
    public void An_entry_is_refused_when_the_visible_bids_could_not_take_the_position_back()
    {
        // Bids 30 a level: within 5 bps of 100.50 (down to 100.44975) there are 100.49..100.45 = 150, less than 497.5.
        // Asks are thinner still (10 a level), so pressure is bid-side and the signal itself fires. The depth gate is
        // off here so that the exit-liquidity check is the only thing that can refuse.
        BacktestResult result = Run(ExecutionMode.LiquidityGated, askSize: 10m, bidSize: 30m, depthQualityRatio: 0m);

        Assert.DoesNotContain(result.Fills, f => f.Side == OrderSide.Buy);
    }

    [Fact]
    public void A_breakout_on_a_thin_ask_side_is_not_traded_even_with_strong_pressure()
    {
        // Before the breakout every ask level holds 100, so the median visible ask notional is about 100,000 USDT.
        // After it the asks hold 10 a level (about 10,000), a tenth of the median and below the 0.5 ratio. Bids hold
        // 300 a level, so pressure is strong and the exit check would pass: only the depth gate refuses.
        BacktestResult result = Run(ExecutionMode.LiquidityGated, askSize: 10m, bidSize: 300m, depthQualityRatio: 0.5m);
        Assert.DoesNotContain(result.Fills, f => f.Side == OrderSide.Buy);

        // Control: the same books with the gate off do trade, so the refusal above is the gate's.
        BacktestResult ungated = Run(ExecutionMode.LiquidityGated, askSize: 10m, bidSize: 300m, depthQualityRatio: 0m);
        Assert.Contains(ungated.Fills, f => f.Side == OrderSide.Buy);
    }

    [Fact]
    public void The_naive_control_sends_the_whole_parent_as_one_order()
    {
        BacktestResult result = Run(ExecutionMode.Naive, askSize: 100m, bidSize: 300m);

        List<FillReportRow> buys = [.. result.Fills.Where(f => f.Side == OrderSide.Buy)];
        Assert.Single(buys.Select(f => f.ClientOrderId).Distinct());
        Assert.Equal(Parent, buys.Sum(f => f.LastQty.Value));
    }

    private static BacktestResult Run(ExecutionMode mode, decimal askSize, decimal bidSize, decimal depthQualityRatio = 0.5m)
    {
        Instrument instrument = InstrumentJson.Deserialize(InstrumentJsonText);
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = instrument.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BookType = BookType.L2,
        });
        engine.AddData(Books(instrument.Id, askSize, bidSize));
        engine.AddStrategy(new LiquidityGatedBookPressure(new LiquidityGatedBookPressureConfig
        {
            StrategyId = new StrategyId("LGBP-TEST"),
            MarketKey = instrument.Id,
            Execution = mode,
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
            decimal bestAsk = after ? 100.51m : 100.01m;
            decimal bestBid = after ? 100.49m : 99.99m;
            decimal asks = after ? askSize : 100m;
            decimal bids = after ? bidSize : 100m;
            List<BookLevel> askLevels = [];
            List<BookLevel> bidLevels = [];
            for (int k = 0; k < 10; k++)
            {
                askLevels.Add(new BookLevel(new Price(bestAsk + 0.01m * k, 2), new Quantity(asks, 5)));
                bidLevels.Add(new BookLevel(new Price(bestBid - 0.01m * k, 2), new Quantity(bids, 5)));
            }

            UnixNanos ts = UnixNanos.FromDateTimeOffset(Start.AddSeconds(second));
            books.Add(new OrderBookDepth(market, bidLevels, askLevels, RecordFlags.Snapshot, ++sequence, ts, ts));
        }

        return books;
    }
}
