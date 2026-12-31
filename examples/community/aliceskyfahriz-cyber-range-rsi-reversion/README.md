# Range RSI reversion

A long-only mean-reversion strategy that only trades when the market looks
range-bound. It is an original document-format entry: the signal is an RSI
oversold reclaim gated by a trend-strength regime filter (ADX) and a
volatility floor (Bollinger bandwidth), which is a different mechanism from
the shipped EMA-cross, breakout-retest and support-bounce examples.

**AI disclosure:** this strategy, its document and this README were prepared
with AI assistance (Muse) at the author's direction, then validated and
backtested with the Engine commands below. The figures are the Engine's own
output, reported as-is, including the loss.

## Market and input

- Instrument: `bx-market:v2/SIM/BTCUSDT` (simulated venue), long only, spot.
- Input: 1-minute last-price candles, evaluated on bar close.

## Rules

Entry (all must hold on the same bar close, only while flat):

1. RSI(14) crosses back above 30 (oversold reclaim, confirmed at bar close).
2. ADX(14) below 25, so the market is ranging rather than trending.
3. Bollinger(20, 2) bandwidth above 0.004, so the expected reversion move is
   wide enough to matter after fees.
4. Not inside the 60-bar cooldown that follows a losing close.

Exit (whichever comes first):

- Protective stop below the Bollinger lower band minus 0.5 × ATR(14).
- Target at 1.5R.
- Early exit when RSI(14) reaches 55 (reversion done).
- Time stop after 240 bars.

Position sizing: risk 0.5% of balance per trade against the stop distance,
capped at 5% of the free quote balance in notional.

## Backtest setup

- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
- Data: the repository's synthetic sample catalog, generated locally (no
  external data, nothing to redistribute): 20,000 one-minute SIM BTCUSDT bars
  from the seeded random-walk generator (`TestData.RandomWalkBars`, seed 7,
  start price 50,000, from 2025-01-01T00:01:00Z).
- Starting balances: 1,000,000 USDT and 10 BTC. Simulated venue defaults for
  fees and fills (taker commission as charged by the SIM venue).
- No parameter overrides; the document defaults above were used.

## Result (from `result.json`, USDT)

| Figure | Value |
| --- | --- |
| Orders | 67 |
| Positions closed | 21 (1 winner, 20 losers, win rate 4.8%) |
| Fills | 86 |
| Starting balance | 1,000,000.00 USDT |
| Final account value | 997,656.52 USDT |
| Net PnL | -2,343.48 USDT (-0.23%) |
| Fees paid | 2,097.63 USDT |
| Maximum drawdown | 2,343.48 USDT (0.23%) |
| Expectancy | -111.59 USDT per position |

Honest read: on this synthetic 1-minute random walk the strategy loses, and
almost all of the loss is fees (2,097.63 of 2,343.48 USDT). Minute-bar
reversions are smaller than the round-trip taker cost, the stop under the
lower band is hit before RSI recovers to 55 in most trades, and a random walk
has no real mean to revert to. This entry is evidence the document runs,
validates and is reproducible, not evidence of an edge. A fairer test needs
real archived bars on a higher timeframe, where one reversion move is large
relative to fees.

## Reproduce

From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/aliceskyfahriz-cyber-range-rsi-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/aliceskyfahriz-cyber-range-rsi-reversion/backtest.json --output ./reports
```

Validation prints `Range RSI reversion: valid (0 warnings)`. The backtest
writes `reports/range-rsi-reversion/result.json`; its figures match the table
above and the submitted `result.json` (run timestamps and elapsed time aside).
