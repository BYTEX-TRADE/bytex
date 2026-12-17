# HMA Trend-Gated CMO Keltner Reclaim (`devtino2605-hma-cmo-keltner-reclaim`)

A long-only Bytex v2 document strategy for **ETH/USDT (1h spot)** that buys short-term volatility washouts below the lower Keltner Channel only when a low-lag Hull Moving Average crossover confirms an active structural uptrend and the unsmoothed Chande Momentum Oscillator confirms intraday selling exhaustion.

## Strategy Logic

- **Market & Input**: `bx-market:v2/SIM/ETHUSDT` (1-hour `last` candles, `bx-candle:v2/SIM/ETHUSDT/hour/1/last/provider`).
- **Entry Conditions (`entry` phase — all three must hold simultaneously)**:
  1. **Low-lag trend filter**: `HMA(21) > HMA(55)` (`ind.hma`), keeping the strategy flat during sustained downtrends without the lag of slow simple or exponential averages.
  2. **Volatility stretch**: `Close < KeltnerLower(20, 1.5, atrPeriod=14)` (`ind.keltner`), isolating sharp downside extensions away from the 20-bar EMA mean.
  3. **Momentum exhaustion**: `CMO(14) <= -15` (`ind.cmo`), ensuring meaningful short-term directional selling pressure rather than a shallow tick dip.
- **Position Sizing**: Fixed `4.0 ETH` per trade on a `100,000.00 USDT` cash account (`onlyWhenFlat: true`).
- **Risk & Exit Rules (`manage` phase via `risk.exit`)**:
  - **Stop Loss**: `2.0 × ATR(14)` below entry price.
  - **Take Profit**: `3.0R` (asymmetric 3:1 reward-to-risk target).
  - **Trailing Stop**: Moves to breakeven (`0R`) once unrealized profit reaches `1.5R`.
  - **Time Stop**: Closes any remaining open position after `48` hourly bars (2 days).

## Dataset & Assumptions

- **Generator**: `generate_data.py` (Python standard library only, fixed seed `20261218`, `2,000` hourly bars from `2025-01-01T00:00:00Z` to `2025-03-25T07:00:00Z`).
- **Fees**: `0.10%` maker / `0.10%` taker (`0.001` in `ethusdt.json`).
- **Starting Balance**: `100,000.00 USDT` (`0.00 ETH`), cash account on `SIM`.
- **Engine Base Commit**: `main` (`Bytex.Cli`, .NET 10).

## How to Reproduce

Run all commands from the repository root:

```bash
# 1. Generate deterministic 1h ETH/USDT OHLCV dataset (seed 20261218, 2,000 bars)
python3 examples/community/devtino2605-hma-cmo-keltner-reclaim/generate_data.py \
  --out ./tmp-hma-cmo-keltner-data

# 2. Build the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-hma-cmo-keltner \
  --file ./tmp-hma-cmo-keltner-data/ethusdt.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-hma-cmo-keltner \
  --file ./tmp-hma-cmo-keltner-data/ethusdt-1h.csv \
  --kind bars \
  --instrument "bx-market:v2/SIM/ETHUSDT" \
  --candle-series "bx-candle:v2/SIM/ETHUSDT/hour/1/last/provider" \
  --timestamp-format unix_ms

# 3. Validate the strategy document against the catalog (0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/devtino2605-hma-cmo-keltner-reclaim/strategy.json \
  --catalog ./catalog-hma-cmo-keltner

# 4. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/devtino2605-hma-cmo-keltner-reclaim/backtest.json \
  --output ./reports
```

The engine writes `reports/devtino2605-hma-cmo-keltner-reclaim/result.json`, matching the committed `result.json` across all orders, fills, positions, equity curves, and performance metrics.

## Reported Results (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Backtest Period | `2025-01-01T00:00:00Z` → `2025-03-25T07:00:00Z` | 2,000 hourly bars |
| Starting Balance | `100,000.00` | USDT |
| Ending Balance | `101,401.62` (`101,401.61764`) | USDT |
| Net Realized PnL | `+1,401.62` (`+1.40%`) | USDT (net of fees) |
| Total Commissions | `485.30` (`485.30236`) | USDT (0.10% fee rate) |
| Total Orders / Fills | `42` orders / `28` fills | 14 closed positions, 0 open |
| Win Rate | `35.7%` | 5 winners / 9 losers |
| Max Drawdown | `1,892.58` (`1.88%`) | USDT |
| Profit Factor | `1.42` | Gross profit / gross loss |
| Expectancy | `+100.12` | USDT per closed trade |
| Sharpe / Sortino Ratio | `1.11` / `2.16` | Annualized (USDT equity) |
