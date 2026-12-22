# PSAR-ADX Multi-Regime MFI Pullback Continuation (`devtino2605-psar-adx-mfi-continuation`)

A long-only Bytex v2 document strategy for **LINK/USDT (1h spot)** that isolates established directional uptrends using an `EMA(50)` structural floor, bullish `Parabolic SAR(0.02, 0.20)` trailing regime, and `ADX(14) >= 22` with `+DI > -DI`, then enters on shallow volume-weighted order-flow resets (`MFI(10) <= 45`) while flat.

## Strategy Logic

- **Market & Input**: `bx-market:v2/SIM/LINKUSDT` (1-hour `last` candles, `bx-candle:v2/SIM/LINKUSDT/hour/1/last/provider`).
- **Entry Conditions (`entry` phase — all five checks must hold simultaneously via chained `cond.all` gates)**:
  1. **Macro structural trend floor**: `Close > EMA(50)` (`ind.ema`), keeping the strategy flat during sustained intermediate markdowns.
  2. **Adaptive trailing stop regime**: `ParabolicSAR(0.02, 0.20).direction > 0` (`ind.psar`), requiring the accelerating parabolic stop to sit beneath price rather than overhead.
  3. **Directional trend strength**: `ADX(14) >= 22` (`ind.adx`), filtering out low-conviction range chop.
  4. **Directional movement dominance**: `PlusDI(14) > MinusDI(14)` (`ind.adx:plusDi > ind.adx:minusDi`), confirming buyers control directional expansion.
  5. **Volume-weighted pullback reload trigger**: `MFI(10) <= 45` (`ind.mfi`), timing entries on short-term money-flow pullbacks inside the active bullish regime rather than chasing overbought spikes.
- **Position Sizing**: Fixed `800.0 LINK` per trade on a `100,000.00 USDT` cash account (`onlyWhenFlat: true`).
- **Risk & Exit Rules (`manage` phase via `risk.exit`)**:
  - **Stop Loss**: `2.0 × ATR(14)` below fill price.
  - **Take Profit**: `3.0R` (3:1 reward-to-risk target).
  - **Trailing / Lock-In Stop**: Moves to breakeven plus `+0.35%` (`to: "breakeven", value: "0.35"`) once unrealized profit reaches `1.5R`, covering round-trip `0.20%` spot commissions.
  - **Time Stop**: Closes any remaining open position after `48` hourly bars (2 days).

## Dataset & Assumptions

- **Generator**: `generate_data.py` (Python standard library only, fixed seed `20261241`, `2,000` hourly bars from `2025-01-01T00:00:00Z` to `2025-03-25T07:00:00Z`).
- **Fees**: `0.10%` maker / `0.10%` taker (`0.001` in `linkusdt.json`).
- **Starting Balance**: `100,000.00 USDT` (`0.00 LINK`), cash account on `SIM`.
- **Engine Base Commit**: `a0e400c` (`main`, `Bytex.Cli`, .NET 10).

## How to Reproduce

Run all commands from the repository root:

```bash
# 1. Generate deterministic 1h LINK/USDT OHLCV dataset (seed 20261241, 2,000 bars)
python3 examples/community/devtino2605-psar-adx-mfi-continuation/generate_data.py \
  --out ./tmp-psar-adx-mfi-data

# 2. Build the local Parquet catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument \
  --path ./catalog-psar-adx-mfi \
  --file ./tmp-psar-adx-mfi-data/linkusdt.json

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-psar-adx-mfi \
  --file ./tmp-psar-adx-mfi-data/linkusdt-1h.csv \
  --kind bars \
  --instrument "bx-market:v2/SIM/LINKUSDT" \
  --candle-series "bx-candle:v2/SIM/LINKUSDT/hour/1/last/provider" \
  --timestamp-format unix_ms

# 3. Validate the strategy document against the catalog (0 warnings)
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/devtino2605-psar-adx-mfi-continuation/strategy.json \
  --catalog ./catalog-psar-adx-mfi

# 4. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/devtino2605-psar-adx-mfi-continuation/backtest.json \
  --output ./reports
```

The engine writes `reports/devtino2605-psar-adx-mfi-continuation/result.json`, matching the committed `result.json` across all orders, fills, positions, equity curves, and performance metrics.

## Reported Results (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Backtest Period | `2025-01-01T00:00:00Z` → `2025-03-25T07:00:00Z` | 2,000 hourly bars |
| Starting Balance | `100,000.00` | USDT |
| Ending Balance | `107,989.20` (`107,989.2024`) | USDT |
| Net Realized PnL | `+7,989.20` (`+7.99%`) | USDT (net of fees) |
| Total Commissions | `739.60` (`739.5976`) | USDT (0.10% fee rate) |
| Total Orders / Fills | `39` orders / `26` fills | 13 closed positions, 0 open |
| Win Rate | `76.9%` | 10 winners / 3 losers |
| Max Drawdown | `719.26` (`0.68%`) | USDT |
| Profit Factor | `6.89` | Gross profit / gross loss |
| Expectancy | `+614.55` | USDT per closed trade |
| Sharpe / Sortino Ratio | `4.98` / `20.22` | Annualized (USDT equity) |
