# tqthinh704-supertrend-hma-cmo-trend

**Supertrend Regime with Hull MA Trigger and CMO Momentum** — an original, long-only, risk-managed BYTEX v2 strategy document combining three distinct indicators not used in any other `tqthinh704` submission:

1. **Supertrend (`ind.supertrend`, period 14, multiplier 3.0)** — defines the active bullish regime (`direction > 0`) and serves as the dynamic stop-loss anchor (`st:value`).
2. **Hull Moving Average (`ind.hma`, period 30)** — low-lag trend trigger (`bars:close` crossing above `hma:value` confirmed on `barClose`).
3. **Chande Momentum Oscillator (`ind.cmo`, period 14)** — directional momentum filter requiring `cmo > 10` to avoid flat or choppy false crosses.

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
  - `st:direction > 0` (Supertrend uptrend)
  - `cmo:value > 10` (positive Chande momentum)
  - `bars:close` crosses above `hma:value` (`confirm: barClose`)
  - `risk.cooldown` (`20` bars after losing trade, `afterAnyClose: false`)
  - `risk.dailyLoss` (`3%` of balance daily loss circuit breaker)
- **Position sizing:** `riskPercent` = `1%` of balance per trade using `st:value` as initial stop anchor and `atr(14)`, capped at `25%` of balance (`onlyWhenFlat: true`).
- **Exit (`risk.exit`):**
  - Stop loss anchored at `st:value` with `0.5 × ATR(14)` buffer
  - Take profit at `2.5R`
  - Breakeven trailing stop enabled after `+1.0R`
  - Time stop at `360` bars (6 hours)
  - Repeat enabled (`entry → manage` on `buy:filled`, `manage → entry` on `protect:closed`)

## Verified Results (2x Deterministic Backtest — `EXACT MATCH`)

Two independent runs produced identical `result.json` payloads (ignoring wall-clock `runStarted`, `runFinished`, `elapsedSeconds`). Note that `SIM` logs five informational reduce-only stop resize messages during partial fills (`bookDepth` / `partialFills` simulation enabled, `barVolumeShare: 0.10`), and `faultedStrategies` is `[]`.

| Metric | Value |
| --- | --- |
| Validation | `valid (0 warnings)` |
| Starting balance | `100,000.00 USDT` |
| Ending balance | `108,234.63 USDT` (`108234.62946193`) |
| Net PnL (realized, after fees) | **`+8,234.63 USDT` (`+8.23%`)** |
| Total commissions (fees) | `4,435.14 USDT` (`4435.13647861`) |
| Orders / Positions | `261` orders / `85` positions (`85` closed, `0` open) |
| Win rate | `58.8%` (`50` winners, `35` losers) |
| Avg position duration | `02:54:19.7647058` |
| Max drawdown | `730.39 USDT` (`0.70%`) |
| Sharpe ratio | `15.13` (`15.125457599364776`) |
| Sortino ratio | `89.69` (`89.68658604666396`) |
| Profit factor | `2.69` (`2.689479261508873`) |
| Expectancy | `96.88 USDT` (`96.8779936697647`) |

*Note: Results are on the Engine's synthetic 20,000-bar sample BTCUSDT catalog (trending regime) and do not imply live-market returns.*

## Reproduce

From repository root at commit `a0e400c3438e29dd0839bca6b081491c097606b2`:

```sh
# 1. Generate the deterministic 20,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate strategy document against catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tqthinh704-supertrend-hma-cmo-trend/strategy.json \
  --catalog ./catalog

# 3. Run backtest (writes ./reports/tqthinh704-supertrend-hma-cmo-trend/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tqthinh704-supertrend-hma-cmo-trend/backtest.json \
  --output ./reports
```
