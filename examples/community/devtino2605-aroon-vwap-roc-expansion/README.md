# Aroon-VWAP Bounded ROC Momentum Expansion (`devtino2605-aroon-vwap-roc-expansion`)

A long-only Bytex v2 document strategy for **ADA/USDT (1h spot)** that captures early multi-day volatility expansions by combining **Aroon(25)** fresh-high cycle leadership (`AroonUp >= 92` and `AroonOscillator > 55`), daily resetting institutional **VWAP** alignment (`Close > VWAP`), and bounded 12-hour **Rate-of-Change** ignition (`2.6% <= ROC(12) <= 4.6%`) so entries trigger on fresh momentum releases without chasing overextended blow-off candles.

## Strategy Logic

- **Market & Input**: `bx-market:v2/SIM/ADAUSDT` (1-hour `last` candles, `bx-candle:v2/SIM/ADAUSDT/hour/1/last/provider`).
- **Entry Conditions (`entry` phase — all five checks must hold simultaneously via chained `cond.all` gates)**:
  1. **Fresh 25-bar structural high**: `Aroon(25).up >= 92` (`ind.aroon`), requiring a new 25-hour high within the most recent 2 bars.
  2. **Cycle dominance**: `Aroon(25).value > 55` (`AroonUp - AroonDown > 55`, `ind.aroon`), verifying recent lows sit far back in the lookback window.
  3. **Institutional session anchor**: `Close > VWAP` (`ind.vwap`), confirming buyers control intraday volume-weighted fair value.
  4. **Minimum momentum ignition**: `ROC(12) >= 2.6%` (`ind.roc`), confirming decisive 12-hour velocity expansion out of compression.
  5. **Anti-exhaustion velocity cap**: `ROC(12) <= 4.6%` (`ind.roc`), avoiding late entries into parabolic overextension.
- **Position Sizing**: Fixed `30,000.0 ADA` per trade on a `100,000.00 USDT` cash account (`onlyWhenFlat: true`).
- **Risk & Exit Rules (`manage` phase via `risk.exit`)**:
  - **Stop Loss**: `2.0 × ATR(14)` below fill price.
  - **Take Profit**: `3.25R` (3.25:1 reward-to-risk target).
  - **Trailing / Lock-In Stop**: Moves to breakeven plus `+0.35%` (`to: "breakeven", value: "0.35"`) once unrealized profit reaches `1.5R`, covering round-trip `0.20%` spot commissions.
  - **Time Stop**: Closes any remaining open position after `54` hourly bars (2.25 days).

## Dataset & Assumptions

- **Generator**: `generate_data.py` (Python standard library only, fixed seed `20261242`, `2,000` hourly bars from `2025-01-01T00:00:00Z` to `2025-03-25T07:00:00Z`).
- **Fees**: `0.10%` maker / `0.10%` taker (`0.001` in `adausdt.json`).
- **Starting Balance**: `100,000.00 USDT` (`0.00 ADA`), cash account on `SIM`.
- **Engine Base Commit**: `a0e400c` (`main`, `Bytex.Cli`, .NET 10).

## How to Reproduce

Run all commands from the repository root:

```bash
# 1. Generate deterministic 1h ADA/USDT OHLCV dataset (seed 20261242, 2,000 bars)
python3 examples/community/devtino2605-aroon-vwap-roc-expansion/generate_data.py \
  --out ./tmp-aroon-vwap-roc-data

# 2. Build the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-aroon-vwap-roc \
  --file ./tmp-aroon-vwap-roc-data/adausdt.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-aroon-vwap-roc \
  --file ./tmp-aroon-vwap-roc-data/adausdt-1h.csv \
  --kind bars \
  --instrument "bx-market:v2/SIM/ADAUSDT" \
  --candle-series "bx-candle:v2/SIM/ADAUSDT/hour/1/last/provider" \
  --timestamp-format unix_ms

# 3. Validate the strategy document against the catalog (0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/devtino2605-aroon-vwap-roc-expansion/strategy.json \
  --catalog ./catalog-aroon-vwap-roc

# 4. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/devtino2605-aroon-vwap-roc-expansion/backtest.json \
  --output ./reports
```

The engine writes `reports/devtino2605-aroon-vwap-roc-expansion/result.json`, matching the committed `result.json` across all orders, fills, positions, equity curves, and performance metrics.

## Reported Results (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Backtest Period | `2025-01-01T00:00:00Z` → `2025-03-25T07:00:00Z` | 2,000 hourly bars |
| Starting Balance | `100,000.00` | USDT |
| Ending Balance | `102,774.71` (`102,774.7120`) | USDT |
| Net Realized PnL | `+2,774.71` (`+2.77%`) | USDT (net of fees) |
| Total Commissions | `717.29` (`717.2880`) | USDT (0.10% fee rate) |
| Total Orders / Fills | `66` orders / `44` fills | 22 closed positions, 0 open |
| Win Rate | `50.0%` | 11 winners / 11 losers |
| Max Drawdown | `889.87` (`0.88%`) | USDT |
| Profit Factor | `2.03` | Gross profit / gross loss |
| Expectancy | `+126.12` | USDT per closed trade |
| Sharpe / Sortino Ratio | `2.15` / `4.42` | Annualized (USDT equity) |
