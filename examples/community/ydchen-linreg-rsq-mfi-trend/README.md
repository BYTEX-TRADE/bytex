# Linear Regression R² MFI Trend (`ydchen-linreg-rsq-mfi-trend`)

A community strategy for the BYTEX Trading Engine Hackathon.

## Trading Idea & Market Regime
- **Market & Instrument**: BTC/USDT spot pair (`bx-market:v2/SIM/BTCUSDT`).
- **Timeframe**: 1-hour candles (`bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider`).
- **Market Regime**: Strong trending markets.

The strategy filters for high-probability trend continuation by requiring:
1. **Statistical Trend Strength**: Linear Regression over 20 bars (`ind.linreg`) must show a positive slope (`slope > 0`) and high coefficient of determination (`rSquared >= 0.65`).
2. **Persistence Confirmation**: The trend quality condition must be sustained for at least 2 consecutive bars via `cond.holdFor`.
3. **Volume-Weighted Momentum**: Money Flow Index (`ind.mfi`, 14-period) must be above 55, confirming volume influx backing the move.
4. **Safety & Circuit Breakers**:
   - Daily loss limit of 2% of balance (`risk.dailyLoss`).
   - Cooldown period of 8 bars after a loss (`risk.cooldown`).

## Position Sizing & Risk Rules
- **Sizing**: `riskPercent` mode risking 1.0% of portfolio equity per trade, capped at 25.0% maximum order balance allocation.
- **Initial Stop**: Anchored to the 20-bar lowest low (`level.range:low`) with a 2.0 ATR buffer.
- **Take-Profit Target**: 2.5R (2.5× the initial monetary risk).
- **Trailing Stop**: Automatically activates once the trade gains 1.0R, trailing at 2.0 ATR behind the price.
- **Time Stop**: Closes any trade unresolved after 72 bars (3 days).
- **Execution Phases**: Uses discrete `scan` and `manage` lifecycle phases with transition events (`buy:filled` and `protect:closed`).

## How to Reproduce

### 1. Validate the Strategy Document
From the repository root:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ydchen-linreg-rsq-mfi-trend/strategy.json
```
Output:
```text
Linear Regression R² MFI Trend: valid (0 warnings)
```

### 2. Populate Catalog & Run Backtest
```sh
# Generate or import the sample dataset
python3 data/generate_bars.py

# Import into local catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path data/catalog --file data/btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv -p data/catalog -f data/bars_1h.csv -k bars -i "bx-market:v2/SIM/BTCUSDT" --candle-series "bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider" --timestamp-format unix_ms

# Run backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ydchen-linreg-rsq-mfi-trend/backtest.json --output ./reports
```

## Reviewer Verification Figures
From the included `result.json` (over 250 hourly bars, `2026-01-01` to `2026-01-11`):

| Metric | Reported Value | Description |
|---|---|---|
| **Total Fills** | `7` | 4 entry market orders + 3 exit fills |
| **Total Orders** | `14` | Includes contingent stops/targets managed by engine |
| **Positions** | `4` (3 closed, 1 open) | Fully managed lifecycle |
| **Win Rate** | `100.0%` | 3 winners out of 3 closed positions |
| **Realized PnL** | `+3,546.89 USDT` | Net of trading fees |
| **Total Fees** | `156.86 USDT` | Taker and maker commissions |
| **Sharpe Ratio** | `9.44` | High risk-adjusted return on trend run |
| **Max Drawdown** | `0.31%` (`314.62 USDT`) | Tightly controlled adverse excursions |
