# Keltner + ADX Trend Reclaim (`shaogan384-del-keltner-adx-reclaim`)

A long-only, risk-managed trend-reclaim strategy built with the Bytex v2.0 strategy document schema.

## Thesis

In trending crypto markets, pullbacks into the middle of a volatility channel often shake out weak hands before the primary trend resumes. Rather than chasing breakouts at channel extremes, this strategy waits for price to **reclaim the Keltner Channel midline (`kc:middle`) on bar close** while three filters confirm trend strength and directional momentum:

1. **Trend Strength (`ind.adx`)**: `ADX(14) > 20` filters out low-directional chop.
2. **Directional Bias (`ind.adx`)**: `+DI > -DI` confirms bullish directional dominance.
3. **Momentum Alignment (`ind.cmo`)**: `CMO(14) > 0` confirms net positive recent closing momentum.
4. **Post-Exit Cooldown (`risk.cooldown`)**: Enforces a 10-bar cooldown after any closed position to prevent immediate whipsaw re-entries.

## Strategy Architecture

- **Instruments & Data**: `bx-market:v2/SIM/BTCUSDT`, 1-minute provider bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Phases**:
  - `scan` (initial): evaluates `reclaim`, `adxStrong`, `diBull`, `cmoPos`, `trendGate`, and `entry`. Transitions to `manage` on `buy:filled`.
  - `manage`: holds the open position under `protect` (`risk.exit`). Transitions back to `scan` on `protect:closed`.
- **Position Sizing (`act.order`)**: `riskPercent` = `1%` of equity per trade, capped at `25%` of available balance (`onlyWhenFlat: true`).
- **Exit & Risk Management (`risk.exit`)**:
  - **Stop-loss**: Anchored to `kc:lower` with an additional `0.5 * ATR(14)` buffer.
  - **Take-profit**: `2.5R` multiple of initial risk.
  - **Trailing stop**: Moves stop to breakeven (`0R`) once profit reaches `+1R`.
  - **Time stop**: Exits automatically after `180` bars (3 hours on 1m data) if neither stop nor target is hit.

## Parameters

| Parameter | Type | Default | Range | Description |
| :--- | :--- | :--- | :--- | :--- |
| `kcPeriod` | `int` | `20` | `5–100` | Keltner Channel EMA period |
| `kcWidth` | `decimal` | `1.5` | `0.5–4` | Keltner Channel band width (ATR multiple) |
| `kcAtrPeriod` | `int` | `10` | `5–50` | Keltner Channel ATR period |
| `adxPeriod` | `int` | `14` | `5–50` | ADX / DI period |
| `adxMin` | `decimal` | `20` | `10–45` | Minimum ADX trend strength threshold |
| `cmoPeriod` | `int` | `14` | `5–50` | Chande Momentum Oscillator period |
| `cmoMin` | `decimal` | `0` | `-20–40` | Minimum CMO momentum threshold |
| `stopAtrMult` | `decimal` | `0.5` | `0.25–3` | Stop buffer below Keltner lower band (ATR) |
| `targetR` | `decimal` | `2.5` | `1–5` | Take-profit target in R multiples |
| `riskPct` | `decimal` | `1` | `0.25–3` | Equity risked per trade (%) |
| `cooldownBars` | `int` | `10` | `0–60` | Cooldown bars after position close |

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
| Total Events / Orders | `1,462` events / `71` orders |
| Total Positions | `23` (`23` closed, `0` open, all long) |
| Win Rate | `26.1%` (`6` winners, `17` losers, `0` breakeven) |
| Average Winner / Loser | `+1,662.33 USDT` / `-888.86 USDT` |
| Largest Winner / Loser | `+2,212.36 USDT` / `-1,671.16 USDT` |
| Average Holding Duration | `1h 09m 15.65s` (`4,155.65s`) |
| USDT Starting → Ending Balance | `1,000,000.00` → `994,863.41 USDT` |
| USDT Total PnL (Return) | `-5,136.59 USDT` (`-0.51%`) |
| USDT Total Commissions | `11,466.80 USDT` |
| USDT Max Drawdown | `7,813.27 USDT` (`0.78%`) |
| Sharpe / Sortino Ratio | `-3.24` / `-4.73` |
| Profit Factor / Expectancy | `0.66` / `-223.33 USDT` |
| BTC Balance | `10.00` → `10.00 BTC` (`0.00%`) |

*Note on synthetic sample results*: The built-in sample catalog generates a synthetic random-walk BTCUSDT series with taker fees on both entry and exit (`11,466.80 USDT` total commissions vs. `-5,136.59 USDT` net PnL, meaning gross pre-fee PnL was `+6,330.21 USDT` over the 23 trades). The strategy is designed to showcase clean v2.0 phase transitions, multi-indicator confirmation, risk-percent sizing, and breakeven trailing exits with full reproducibility.

## AI Disclosure

AI assistance (Gemini and Muse) was used to draft the strategy JSON graph, backtest configuration, and documentation. All commands (`write-sample-catalog`, `documents validate`, and `backtest`) were executed locally and verified for zero warnings and deterministic reproducibility across repeated runs.
