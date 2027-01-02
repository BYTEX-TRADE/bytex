using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Sireadell.PokerRegret.Tool;

namespace Sireadell.PokerRegret.Tests;

/// <summary>Hourly candles written by hand for both coins, and a run over them.</summary>
internal static class Market
{
    public static readonly CurrencyPair Btc = Binance.Pair("BTCUSDT");
    public static readonly CurrencyPair Eth = Binance.Pair("ETHUSDT");
    public static readonly CandleSeries BtcCandles = Sample.Series(Btc);
    public static readonly CandleSeries EthCandles = Sample.Series(Eth);

    /// <summary>The end of an hour, 1 to 24, of a day counted from 1.</summary>
    public static long At(int day, int hour) => Sample.Start + ((((day - 1) * 24L) + hour) * Sample.HourNanos);

    /// <summary>
    /// Each day moves from the last close to its own within its first hour and then stands still. An order sent at a day
    /// end therefore fills at the close it was decided on.
    /// </summary>
    public static List<Bar> Days(params (decimal Btc, decimal Eth)[] closes)
    {
        List<Bar> bars = [];
        (decimal Btc, decimal Eth) before = closes[0];
        for (int day = 1; day <= closes.Length; day++)
        {
            (decimal Btc, decimal Eth) now = closes[day - 1];
            for (int hour = 1; hour <= 24; hour++)
            {
                bars.Add(Make(Btc, BtcCandles, At(day, hour), hour == 1 ? before.Btc : now.Btc, now.Btc));
                bars.Add(Make(Eth, EthCandles, At(day, hour), hour == 1 ? before.Eth : now.Eth, now.Eth));
            }

            before = now;
        }

        return bars;
    }

    public static Bar Make(CurrencyPair pair, CandleSeries series, long at, decimal open, decimal close, decimal volume = 1_000_000m) => new(
        series, pair.MakePrice(open), pair.MakePrice(Math.Max(open, close)), pair.MakePrice(Math.Min(open, close)), pair.MakePrice(close),
        pair.MakeQuantity(volume), new UnixNanos(at), new UnixNanos(at));

    public static PokerRegretConfig Config(HoldingRule rule = HoldingRule.Regret) => new()
    {
        StrategyId = new StrategyId("PokerRegret-T"),
        BtcMarket = Btc.Id,
        BtcCandles = BtcCandles,
        EthMarket = Eth.Id,
        EthCandles = EthCandles,
        Rule = rule,
        MixBtc = rule == HoldingRule.ConstantMix ? 0.25m : 0m,
        MixEth = rule == HoldingRule.ConstantMix ? 0.20m : 0m,
    };

    public static BacktestEngine Engine(IEnumerable<Bar> bars, PokerRegretStrategy strategy)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(Btc);
        engine.AddInstrument(Eth);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Btc.Id.Venue,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(strategy);
        return engine;
    }

    public static BacktestResult Run(IEnumerable<Bar> bars, PokerRegretConfig? config = null)
    {
        using BacktestEngine engine = Engine(bars, new PokerRegretStrategy(config ?? Config()));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    public static string Print(BacktestResult result) =>
        string.Join('|', result.Fills.Select(f => $"{f.EventTime.Value}:{f.MarketKey}:{f.Side}:{f.LastQty}:{f.LastPx}"));

    /// <summary>The two generated series as one, in time order.</summary>
    public static List<Bar> Generated(int days, int seed)
    {
        (IReadOnlyList<Bar> btc, IReadOnlyList<Bar> eth) = Sample.Candles(days, seed);
        return [.. btc.Zip(eth).SelectMany(p => new[] { p.First, p.Second })];
    }
}
