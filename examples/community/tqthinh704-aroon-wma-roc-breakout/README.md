# tqthinh704-aroon-wma-roc-breakout

**Aroon Trend Freshness with WMA Trigger and ROC Momentum** — an original, long-only, risk-managed BYTEX v2 strategy document combining three distinct indicators not used in any other `tqthinh704` submission:

1. **Aroon Oscillator (`ind.aroon`, period 25)** — confirms fresh bullish highs (`aroon > 20`).
2. **Weighted Moving Average (`ind.wma`, period 30)** — responsive trend trigger (`bars:close` crossing above `wma:value` confirmed on `barClose`) and dynamic stop-loss anchor (`wma:value`).
3. **Rate of Change (`ind.roc`, period 12)** — momentum filter requiring `roc > 0.05%` to filter flat chop.

## Market & Timeframe

- **Instrument:** `bx-market:v2/SIM/BTCUSDT` (cash netting account, `SIM` venue)
- **Bars:** 1-minute `last` candle series (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Dataset:** Engine-generated deterministic sample catalog (`20,000` 1-minute bars, `2025-01-01T00:01:00Z` → `2025-01-14T21:20:00Z`)
  - Instrument metadata SHA-256 (`bx-market%3Av2%2FSIM%2FBTCUSDT.json`): `1609235DB73FE2F6091842C8EE0A6834E39D9E16F8C3A51E27835F711CB1FE3A`
  - Bar range metadata SHA-256 (`f67ce18995ae4e3b8e11fdb6015cea00.json`): `D7781396A9FDE9017009B3ED0918E598D92B8182CC5A4C3650E2A78ED3074C97`
  - Bar parquet SHA-256 (`46621d87604b4db791b0322c1a44fc87.parquet`): `360B9BAB76D6EE772094F9DE76EE802E5F94C6B0740561AF6C1CFC764D760B93`
- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`

## Entry, Sizing & Risk Rules

- **Entry (all required while flat in `entry` phase):**
  - `aroon:value > 20` (fresh bullish trend)
  - `roc:value > 0.05` (positive short-term velocity)
  - `bars:close` crosses above `wma:value` (`confirm: barClose`)
  - `risk.cooldown` (`20` bars after losing trade, `afterAnyClose: false`)
  - `risk.dailyLoss` (`3%` of balance daily loss circuit breaker)
- **Position sizing:** `riskPercent` = `1%` of balance per trade using `wma:value` as initial stop anchor and `atr(14)`, capped at `25%` of balance (`onlyWhenFlat: true`).
- **Exit (`risk.exit`):**
  - Stop loss anchored at `wma:value` with `2.0 × ATR(14)` buffer
  - Take profit at `2.5R`
  - Breakeven trailing stop enabled after `+1.0R`
  - Time stop at `360` bars (6 hours)
  - Repeat enabled (`entry → manage` on `buy:filled`, `manage → entry` on `protect:closed`)

## Verified Results (2x Deterministic Backtest — `EXACT MATCH`)

Two independent runs produced identical `result.json` payloads (ignoring wall-clock `runStarted`, `runFinished`, `elapsedSeconds`). At end of window, 1 position remains open (`0.266705 BTC`, unrealized PnL `+58.10 USDT`). `SIM` logs nine informational reduce-only stop resize messages during partial fills (`bookDepth` / `partialFills` enabled, `barVolumeShare: 0.10`), and `faultedStrategies` is `[]`.

| Metric | Value |
| --- | --- |
| Validation | `valid (0 warnings)` |
| Starting balance | `100,000.00 USDT` |
| Ending cash / open BTC | `75,540.19 USDT` / `0.266705 BTC` |
| Total PnL (realized + unrealized, after fees) | **`+786.68 USDT` (`+0.79%`)** |
| Realized / Unrealized PnL | `+728.58 USDT` / `+58.10 USDT` |
| Total commissions (fees) | `3,982.99 USDT` (`3982.9904317`) |
| Orders / Positions | `244` orders / `80` positions (`79` closed, `1` open) |
| Win rate (closed trades) | `44.3%` (`35` winners, `44` losers) |
| Avg position duration | `01:30:31.8987341` |
| Max drawdown | `965.96 USDT` (`0.96%`) |
| Sharpe ratio | `2.98` (`2.981624529339538`) |
| Sortino ratio | `5.02` (`5.016720336309226`) |
| Profit factor | `1.17` (`1.1665791869894648`) |
| Expectancy | `9.54 USDT` (`9.541423624683544`) |

*Note: Results are on the Engine's synthetic 20,000-bar sample BTCUSDT catalog (trending regime) and do not imply live-market returns.*

## Reproduce

From repository root at commit `a0e400c3438e29dd0839bca6b081491c097606b2`:

```sh
# 1. Generate the deterministic 20,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate strategy document against catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tqthinh704-aroon-wma-roc-breakout/strategy.json \
  --catalog ./catalog

# 3. Run backtest (writes ./reports/tqthinh704-aroon-wma-roc-breakout/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tqthinh704-aroon-wma-roc-breakout/backtest.json \
  --output ./reports
```
