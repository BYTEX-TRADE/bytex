# WMA-Gated VWAP CCI Stochastic Oversold Reversion (`devtino2605-wma-cci-stoch-reversion`)

A long-only Bytex v2 document strategy for **AVAX/USDT (1h spot)** that buys intraday dislocations below daily VWAP only when a Weighted Moving Average crossover confirms a constructive structural uptrend and both the Commodity Channel Index and Stochastic Oscillator confirm dual-oscillator oversold exhaustion.

## Strategy Logic

- **Market & Input**: `bx-market:v2/SIM/AVAXUSDT` (1-hour `last` candles, `bx-candle:v2/SIM/AVAXUSDT/hour/1/last/provider`).
- **Entry Conditions (`entry` phase — all four must hold simultaneously)**:
  1. **Weighted trend filter**: `WMA(24) > WMA(60)` (`ind.wma`), weighting recent hourly closes more heavily than a simple average while keeping the strategy flat during sustained bearish markdowns.
  2. **Intraday fair-value discount**: `Close < VWAP` (`ind.vwap`), requiring price to trade below the session's volume-weighted average price before entering.
  3. **Mean-deviation stretch**: `CCI(20) <= -100` (`ind.cci`), confirming a statistically significant downward deviation from typical price.
  4. **Range exhaustion confirmation**: `Stochastics(14, 3).K <= 25` (`ind.stoch`), ensuring short-term close location is near the bottom of its recent 14-bar high/low range.
- **Position Sizing**: Fixed `350.0 AVAX` per trade on a `100,000.00 USDT` cash account (`onlyWhenFlat: true`).
- **Risk & Exit Rules (`manage` phase via `risk.exit`)**:
  - **Stop Loss**: `2.0 × ATR(14)` below entry price.
  - **Take Profit**: `3.0R` (asymmetric 3:1 reward-to-risk target).
  - **Trailing Stop**: Moves to breakeven (`0R`) once unrealized profit reaches `1.25R`.
  - **Time Stop**: Closes any remaining open position after `48` hourly bars (2 days).

## Dataset & Assumptions

- **Generator**: `generate_data.py` (Python standard library only, fixed seed `20261222`, `2,160` hourly bars from `2025-01-01T00:00:00Z` to `2025-03-31T23:00:00Z`).
- **Fees**: `0.10%` maker / `0.10%` taker (`0.001` in `avaxusdt.json`).
- **Starting Balance**: `100,000.00 USDT` (`0.00 AVAX`), cash account on `SIM`.
- **Engine Base Commit**: `main` (`Bytex.Cli`, .NET 10).

## How to Reproduce

Run all commands from the repository root:

```bash
# 1. Generate deterministic 1h AVAX/USDT OHLCV dataset (seed 20261222, 2,160 bars)
python3 examples/community/devtino2605-wma-cci-stoch-reversion/generate_data.py \
  --out ./tmp-wma-cci-stoch-data

# 2. Build the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-wma-cci-stoch \
  --file ./tmp-wma-cci-stoch-data/avaxusdt.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-wma-cci-stoch \
  --file ./tmp-wma-cci-stoch-data/avaxusdt-1h.csv \
  --kind bars \
  --instrument "bx-market:v2/SIM/AVAXUSDT" \
  --candle-series "bx-candle:v2/SIM/AVAXUSDT/hour/1/last/provider" \
  --timestamp-format unix_ms

# 3. Validate the strategy document against the catalog (0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/devtino2605-wma-cci-stoch-reversion/strategy.json \
  --catalog ./catalog-wma-cci-stoch

# 4. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/devtino2605-wma-cci-stoch-reversion/backtest.json \
  --output ./reports
```

The engine writes `reports/devtino2605-wma-cci-stoch-reversion/result.json`, matching the committed `result.json` across all orders, fills, positions, equity curves, and performance metrics.

## Reported Results (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Backtest Period | `2025-01-01T00:00:00Z` → `2025-03-31T23:00:00Z` | 2,160 hourly bars |
| Starting Balance | `100,000.00` | USDT |
| Ending Balance | `102,082.90` (`102,082.9025`) | USDT |
| Net Realized PnL | `+2,082.90` (`+2.08%`) | USDT (net of fees) |
| Total Commissions | `797.60` (`797.5975`) | USDT (0.10% fee rate) |
| Total Orders / Fills | `69` orders / `44` fills | 22 closed positions, 0 open |
| Win Rate | `40.9%` | 9 winners / 13 losers |
| Max Drawdown | `2,587.41` (`2.47%`) | USDT |
| Profit Factor | `1.39` | Gross profit / gross loss |
| Expectancy | `+94.68` | USDT per closed trade |
| Sharpe / Sortino Ratio | `1.20` / `2.32` | Annualized (USDT equity) |
