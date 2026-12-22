# Linear Regression Quality-Gated MFI Pullback

A declarative JSON v2 trend-pullback strategy for `SIM/BTCUSDT` on 1-hour bars. Instead of buying every dip in a noisy range, it requires both a positive 30-bar linear regression slope and a minimum coefficient of determination ($R^2 \ge 0.45$) before looking for a short-term volume-weighted pullback (`MFI < 42`) below the regression fair-value line.

## Strategy Logic

- **Market & timeframe**: `bx-market:v2/SIM/BTCUSDT`, 1-hour bars (`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`).
- **Indicators**:
  - `ind.linreg` (`period = 30`) — outputs regression `value`, `slope`, and `rSquared`.
  - `ind.mfi` (`period = 14`) — volume-weighted momentum oscillator (`0..100`).
  - `ind.atr` (`period = 14`) — volatility anchor for position stop sizing.
- **Entry (`entry` phase, `onlyWhenFlat = true`)**: Enter long (`0.25 BTC` market order) when all four conditions hold on bar close:
  1. `linreg:slope > 0` (upward trend direction)
  2. `linreg:rSquared >= 0.45` (clean linear trend regime, filtering choppy sideways markets)
  3. `bars:close < linreg:value` (price has pulled back below regression fair value)
  4. `mfi:value < 42` (volume-weighted dip confirmation)
- **Risk & Exit (`manage` phase)**:
  - **Stop-loss**: `2.0 * ATR(14)` below entry price.
  - **Take-profit**: `3.0R` (3:1 reward-to-risk ratio).
  - **Breakeven trail**: Moves stop to breakeven (`0R`) once price reaches `+1.5R`.
  - **Time stop**: Closes the position after `48` bars (48 hours) if neither stop nor target has triggered.
- **State machine**: Transitions `entry -> manage` on `buy:filled` and `manage -> entry` on `protect:closed` with `repeat.enabled = true`.

## Reproducible Backtest Result

Run on Bytex commit `a0e400c` using `.NET 10.0.405` with the included deterministic synthetic dataset (`generate_data.py`, seed `20261217`, 2,000 hourly bars from `2025-01-01T00:00:00Z` to `2025-03-25T07:00:00Z`, starting balance `100,000 USDT`, Cash account):

| Metric | Value |
| --- | --- |
| Bars processed | 2,000 (1h) |
| Total orders | 30 |
| Total positions | 10 (10 closed, 0 open) |
| Win rate | 30.0% (3 winners, 7 losers) |
| Average position duration | `1.00:48:00` (24h 48m) |
| Starting balance | 100,000.00 USDT |
| Ending balance | 100,546.52 USDT |
| Net realized PnL | +546.52 USDT (+0.55%) |
| Total fees | 266.43 USDT |
| Max drawdown | 1,922.66 USDT (1.89%) |
| Sharpe ratio | 0.76 |
| Sortino ratio | 1.44 |
| Profit factor | 1.35 |
| Expectancy | +54.65 USDT / trade |

The full engine output is saved in [`result.json`](./result.json).

## How to Reproduce

Run from the repository root:

```bash
# 1. Generate deterministic 1h OHLCV CSV (seed 20261217, 2,000 bars)
python3 examples/community/devtino2605-linreg-mfi-pullback/generate_data.py \
  --output ./tmp-linreg-mfi-data/btcusdt_1h.csv

# 2. Build local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --catalog ./catalog-linreg-mfi \
  --id "bx-market:v2/SIM/BTCUSDT" \
  --base BTC --quote USDT --price-precision 2 --size-precision 5

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --catalog ./catalog-linreg-mfi \
  --csv ./tmp-linreg-mfi-data/btcusdt_1h.csv \
  --candle-series "bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider"

# 3. Validate strategy document against catalog
dotnet run --project src/Bytex.Cli -- documents validate --document \
  examples/community/devtino2605-linreg-mfi-pullback/strategy.json \
  --catalog ./catalog-linreg-mfi

# 4. Run backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/devtino2605-linreg-mfi-pullback/backtest.json \
  --output ./reports
```

The generated `./reports/devtino2605-linreg-mfi-pullback/result.json` matches the committed `result.json` on all trading metrics, orders, fills, and positions.
