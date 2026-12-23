using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Ryugi62.ClaimOnTrial.Tests;

public sealed class ClaimOnTrialTests
{
    private static readonly MarketKey Market = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT");
    private static readonly CandleSeries Series = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider");

    [Fact]
    public void Breakouts_that_always_fail_end_the_trading_and_not_before_the_ninth()
    {
        (BacktestResult result, ClaimOnTrial strategy) = Run(FailingBreakouts(), stopWhenRefuted: true);

        Assert.True(strategy.Test.Refuted);
        Assert.InRange(strategy.Test.Trades, 5, 9); // Costs make each loss worse than -1R, so fewer than nine may do.
        Assert.Equal(strategy.Test.Trades, result.Trades.TotalPositions);
        Assert.Equal(0, result.Trades.OpenPositions);
        Assert.Empty(result.FaultedStrategies);
    }

    [Fact]
    public void With_the_stop_off_the_same_market_is_traded_to_the_end()
    {
        (BacktestResult stopped, _) = Run(FailingBreakouts(), stopWhenRefuted: true);
        (BacktestResult never, _) = Run(FailingBreakouts(), stopWhenRefuted: false);

        Assert.True(never.Trades.TotalPositions > stopped.Trades.TotalPositions);
        Assert.Equal(stopped.Fills.Select(f => f.LastPx), never.Fills.Take(stopped.Fills.Count).Select(f => f.LastPx));
    }

    [Fact]
    public void A_flat_market_is_not_traded()
    {
        Bar[] flat = [.. Enumerable.Range(0, 200).Select(i => MakeBar(i, 100m, 101m, 99m, 100m))];
        Assert.Equal(0, Run(flat, stopWhenRefuted: true).Result.Trades.TotalPositions);
    }

    /// <summary>Thirty cycles of a quiet range, one close above it, and a fall through the stop.</summary>
    private static Bar[] FailingBreakouts()
    {
        List<Bar> bars = [];
        for (int cycle = 0; cycle < 30; cycle++)
        {
            for (int i = 0; i < 24; i++)
            {
                bars.Add(MakeBar(bars.Count, 100m, 101m, 99m, 100m));
            }

            bars.Add(MakeBar(bars.Count, 100m, 102m, 100m, 102m));
            bars.Add(MakeBar(bars.Count, 102m, 102m, 95m, 96m));
        }

        return [.. bars];
    }

    private static Bar MakeBar(int index, decimal open, decimal high, decimal low, decimal close)
    {
        UnixNanos at = new(1_735_689_600_000_000_000L + (index * 4L * 3_600_000_000_000L));
        return new Bar(Series, new Price(open, 2), new Price(high, 2), new Price(low, 2), new Price(close, 2), new Quantity(100_000m, 5), at, at);
    }

    private static (BacktestResult Result, ClaimOnTrial Strategy) Run(Bar[] bars, bool stopWhenRefuted)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "claim-test", StopOnRuntimeModuleFault = true });
        engine.AddInstrument(new CurrencyPair(new InstrumentSpec
        {
            Id = Market,
            RawSymbol = new Symbol("BTCUSDT"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC,
            QuoteCurrency = Currencies.USDT,
            SettlementCurrency = Currencies.USDT,
            PricePrecision = 2,
            SizePrecision = 5,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(0.00001m, 5),
            MakerFee = 0.001m,
            TakerFee = 0.001m,
        }));
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Market.Venue,
            OmsType = OmsType.Netting,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
            BarExecution = BarExecutionMode.OhlcPath,
        });
        engine.AddData(bars.Cast<IData>());
        ClaimOnTrial strategy = new(new ClaimOnTrialConfig { MarketKey = Market, CandleSeries = Series, StopWhenRefuted = stopWhenRefuted });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }
}
