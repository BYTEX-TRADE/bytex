using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

// Why: an end-to-end run whose every trade can be derived on paper. EMA(1) is the close itself and EMA(3) has
// alpha = 2 / (3 + 1) = 0.5, seeded with the first close, ready after three bars. Trade size 2 BTC, spot, 0.2 % taker.
//
//  bar  close   EMA(3)          signal
//   1   100.0   100             -
//   2    98.0    99             -
//   3    96.0    97.5           ready; close < EMA, flat: nothing
// A market order sent on the close pays halfway from that close to the adverse wick. Each bar overshoots
// its body by 0.50, so a buy pays 0.25 through the close when the close is the high of the body, and a sell
// receives 0.25 through the close when the close is the low of the body. The last sell is the flatten on a
// bar whose low is two points below the close, so that sell fills 1.00 below the close.
//
//   4    99.0    98.25          close > EMA, flat       -> BUY  2 @  99.25   fee 0.397
//   5   103.0   100.625         long: hold
//   6   106.0   103.3125        long: hold
//   7   102.0   102.65625       close < EMA, long       -> SELL 2 @ 101.75   fee 0.407   trade P&L +5 - 0.804 = +4.196
//   8   101.0   101.828125      close < EMA, flat: nothing
//   9   104.0   102.9140625     close > EMA, flat       -> BUY  2 @ 104.25   fee 0.417
//  10   100.0   101.45703125    close < EMA, long       -> SELL 2 @  99.75   fee 0.399   trade P&L -9 - 0.816 = -9.816
//  11   100.5   100.978515625   close < EMA, flat: nothing
//  12   102.0   101.4892578125  close > EMA, flat       -> BUY  2 @ 102.25   fee 0.409
//  end of run: the strategy flattens on stop         -> SELL 2 @ 101.00   fee 0.404   trade P&L -2.5 - 0.813 = -3.313
//
// Final USDT = 10 000 + 5 - 9 - 2.5 - (0.804 + 0.816 + 0.813) = 9 991.067, BTC = 0.
public sealed class GoldenEmaCrossBacktestTests
{
    public static readonly decimal[] Closes = [100.0m, 98.0m, 96.0m, 99.0m, 103.0m, 106.0m, 102.0m, 101.0m, 104.0m, 100.0m, 100.5m, 102.0m];

    /// <summary>Minute bars that open at the previous close and overshoot the body by 0.50 on both sides.</summary>
    public static List<Bar> Bars(Instrument instrument)
    {
        List<Bar> bars = new();
        decimal previous = Closes[0];
        for (int i = 0; i < Closes.Length; i++)
        {
            decimal close = Closes[i];
            bars.Add(Scripted.Bar(instrument, (i + 1) * 60_000L, previous, Math.Max(previous, close) + 0.5m, Math.Min(previous, close) - 0.5m, close));
            previous = close;
        }

        return bars;
    }

    private static BacktestEngine RunGolden(decimal tradeSize = 2m)
    {
        CurrencyPair spot = TestInstruments.Spot();
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "golden" });
        engine.AddInstrument(spot);
        engine.AddVenue(new SimulatedVenueConfig { Venue = TestInstruments.Sim, StartingBalances = [new Money(10_000m, Currencies.USDT)] });
        engine.AddData(Bars(spot).Cast<IData>());
        engine.AddStrategy(new EmaCrossStrategy(new EmaCrossStrategyConfig
        {
            StrategyId = new Core.Model.Identifiers.StrategyId("Ema-001"),
            MarketKey = spot.Id,
            CandleSeries = Scripted.MinuteBars(spot),
            TradeSize = tradeSize,
        }));
        engine.Run();
        return engine;
    }

    [Fact]
    public void Strategy_trades_on_the_hand_derived_bars_inside_the_candle()
    {
        using BacktestEngine engine = RunGolden();

        IReadOnlyList<FillReportRow> fills = engine.GetResult().Fills;

        Assert.Equal(
            [
                (OrderSide.Buy, 99.25m, Scripted.Ms(4 * 60_000)),
                (OrderSide.Sell, 101.75m, Scripted.Ms(7 * 60_000)),
                (OrderSide.Buy, 104.25m, Scripted.Ms(9 * 60_000)),
                (OrderSide.Sell, 99.75m, Scripted.Ms(10 * 60_000)),
                (OrderSide.Buy, 102.25m, Scripted.Ms(12 * 60_000)),
                (OrderSide.Sell, 101.00m, Scripted.Ms(12 * 60_000)),
            ],
            fills.Select(f => (f.Side, f.LastPx.Value, f.EventTime)));
        Assert.All(fills, f => Assert.Equal(new Quantity(2m, 3), f.LastQty));
        Assert.All(fills, f => Assert.Equal(LiquiditySide.Taker, f.LiquiditySide));
    }

    [Fact]
    public void Every_fill_is_charged_the_taker_fee_on_its_own_notional()
    {
        using BacktestEngine engine = RunGolden();

        Assert.Equal(
            [0.397m, 0.407m, 0.417m, 0.399m, 0.409m, 0.404m],
            engine.GetResult().Fills.Select(f => f.Commission.Amount));
    }

    [Fact]
    public void Three_round_trips_produce_the_hand_derived_profit_and_loss_per_position()
    {
        using BacktestEngine engine = RunGolden();

        BacktestResult result = engine.GetResult();

        Assert.Equal([4.196m, -9.816m, -3.313m], result.Positions.OrderBy(p => p.TsOpened.Value).Select(p => p.RealizedPnl.Amount));
        Assert.Equal(3, result.Trades.ClosedPositions);
        Assert.Equal(0, result.Trades.OpenPositions);
        Assert.Equal(1, result.Trades.Winners);
        Assert.Equal(2, result.Trades.Losers);
        Assert.Equal(TimeSpan.FromSeconds(80), result.Trades.AverageDuration); // (180 + 60 + 0) / 3
    }

    [Fact]
    public void Final_balances_match_the_paper_calculation_to_the_last_decimal()
    {
        using BacktestEngine engine = RunGolden();

        SimulatedExchange exchange = engine.Exchanges[TestInstruments.Sim];
        Assert.Equal(9_991.067m, exchange.Balances[Currencies.USDT]);
        Assert.Equal(0m, exchange.Balances[Currencies.BTC]);

        CurrencyStatistics usdt = engine.GetResult().Currencies.Single(c => c.Currency.Equals(Currencies.USDT));
        Assert.Equal(10_000m, usdt.StartingBalance);
        Assert.Equal(9_991.067m, usdt.EndingBalance);
        Assert.Equal(-8.933m, usdt.RealizedPnl);
        Assert.Equal(2.433m, usdt.TotalCommissions);
        Assert.Equal(-0.08933m, usdt.ReturnPercent);
        Assert.Equal(4.196m / (9.816m + 3.313m), usdt.ProfitFactor);
    }

    [Fact]
    public void Doubling_the_trade_size_doubles_every_cash_flow()
    {
        using BacktestEngine engine = RunGolden(tradeSize: 4m);

        Assert.Equal(10_000m - (2m * 8.933m), engine.Exchanges[TestInstruments.Sim].Balances[Currencies.USDT]);
    }
}
