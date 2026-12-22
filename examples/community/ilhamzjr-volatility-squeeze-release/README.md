# Volatility squeeze release

Author: Ilhamzjr (Discord: ilhamjr3249)

A long-only document strategy for the BTCUSDT market that buys a close through the upper Bollinger Band (20, 2 sigma) only when the move is confirmed by trend and money flow:

- ADX(14) above 20, so the market is actually trending;
- +DI above 20 and -DI below 20, so the trend direction is up;
- MFI(14) between 50 and 80, so money is flowing in but not yet exhausted.

Risk is fixed before entry: the stop sits below the 20-bar range low with a 1.5 ATR offset, position size risks 1% of equity to that stop, the target is 2R, the stop trails to breakeven after 1R, and the trade time-stops after 240 bars. One position at a time (`onlyWhenFlat`), then the phase machine returns to entry after the position closes.

## Run it

From this folder, with a built Bytex CLI:

```bash
dotnet run --project ../../../examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
bytex documents validate --document ./strategy.json
bytex backtest --config ./backtest.json
```

`backtest.json` is copied from `examples/configs/backtest-document.json` with `documentPath` pointing at `./strategy.json` and the parameter overrides matching the document defaults. The data is the generated SIM catalog, so no account, API key, or capital is needed. `result.json` is the output of that backtest run.

## Backtest result (BTCUSDT, generated SIM catalog, 5,000 one-minute bars)

Validation: `Volatility squeeze release: valid (0 warnings)`.

Copied from `result.json` (run `document-volatility-squeeze-release`):

| Metric | Value |
| --- | --- |
| Iterations | 5,000 |
| Orders | 353 |
| Positions | 13 (12 closed, 1 open at the end) |
| Winners / losers | 9 / 3 |
| Win rate | 75% |
| Total PnL | +53,228.86 USDT |
| Return | +5.32% |
| Max drawdown | 16,025.88 USDT (1.54%) |
| Sharpe | 14.27 |
| Profit factor | 4.23 |
| Expectancy | 4,585.18 USDT |
| Average win / average loss | 8,005.32 / -5,675.25 USDT |
| Largest win / largest loss | 15,414.12 / -9,205.41 USDT |
| USDT balance | 1,000,000 -> 7,375.72 (the rest is held as 28.18 BTC) |

This is a generated-data smoke test, not evidence of an edge: 12 closed trades on synthetic bars. It shows the document validates, trades, sizes by risk, and exits as designed.

## Parameters

| Name | Default | Meaning |
| --- | --- | --- |
| `bbPeriod` | 20 | Bollinger Band period (bars) |
| `bbK` | 2 | Bollinger Band width (sigma) |
| `adxMin` | 20 | Minimum ADX, and the +DI / -DI split |
| `mfiMin` | 50 | Minimum MFI |
| `mfiMax` | 80 | Maximum MFI |
| `atrMult` | 1.5 | Stop offset below the range low, in ATR |
| `riskPct` | 1 | Risk per trade, percent of equity |

AI assistance was used to draft and validate this submission.
