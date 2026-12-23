# Parabolic SAR Flip with OBV Slope and CCI Momentum (`tqthinh704-psar-obv-cci-trend`)

An original, long-only, risk-managed **BYTEX v2 community strategy** using 4 signal nodes not used in my prior 7 community submissions (`#1099`, `#1135`, `#2567`, `#2589`, `#2599`, `#2612`, `#2629`): **Parabolic SAR (`ind.psar`)**, **On-Balance Volume (`ind.obv`)**, **Slope (`ind.slope`)**, and **Commodity Channel Index (`ind.cci`)**. `ind.atr` is shared across strategies for volatility-buffered stops and risk sizing.

> **Disclaimer:** Results below come from the deterministic synthetic 20,000-bar sample catalog (`SIM/BTCUSDT`, seed `7`, `0.10%` maker/taker fees, `ohlcPath`, `0` slippage, `10%` default bar volume participation cap). Synthetic backtest results do not imply live-market returns.

## Entry & Exit Logic
- **Continuous signal tracking (evaluated every bar, even while in `manage`):**
  1. `psarCross`: `bars:close` crosses above `psar:value` (`cond.cross`, `direction: "above"`, `confirm: "barClose"`). Kept outside phase `entry` so crossing state never goes stale while managing a position.
  2. `obvUp`: `obvSlope:value` (`ind.slope` over `ind.obv:value`, `lookback: 10`) is strictly positive (`> 0`).
  3. `cciBull`: `cci:value` (`ind.cci`, `period: 20`) is above `cciMin` (`0`).
- **Entry gating (phase `entry`):**
  - `entryGate` requires `setup` + `risk.cooldown` (`20` bars after a loss) + `risk.dailyLoss` (`3%` **UTC daily realized-loss entry gate** against available balance — blocks new entries only, does **not** close open positions).
- **Matched sizing & protective stop:**
  - `atrBuf = atr * stopAtrMult` and `stopPrice = psar - atrBuf` (`ind.math`).
  - Both `buy:stop` (sizing) and `protect:stopLevel` (exit, with `offset.value = "0"`) use the exact same `stopPrice:value`.
  - `act.order`: `riskPercent` (`1%` risk per trade, capped at `25%` of available balance), `onlyWhenFlat: true`.
  - `risk.exit`: `2.5R` take-profit target, breakeven trailing stop after `+1.0R`, `360`-bar time stop.
- **Parameter override safety:** `psarStep` (`0.005–0.05`) and `psarMax` (`0.10–0.5`) ranges keep `step < maximum` across all valid overrides.

## Example Scenarios
- **Allowed entry:** Flat in phase `entry`; bar close crosses above `psar:value` while `obvSlope > 0`, `cci > 0`, outside the 20-bar loss cooldown, and UTC realized daily loss < `3%` of available balance → buys market sized to `1%` risk to `stopPrice` (capped at `25%` of available balance) and places stop at `stopPrice` + `2.5R` target.
- **Blocked entry:** Same bullish flip occurs during the 20-bar post-loss cooldown (or after realized UTC daily losses reach `3%` of available balance) → `entryGate` stays false and no order is sent.

## Checksums & Artifacts
- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **`strategy.json` SHA-256 (LF bytes):** `7014b2a5d2889ccd62c58f2f13b351eec6262f973a7e3c5ce62c219dff7e0961`
- **Catalog note:** `write-sample-catalog ./catalog 20000` uses deterministic bar data (seed `7`), while archive segment/commit filenames contain generated GUIDs so hashing the raw directory across runs is not stable.
- **Files:** `strategy.json`, `backtest.json`, `result.json`, `README.md`.

## Validation & Determinism
- `documents validate`: **`Parabolic SAR Flip with OBV Slope and CCI Momentum: valid (0 warnings)`**
- Two independent backtests (`reports-run1` vs `reports-run2`) compared excluding wall-clock fields (`runStarted`, `runFinished`, `elapsedSeconds`): **`EXACT_MATCH: True`, `DIFF_KEYS: []`**.
- `faultedStrategies`: `[]`

## Backtest Results (`SIM/BTCUSDT`, 20,000 × 1m bars)
| Metric | Value |
| --- | --- |
| Period | `2025-01-01T00:01:00Z` → `2025-01-14T21:20:00Z` |
| Starting balance | `100,000.00 USDT` |
| Ending balance | `102,363.85 USDT` |
| Total PnL (realized, after fees) | **`+2,363.85 USDT` (`+2.36%`)** |
| Unrealized PnL | `0.00 USDT` (`0` open positions) |
| Commissions | `5,736.75 USDT` |
| Orders / Fills / Positions | `345` orders / `290` fills / `113` (`113` closed, `0` open) |
| Win rate (closed) | `41.6%` (`47W / 66L`, avg win `+219.52`, avg loss `-120.51`) |
| Avg position duration | `02:09:54` |
| Max drawdown | `1,199.87 USDT` (`1.18%`) |
| Sharpe / Sortino | `4.08` / `8.30` |
| Profit factor / Expectancy | `1.30` / `20.92 USDT` |

## Reproduce & Verify Determinism
From the repository root (.NET 10 SDK):
```bash
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/tqthinh704-psar-obv-cci-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest -c examples/community/tqthinh704-psar-obv-cci-trend/backtest.json -o ./reports-run1
dotnet run --project src/Bytex.Cli -- backtest -c examples/community/tqthinh704-psar-obv-cci-trend/backtest.json -o ./reports-run2
python -c "import json; r1=json.load(open('reports-run1/tqthinh704-psar-obv-cci-trend/result.json')); r2=json.load(open('reports-run2/tqthinh704-psar-obv-cci-trend/result.json')); ex=('runStarted','runFinished','elapsedSeconds'); diffs=[k for k in set(r1)|set(r2) if k not in ex and r1.get(k)!=r2.get(k)]; print('EXACT_MATCH:', not diffs, 'DIFF_KEYS:', diffs)"
```
