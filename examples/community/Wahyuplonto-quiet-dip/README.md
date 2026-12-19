# Quiet dip in an uptrend

Long-only mean-reversion with a trend filter, as a version 2 strategy document
(`strategy.json`). No C# needed.

## Idea

Buying every RSI dip also buys dips inside a downtrend, where the dip is often
just the start of the next leg down. This strategy only buys a dip when the
slow trend still points up:

- **Market / input:** BTC/USDT spot, 1-minute bars, evaluated at bar close.
- **Entry (all must hold, only when flat):** close above EMA(100), and
  RSI(14) below 35. Market order, fixed 0.1 BTC.
- **Exit:** stop 2 x ATR(14) below the fill, target 2R, stop trailed to
  breakeven after +1R, and a 240-bar (4 hour) time stop.
- **Sizing / risk:** fixed 0.1 BTC per trade, one position at a time. The
  distance to the stop is what is risked; there is no averaging down.

This is a research example, not investment advice. The backtest below loses
money on the sample data; it is reported as run, not tuned until it wins.

## Reproduce the reported run

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`, .NET SDK 10.0.100,
Ubuntu 24.04.5 LTS x86_64.

Data is the engine's own deterministic synthetic catalog (seeded random walk,
seed 7, start price 50,000 USDT, maker/taker fee 0.1% in the sample
instrument), so a reviewer needs no subscription and gets identical bars:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Wahyuplonto-quiet-dip/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Wahyuplonto-quiet-dip/backtest.json --output ./reports
```

`backtest.json` starts the simulated cash account with 1,000,000 USDT and
10 BTC, no parameter overrides (document defaults), run id `quiet-dip-sample`.
The engine writes `reports/quiet-dip-sample/result.json`; the copy submitted
here as `result.json` is that file. A rerun reproduced every figure exactly
(only run id and timestamps differed).

## Result (checkable figures, USDT)

Period 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 iterations:

| Figure | Value |
|---|---|
| Orders / positions | 81 / 27 (26 closed, 1 open) |
| Win rate | 34.6% (9 winners, 17 losers) |
| Total PnL | -183.40 USDT (-0.02%) |
| Realized / unrealized | -222.50 / +39.10 USDT |
| Fees | 383.86 USDT |
| Max drawdown | 280.33 USDT (0.03%) |
| Profit factor / expectancy | 0.54 / -8.20 USDT |

Fees are larger than the loss: on 1-minute bars with a 0.1% taker fee, this
entry fires often enough that costs decide the result.

## Sensitivity (same data, one change at a time)

| Change | Positions | Total PnL (USDT) |
|---|---|---|
| Defaults (submitted) | 27 | -183.40 |
| `rsiEntry` 30 | 4 | -5.72 |
| `rsiEntry` 40 | 90 | -725.40 |
| `trendPeriod` 50 | 0 | 0.00 |
| `trendPeriod` 80 | 7 | +36.09 |
| `trendPeriod` 150 | 59 | -415.71 |
| `stopAtr` 1.5, `targetR` 1.5 | 27 | -284.82 |
| `stopAtr` 3, `targetR` 3 | 26 | +105.40 |

Read honestly: results swing with parameters and trade count, the one
positive variant is one of several tried on synthetic data, and none of this
says anything about live markets. The point of the entry is a runnable,
checkable document with stated risk rules.
