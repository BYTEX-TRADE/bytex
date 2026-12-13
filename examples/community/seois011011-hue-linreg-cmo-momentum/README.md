# Linear Regression R-Squared Trend + Chande Momentum + Cooldown ATR Exit

- **Author:** `seois011011-hue`
- **Market & Timeframe:** `SIM BTCUSDT` 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Document ID:** `community-seois011011-hue-linreg-cmo-momentum`

## Strategy Logic

Enters a long `0.25 BTC` market position when 20-bar Linear Regression slope is positive with strong R-squared fit and Chande Momentum Oscillator confirms upward momentum, gated by single-position limit and post-loss cooldown:

- **Entry Conditions (chained `cond.all`):**
  1. `LinearRegression(20).slope > 0` (positive regression trend slope)
  2. `LinearRegression(20).rSquared > 0.20` (sufficiently linear trend fit)
  3. `CMO(14).value > 20` (positive Chande Momentum Oscillator)
  4. `risk.maxPositions(max=1, thisInstrumentOnly=true)` & `risk.cooldown(bars=10, afterAnyClose=false)`
- **Execution & Exit (`act.order` + `risk.exit`):**
  - Long entry size: `0.25 BTC` (Market)
  - Initial stop loss: `1.8 x ATR(14)`
  - Profit target: `2.2R`
  - Breakeven trail: activated at `1.0R` (`0%` offset)
  - Time stop: `75` bars

## Reproduce

Run from repository root:

```bash
dotnet run --project src/Bytex.Cli -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/seois011011-hue-linreg-cmo-momentum/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/seois011011-hue-linreg-cmo-momentum/backtest.json --output ./reports
```

## Verified Backtest Result (`result.json`)

- **Dataset:** `write-sample-catalog ./catalog 5000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` + `10 BTC`)
- **Iterations:** `5,000` (`1.454s`)
- **Orders:** `301`
- **Positions:** `96` (`95` closed, `1` open at end of dataset)
- **Win Rate:** `35.8 %` (`34` winners / `61` losers)
- **Average Duration:** `00:34:18.9473684`
- **Ending Balances:** `983,949.79 USDT` (`983949.79418166`) / `10.25 BTC`
- **Net PnL:** `-1,669.18 USDT` (`-0.17%`, `-1,676.69` realized / `+7.51` unrealized)
- **Commissions / Fees:** `2,546.19 USDT` (`2546.19417516`)
- **Max Drawdown:** `1,712.96 USDT` (`0.17%`, `1712.96393084`)
- **Sharpe / Sortino:** `-20.15` / `-13.13`
- **Profit Factor / Expectancy:** `0.50` / `-17.50`
