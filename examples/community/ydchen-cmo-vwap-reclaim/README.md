# CMO VWAP Bands Reclaim (`ydchen-cmo-vwap-reclaim`)

A community strategy for the BYTEX Trading Engine Hackathon.

## Trading Idea & Market Regime
- **Market & Instrument**: BTC/USDT spot pair (`bx-market:v2/SIM/BTCUSDT`).
- **Timeframe**: 15-minute candles (`bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider`).
- **Market Regime**: Mean-reverting & cyclical ranging markets.

The strategy targets intraday liquidity sweeps and mean-reversion reclaims during active market hours:
1. **Severe Momentum Exhaustion**: Chande Momentum Oscillator (`ind.cmo`, 14-period) drops to severe oversold territory (`cmo <= -40`).
2. **Band Penetration & Reclaim**: Price pierces below the lower standard-deviation band of daily VWAP (`level.vwapBands:lower`, 1.5σ) and crosses back above it (`cond.cross` direction `above` confirmed at `barClose`).
3. **Rejection Price Action**: The reclaim bar must form a bullish Pin Bar (`cond.pattern.pinBar`, lower wick >= 60% of total range, body <= 35%), proving active buyer absorption.
4. **Time-of-Day Filter**: Entries are strictly restricted to the core European/US trading window (`06:00` to `22:00` UTC via `cond.time.window`).
5. **Circuit Breakers**: Daily portfolio loss capped at 2.0% (`risk.dailyLoss`).

## Position Sizing & Risk Rules
- **Sizing**: Fixed size of 0.25 BTC per trade (`onlyWhenFlat: true`).
- **Initial Stop**: Placed under the lower VWAP band (`level.vwapBands:lower`) with a 1.2 ATR buffer.
- **Target**: The central daily VWAP benchmark (`level.vwapBands:vwap`).
- **Trailing Stop**: Activates once profit reaches 1.0R, immediately locking in breakeven (`to: "breakeven", value: 0`).
- **Time Stop**: Automatically exits any trade unresolved after 24 bars (6 hours).
- **Execution Phases**: Manages lifecycle through discrete `scan` and `manage` phases triggered on `buy:filled` and `protect:closed`.

## How to Reproduce

### 1. Validate the Strategy Document
From the repository root:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ydchen-cmo-vwap-reclaim/strategy.json
```
Output:
```text
CMO VWAP Bands Reclaim: valid (0 warnings)
```

### 2. Populate Catalog & Run Backtest
```sh
# Generate or import the sample dataset
python3 data/generate_bars.py

# Import into local catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path data/catalog --file data/btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv -p data/catalog -f data/bars_15m.csv -k bars -i "bx-market:v2/SIM/BTCUSDT" --candle-series "bx-candle:v2/SIM/BTCUSDT/minute/15/last/provider" --timestamp-format unix_ms

# Run backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ydchen-cmo-vwap-reclaim/backtest.json --output ./reports
```

## Reviewer Verification Figures
From the included `result.json` (over 480 15m bars, `2026-01-01` to `2026-01-05`):

| Metric | Reported Value | Description |
|---|---|---|
| **Total Fills** | `10` | 5 entries + 5 target exits |
| **Total Orders** | `15` | Includes dynamic stops/targets |
| **Positions** | `5` (5 closed, 0 open) | 100% completed trade lifecycles |
| **Win Rate** | `100.0%` | 5 winners out of 5 trades |
| **Average Duration** | `1h 12m` | Quick intraday mean-reversion turnaround |
| **Realized PnL** | `+93.77 USDT` | Net gain on 0.25 BTC fixed lot |
| **Total Fees** | `75.73 USDT` | Taker entry and maker limit exit fees |
| **Max Drawdown** | `0.01%` (`12.03 USDT`) | Negligible intra-trade drawdown |
| **Sharpe Ratio** | `194.81` | Exceptional risk-adjusted consistency |
