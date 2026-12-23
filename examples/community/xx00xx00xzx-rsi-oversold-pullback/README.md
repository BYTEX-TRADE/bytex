# RSI oversold pullback in an uptrend — measured run, 2026-12-19

Engine clone commit: a0e400c3438e29dd0839bca6b081491c097606b2 · .NET SDK 10.0.405 · Ubuntu 24.04.5 LTS

## Idea

Mean-reversion entry inside a trend filter, on SIM BTC/USDT 1-minute bars:

- **Trend filter:** fast EMA (20) must be above slow EMA (50).
- **Entry:** RSI(14) below 30 (oversold dip) while the trend filter holds, and flat.
- **Exit:** close all when RSI recovers above 65.
- **Sizing / risk:** fixed 0.25 BTC per entry, only when flat, no leverage, cash account.
  No stop/target node in this minimal version — a known limitation.

This is not a parameter change of the shipped EMA-cross example: the entry signal is
RSI mean reversion gated by the EMA trend filter, and the exit is RSI recovery.

## Measured results (from `result.json`, Engine output of the run below)

- Data: synthetic sample catalog, 5000 bars, SIM BTCUSDT 1-minute
  (generated with `dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000`)
- Period: 2025-01-01T00:01Z → 2025-01-04T11:20Z · Iterations: 5000
- Orders: 6 · Positions: 3 (all closed) · Win rate: 33.3%
- USDT: start 1,000,000.00 → end 999,974.87 · PnL -25.13 USDT · Fees 77.12 USDT
- Max drawdown: 110.57 USDT (0.01%) · Profit factor 0.55 · Sharpe -3.87

All figures are in USDT as reported by the Engine. The strategy lost a small amount
on this synthetic window; the figures are reported as measured, not tuned.

## Validation

`dotnet run --project src/Bytex.Cli -- documents validate --document strategy.json`
→ **valid (0 warnings)**. Note from the validator: instrument and data checks were
skipped because no catalog was supplied to that command; the backtest below ran
against the generated catalog.

## Files

| File | Status |
| --- | --- |
| `strategy.json` | Validated by the Engine (0 warnings). |
| `backtest.json` | The config used for the measured run, with paths adjusted to this directory (`documentPath` points at this folder, `catalogPath` is `./catalog`). |
| `result.json` | Engine output of the measured run. |

## Reproduce

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/xx00xx00xzx-rsi-oversold-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/xx00xx00xzx-rsi-oversold-pullback/backtest.json
```

## AI disclosure

An AI assistant (Muse) prepared this submission and ran every command reported
above. Every figure is the actual output of a command that was run.
