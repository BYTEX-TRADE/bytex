# tqthinh704-adx-dema-stoch-pullback

**ADX Trend Filter with DEMA Baseline and Stochastic Pullback** — an original, long-only, risk-managed BYTEX v2 strategy document combining three distinct indicators not used in any other `tqthinh704` submission:

1. **Average Directional Index (`ind.adx`, period 14)** — confirms trend strength (`adx > 20`) and bullish directional dominance (`+DI > -DI`).
2. **Double Exponential Moving Average (`ind.dema`, period 50)** — low-lag trend baseline (`close > dema`) and dynamic stop-loss anchor (`dema:value`).
3. **Stochastics (`ind.stoch`, %K 14, %D 3)** — pullback momentum trigger (`%K` crossing above `%D` confirmed on `barClose`).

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
  - `adx:value > 20` (established trend)
  - `adx:plusDi > adx:minusDi` (bullish directional control)
  - `bars:close > dema:value` (above trend baseline)
  - `stoch:k` crosses above `stoch:d` (`confirm: barClose`)
  - `risk.cooldown` (`20` bars after losing trade, `afterAnyClose: false`)
  - `risk.dailyLoss` (`3%` of balance daily loss circuit breaker)
- **Position sizing:** `riskPercent` = `1%` of balance per trade using `dema:value` as initial stop anchor and `atr(14)`, capped at `25%` of balance (`onlyWhenFlat: true`).
- **Exit (`risk.exit`):**
  - Stop loss anchored at `dema:value` with `1.5 × ATR(14)` buffer
  - Take profit at `2.5R`
  - Breakeven trailing stop enabled after `+1.0R`
  - Time stop at `360` bars (6 hours)
  - Repeat enabled (`entry → manage` on `buy:filled`, `manage → entry` on `protect:closed`)

## Verified Results (2x Deterministic Backtest — `EXACT MATCH`)

Two independent runs produced identical `result.json` payloads (ignoring wall-clock `runStarted`, `runFinished`, `elapsedSeconds`). Note that `SIM` logs informational reduce-only stop resize messages during partial fills (`bookDepth` / `partialFills` simulation enabled, `barVolumeShare: 0.10`), and `faultedStrategies` is `[]`.

| Metric | Value |
| --- | --- |
| Validation | `valid (0 warnings)` |
| Starting balance | `100,000.00 USDT` |
| Ending balance | `103,617.51 USDT` (`103617.50515961`) |
| Net PnL (realized, after fees) | **`+3,617.51 USDT` (`+3.62%`)** |
| Total commissions (fees) | `6,142.71 USDT` (`6142.71294995`) |
| Orders / Positions | `369` orders / `120` positions (`120` closed, `0` open) |
| Win rate | `48.3%` (`58` winners, `62` losers) |
| Avg position duration | `01:59:26` |
| Max drawdown | `821.74 USDT` (`0.79%`) |
| Sharpe ratio | `8.03` (`8.031959137776505`) |
| Sortino ratio | `28.22` (`28.219692579692836`) |
| Profit factor | `1.55` (`1.5543245990169703`) |
| Expectancy | `30.15 USDT` (`30.145876330083333`) |

*Note: Results are on the Engine's synthetic 20,000-bar sample BTCUSDT catalog (trending regime) and do not imply live-market returns.*

## Reproduce

From repository root at commit `a0e400c3438e29dd0839bca6b081491c097606b2`:

```sh
# 1. Generate the deterministic 20,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 2. Validate strategy document against catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/tqthinh704-adx-dema-stoch-pullback/strategy.json \
  --catalog ./catalog

# 3. Run backtest (writes ./reports/tqthinh704-adx-dema-stoch-pullback/result.json)
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/tqthinh704-adx-dema-stoch-pullback/backtest.json \
  --output ./reports
```
