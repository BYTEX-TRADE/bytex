# Lower-band reversion inside a range

A Bollinger-band dip buyer that only trades when ADX says the market has no trend, and that exits at the middle
band rather than at a fixed multiple of risk.

- **Market**: `SIM` BTCUSDT, 1-minute bars from the engine's sample catalog.
- **Entry**: a close below the lower Bollinger band (`bandPeriod` × `bandK`) **and** ADX(14) below `adxCeiling`
  **and** RSI(14) below `rsiFloor`.
- **Exit**: a stop at `stopAtr` × ATR(14) below the fill, a target at the middle band (a price from elsewhere, not
  a multiple of R), and a `timeStopBars` time stop so a trade that goes nowhere does not sit there for a day.
- **Sizing**: fixed `size` BTC per trade, one position at a time.

## The idea

Buying the lower band is a bet that the band is a discount. Half the time it is not: a close under the lower band
inside a trend is simply the trend, and the band keeps moving down under the position. The fix is not a wider band
or a lower entry threshold — it is not taking the trade at all when directional movement is one-sided. ADX below
20 is the engine's own way of saying "no trend", and RSI below 32 adds the second opinion that the move is
stretched rather than just drifting.

The exit is where this differs from the usual band trade. Averaging the entry and the middle band gives a target
that moves with volatility and with the mean, so a quiet market pays small and a violent one pays large, instead of
demanding the same R multiple from both. The time stop is there to stop the strategy from manufacturing a
"waiting for the band" position that never resolves.

## Reproduce it

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-band-reversion/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-band-reversion/backtest.json --output ./reports
```

The run behind `result.json` is
[this workflow run](https://github.com/simsue-labs/ext-f-audit/actions/runs/49379203013), on the commit this pull
request is based on, catalog from `write-sample-catalog ./catalog 5000` (the engine's own generator, 5,000 bars,
default seed).

`documents validate` answers:

```
Lower-band reversion inside a range: valid (0 warnings)
```

## The figures

From `result.json` (USDT account, 1,000,000 USDT + 10 BTC starting balances, `ohlcPath` fills, SIM venue):

```
Orders:      30   Positions: 10 (closed 10, open 0)
Win rate:    50.0 %   Winners: 5   Losers: 5   Avg duration: 00:12:48
[USDT] start 1,000,000.00  end 999,949.65  pnl -50.35 (-0.01%)  fees 52.48
       max drawdown 50.83 (0.005%)  sharpe -21.43  sortino -13.36  profit factor 0.12  expectancy -5.04
```

Winners averaged +1.33 USDT and losers −11.40 USDT: the middle-band target is small and the ATR stop is wide, so
the shape of the result is the shape of the idea. That asymmetry is worth stating plainly — a 50% win rate with
this payoff ratio loses.

## What this shows, and what it does not

It shows the document is valid, the graph runs, and the exit node honours a `level` target fed from an indicator
(10 round trips, no open position, no faulted strategy). It is not evidence of an edge:

- The data is 5,000 generated bars. A range strategy's result is a function of how much the generator ranges, which
  is a property of the generator, not of a market.
- Ten trades is a sample size of ten.
- Fees (52.48) are the entire loss. Nothing here survives a fee-free assumption being wrong.
- `rsiFloor` and `adxCeiling` were picked before the run and left alone; the two that were not (`bandK`, `stopAtr`)
  are the ones this sample is most likely to have flattered.

What would make it real: archived exchange bars over months, a walk-forward of the band width and the stop, a
target that adapts to the fee level, and a check that the ADX gate improves the ungated version rather than just
trading less.

Submitted as part of a DoraHacks Bytex entry (community strategy track).
