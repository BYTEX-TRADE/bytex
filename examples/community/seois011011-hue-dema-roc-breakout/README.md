# DEMA Crossover + Rate of Change Momentum + Daily Loss Guard ATR Exit

- **Author:** `seois011011-hue`
- **Market & Timeframe:** `SIM BTCUSDT` 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Document ID:** `community-seois011011-hue-dema-roc-breakout`

## Strategy Logic

Enters a long `0.25 BTC` market position when fast `DEMA(12)` crosses above slow `DEMA(36)` alongside positive 10-bar Rate of Change momentum, guarded by single-position limit and a `500 USDT` realized daily loss limit:

- **Entry Conditions (`cond.all`):**
  1. `DEMA(12).value` crosses `above` `DEMA(36).value` (`cond.cross`)
  2. `ROC(10).value > 0.05` (positive rate of change confirmation)
  3. `risk.maxPositions(max=1, thisInstrumentOnly=true)`
  4. `risk.dailyLoss(limit=500, unit="quote")`
- **Execution & Exit (`act.order` + `risk.exit`):**
  - Long entry size: `0.25 BTC` (Market)
  - Initial stop loss: `2.0 x ATR(14)`
  - Profit target: `2.5R`
  - Breakeven trail: activated at `1.2R` (`0%` offset)
  - Time stop: `90` bars

## Reproduce

Run from repository root:

```bash
dotnet run --project src/Bytex.Cli -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/seois011011-hue-dema-roc-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/seois011011-hue-dema-roc-breakout/backtest.json --output ./reports
```

## Verified Backtest Result (`result.json`)

- **Dataset:** `write-sample-catalog ./catalog 5000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` + `10 BTC`)
- **Iterations:** `5,000` (`1.031s`)
- **Orders:** `189`
- **Positions:** `59` (`59` closed, `0` open at end of dataset)
- **Win Rate:** `39.0 %` (`23` winners / `36` losers)
- **Average Duration:** `00:45:17.2881355`
- **Ending Balances:** `999,421.31 USDT` (`999421.31220822`) / `10.00 BTC`
- **Net PnL:** `-578.69 USDT` (`-0.06%`, all realized)
- **Commissions / Fees:** `1,567.51 USDT` (`1567.51170396`)
- **Max Drawdown:** `691.32 USDT` (`0.07%`, `691.32117813`)
- **Sharpe / Sortino:** `-6.86` / `-7.77`
- **Profit Factor / Expectancy:** `0.71` / `-9.81`
