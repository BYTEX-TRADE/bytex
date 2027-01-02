# Keltner + ADX Trend Reclaim (`shaogan384-del-keltner-adx-reclaim`)

A long-only, risk-managed swing trend-reclaim strategy built with the Bytex v2.0 strategy document schema.


## Thesis

In trending crypto markets, pullbacks into the middle of a volatility channel frequently flush short-term leverage before the primary uptrend resumes. Rather than chasing breakouts at channel extremes—or over-trading 1-minute noise and bleeding taker fees—this strategy operates on a **swing horizon** (40-bar Keltner Channel + 20-bar ADX/CMO/ATR) and waits for price to **reclaim the Keltner Channel midline (`kc:middle`) on bar close** while three filters confirm trend strength and directional momentum:

1. **Trend Strength (`ind.adx`)**: `ADX(20) > 18` filters out low-directional chop.
2. **Directional Bias (`ind.adx`)**: `+DI > -DI` confirms bullish directional dominance.
3. **Momentum Alignment (`ind.cmo`)**: `CMO(20) > 0` confirms net positive closing momentum.
4. **Post-Exit Cooldown (`risk.cooldown`)**: Enforces a 30-bar cooldown after any closed position to prevent immediate whipsaw re-entries.

## Strategy Architecture

- **Instruments & Data**: `bx-market:v2/SIM/BTCUSDT`, 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Phases**:
  - `scan` (initial): evaluates `reclaim`, `adxStrong`, `diBull`, `cmoPos`, `trendGate`, and `entry`. Transitions to `manage` on `buy:filled`.
  - `manage`: holds the open position under `protect` (`risk.exit`). Transitions back to `scan` on `protect:closed`.
- **Position Sizing (`act.order`)**: `riskPercent` = `1%` of equity per trade, capped at `25%` of available balance (`onlyWhenFlat: true`).
- **Exit & Risk Management (`risk.exit`)**:
  - **Stop-loss**: Anchored to `kc:lower` with an additional `1.5 * ATR(20)` buffer.
  - **Take-profit**: `3.0R` multiple of initial risk (maker limit exit).
  - **Trailing stop**: Moves stop to breakeven (`0R`) once profit reaches `+1.25R`.
  - **Time stop**: Exits automatically after `720` bars (12 hours on 1m data) if neither stop nor target is hit.

## Parameters

| Parameter | Type | Default | Range | Description |
| :--- | :--- | :--- | :--- | :--- |
| `kcPeriod` | `int` | `40` | `5–200` | Keltner Channel EMA period |
| `kcWidth` | `decimal` | `2.0` | `0.5–4` | Keltner Channel band width (ATR multiple) |
| `kcAtrPeriod` | `int` | `20` | `5–100` | Keltner Channel ATR period |
| `adxPeriod` | `int` | `20` | `5–100` | ADX / DI period |
| `adxMin` | `decimal` | `18` | `10–45` | Minimum ADX trend strength threshold |
| `cmoPeriod` | `int` | `20` | `5–100` | Chande Momentum Oscillator period |
| `cmoMin` | `decimal` | `0` | `-20–40` | Minimum CMO momentum threshold |
| `stopAtrMult` | `decimal` | `1.5` | `0.25–5` | Stop buffer below Keltner lower band (ATR) |
| `targetR` | `decimal` | `3.0` | `1–6` | Take-profit target in R multiples |
| `riskPct` | `decimal` | `1` | `0.25–3` | Equity risked per trade (%) |
| `cooldownBars` | `int` | `30` | `0–240` | Cooldown bars after position close |

## Reproduce

Run all commands from the repository root:

```bash
# 1. Generate the deterministic 5,000-bar sample catalog (2025-01-01 to 2025-01-04, SIM/BTCUSDT 1m)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document standalone and against the catalog
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/shaogan384-del-keltner-adx-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/shaogan384-del-keltner-adx-reclaim/strategy.json --catalog ./catalog

# 3. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/shaogan384-del-keltner-adx-reclaim/backtest.json
```

Expected validation output:

```text
Keltner + ADX Trend Reclaim: valid (0 warnings)
```

## Backtest Results (5,000-bar Sample Catalog)

Full output is saved in [`result.json`](./result.json). Re-running the backtest produces byte-identical results across all trade, fill, equity, and metric fields (differing only in wall-clock `runStarted`, `runFinished`, and `elapsedSeconds`).

| Metric | Value |
| :--- | :--- |
| Period | `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` (`5,000` bars) |
| Total Events / Orders | `646` events / `31` orders |
| Total Positions | `10` (`9` closed, `1` open at end of window, all long) |
| Win Rate (Closed) | `66.7%` (`6` winners, `3` losers, `0` breakeven) |
| Average Winner / Loser | `+3,894.31 USDT` / `-1,961.64 USDT` (`1.99x` payoff ratio) |
| Largest Winner / Loser | `+4,519.66 USDT` / `-2,351.55 USDT` |
| Average Holding Duration | `4h 41m 06.7s` (`16,866.7s`) |
| USDT Total PnL (Return) | `+19,700.47 USDT` (`+1.97%`: `+17,226.50` realized, `+2,473.97` unrealized) |
| USDT Total Commissions | `4,787.33 USDT` |
| USDT Max Drawdown | `6,575.80 USDT` (`0.66%`) |
| Sharpe / Sortino Ratio | `7.74` / `24.66` |
| Profit Factor / Expectancy | `3.97` / `+1,942.33 USDT` |

## AI Disclosure

AI assistance (Gemini and Muse) was used to draft the strategy JSON graph, backtest configuration, chart script, and documentation. All commands (`write-sample-catalog`, `documents validate`, and `backtest`) were executed locally and verified for zero warnings and byte-identical deterministic reproducibility across repeated runs.
