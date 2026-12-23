# Fresh high, round guard

Long-only BTC trend strategy as a BYTEX strategy document (`strategy.json`,
schema 2.0). It only enters when three independent things agree, and it
refuses entries that would be taken straight into a round-number ceiling.

## Idea

Most trend entries fail in two mundane ways: the "trend" is already old
(highs stopped being made a while ago), or the entry is placed just under a
psychological level (BTC at 50,950 with 51,000 overhead) where sell orders
cluster. This document guards both:

1. **Fresh highs — Aroon oscillator (60 bars) above 40.** Aroon measures how
   recently the highest high / lowest low occurred. A strongly positive
   oscillator means highs are still being made *now*, not that price is
   merely above an old average.
2. **Trend direction — Supertrend (ATR 10, ×3) direction up.** The Supertrend
   line also becomes the stop anchor, so the exit level is the same line
   that defined the trend.
3. **Round-number headroom — close at least 0.15% below the next 1,000 USDT
   round number** (`level.round` + `ind.distance`). Entries with less
   headroom than that are skipped; the strategy waits for either a pullback
   that re-opens headroom or a clean break that puts the next round number a
   full step away.

## Market and timeframe

- Instrument in the submitted document: `SIM/BTCUSDT` (the sample-catalog
  instrument, so a reviewer can reproduce the run with no venue account).
- Candles: 1-minute bars, evaluated at bar close. The 60-bar Aroon window is
  therefore about one hour of "freshness". Retargeting to a live BTCUSDT
  market and a longer candle step is a two-line edit
  (`instruments` / `candleSeriesDefinitions`); the parameters are in bars,
  not minutes, on purpose.

## Entry and exit

- **Entry:** market buy, only when flat, when all three conditions above
  hold and the post-close cooldown (60 bars after any close) has expired.
  The cooldown exists because the first version without it churned:
  123 positions and 2,470.83 USDT of fees on the same data, versus
  100 positions and 2,011.16 USDT of fees with it.
- **Stop:** 0.5 × ATR(14) below the Supertrend line at entry
  (`risk.exit`, level anchor).
- **Target:** 2R (twice the entry-to-stop distance).
- **Trail:** stop moves to breakeven after +1R.
- **Time stop:** position is closed after 240 bars regardless.

## Position sizing and risk

- Risk-based sizing: **0.5% of balance risked per trade**, computed from the
  entry-to-Supertrend-stop distance, with a hard ceiling of **10% of the
  free balance** as estimated order value (`maxPercentOfBalance`), so a
  very tight stop cannot produce an oversized position.
- One position at a time (`onlyWhenFlat`, entry/manage phases).
- 60-bar cooldown after every close, win or lose, to cap fee churn.

## Reproduce the reported run

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.100.
Data is the engine's own synthetic sample catalog: deterministic random-walk
1-minute bars, seed 7, start price 50,000 USDT, from 2025-01-01T00:00Z
(`examples/Bytex.Examples/TestData.cs`). Sample instrument fees are
0.1% maker / 0.1% taker. Starting balance 100,000 USDT, no BTC.

From the repository root:

```sh
dotnet build
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/qipoalter-fresh-high-round-guard/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/qipoalter-fresh-high-round-guard/backtest.json \
  --output ./reports
```

Validation result: `Fresh high, round guard: valid (0 warnings)`, both with
and without `--catalog`. Rerunning the backtest reproduces every figure
below exactly; `result.json` differs between runs only in
`runStarted`/`runFinished`/`elapsedSeconds`.

## Reported result (`result.json`, 20,000 bars, 2025-01-01 → 2025-01-14)

| Figure | Value |
| --- | --- |
| Orders | 307 |
| Positions | 100 (99 closed, 1 still open at the end) |
| Win rate | 52.5% (52 winners / 47 losers) |
| Total PnL | **+1,563.00 USDT (+1.56%)** |
| Realized / unrealized | +1,558.44 / +4.55 USDT |
| Fees paid | 2,011.16 USDT |
| Max drawdown | 416.57 USDT (0.41%) |
| Profit factor | 1.60 |
| Expectancy | +15.84 USDT per closed position |
| Ending balances | 91,397.57 USDT + 0.107388 BTC (the open position) |

The ending USDT balance is below the start because ~10,165 USDT of value is
held as the still-open BTC position; total PnL above includes it.

## Honest caveats

- The sample data is a **synthetic random walk with a slight upward drift**
  (price ends near 94,000 USDT). It proves the document validates, trades,
  sizes, stops and reproduces — it does **not** prove an edge on a real
  market. Fees (2,011 USDT) are larger than net PnL, which is the clearest
  warning in the run: on 1-minute bars this idea pays a lot of toll.
- Before any live use it should be re-run on real archived BTCUSDT bars at a
  longer timeframe, where the Aroon window and round-number step can be
  re-tuned in bar units.
- Not investment advice.
