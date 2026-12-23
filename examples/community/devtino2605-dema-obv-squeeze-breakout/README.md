# DEMA-Gated Bollinger-Keltner Squeeze OBV Breakout (`devtino2605-dema-obv-squeeze-breakout`)

A long-only Bytex v2 document strategy for **SOL/USDT (1h spot)** that captures upside volatility-compression breakouts above the upper Bollinger Band while the lower Bollinger Band remains compressed inside the Keltner Channel, gated by a low-lag Double Exponential Moving Average trend filter, positive On-Balance Volume accumulation slope, and ADX directional strength.

## Strategy Logic

- **Market & Input**: `bx-market:v2/SIM/SOLUSDT` (1-hour `last` candles, `bx-candle:v2/SIM/SOLUSDT/hour/1/last/provider`).
- **Entry Conditions (`entry` phase — all five checks must hold simultaneously via chained `cond.all` gates)**:
  1. **Low-lag trend filter**: `DEMA(21) > DEMA(55)` (`ind.dema`), keeping the strategy flat during sustained bearish markdowns with lower phase lag than standard EMAs.
  2. **Lower-band squeeze compression**: `BollingerLower(20, 2.0) > KeltnerLower(20, 1.8, atrPeriod=14)` (`ind.bbands`, `ind.keltner`), confirming volatility compression prior to expansion.
  3. **Upside breakout trigger**: `Close > BollingerUpper(20, 2.0)` (`ind.bbands`), firing on the upward range expansion bar.
  4. **Volume accumulation confirmation**: `Slope(OBV, lookback=8) > 0` (`ind.obv` → `ind.slope`), requiring positive on-balance volume flow behind the breakout.
  5. **Directional strength gate**: `ADX(14) >= 18` (`ind.adx`), filtering out weak low-conviction chop.
- **Position Sizing**: Fixed `75.0 SOL` per trade on a `100,000.00 USDT` cash account (`onlyWhenFlat: true`).
- **Risk & Exit Rules (`manage` phase via `risk.exit`)**:
  - **Stop Loss**: `2.0 × ATR(14)` below entry price.
  - **Take Profit**: `3.5R` (asymmetric 3.5:1 reward-to-risk target).
  - **Trailing Stop**: Moves to breakeven (`0R`) once unrealized profit reaches `1.5R`.
  - **Time Stop**: Closes any remaining open position after `60` hourly bars (2.5 days).

## Dataset & Assumptions

- **Generator**: `generate_data.py` (Python standard library only, fixed seed `20261221`, `2,160` hourly bars from `2025-01-01T00:00:00Z` to `2025-03-31T23:00:00Z`).
- **Fees**: `0.10%` maker / `0.10%` taker (`0.001` in `solusdt.json`).
- **Starting Balance**: `100,000.00 USDT` (`0.00 SOL`), cash account on `SIM`.
- **Engine Base Commit**: `main` (`Bytex.Cli`, .NET 10).

## How to Reproduce

Run all commands from the repository root:

```bash
# 1. Generate deterministic 1h SOL/USDT OHLCV dataset (seed 20261221, 2,160 bars)
python3 examples/community/devtino2605-dema-obv-squeeze-breakout/generate_data.py \
  --out ./tmp-dema-obv-squeeze-data

# 2. Build the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-dema-obv-squeeze \
  --file ./tmp-dema-obv-squeeze-data/solusdt.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-dema-obv-squeeze \
  --file ./tmp-dema-obv-squeeze-data/solusdt-1h.csv \
  --kind bars \
  --instrument "bx-market:v2/SIM/SOLUSDT" \
  --candle-series "bx-candle:v2/SIM/SOLUSDT/hour/1/last/provider" \
  --timestamp-format unix_ms

# 3. Validate the strategy document against the catalog (0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/devtino2605-dema-obv-squeeze-breakout/strategy.json \
  --catalog ./catalog-dema-obv-squeeze

# 4. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/devtino2605-dema-obv-squeeze-breakout/backtest.json \
  --output ./reports
```

The engine writes `reports/devtino2605-dema-obv-squeeze-breakout/result.json`, matching the committed `result.json` across all orders, fills, positions, equity curves, and performance metrics.

## Reported Results (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Backtest Period | `2025-01-01T00:00:00Z` → `2025-03-31T23:00:00Z` | 2,160 hourly bars |
| Starting Balance | `100,000.00` | USDT |
| Ending Balance | `104,600.30` (`104,600.29825`) | USDT |
| Net Realized PnL | `+4,600.30` (`+4.60%`) | USDT (net of fees) |
| Total Commissions | `507.95` (`507.95175`) | USDT (0.10% fee rate) |
| Total Orders / Fills | `58` orders / `38` fills | 19 closed positions, 0 open |
| Win Rate | `47.4%` | 9 winners / 10 losers |
| Max Drawdown | `1,103.49` (`1.04%`) | USDT |
| Profit Factor | `2.80` | Gross profit / gross loss |
| Expectancy | `+242.12` | USDT per closed trade |
| Sharpe / Sortino Ratio | `3.37` / `7.64` | Annualized (USDT equity) |
