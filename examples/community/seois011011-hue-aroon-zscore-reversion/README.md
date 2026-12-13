# Aroon Bull Regime + Rolling Z-Score Pullback + EMA Trend + ATR Exit

- **Author:** `seois011011-hue`
- **Market & Timeframe:** `SIM BTCUSDT` 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Document ID:** `community-seois011011-hue-aroon-zscore-reversion`

## Strategy Logic

Enters a long `0.25 BTC` market position when long-term trend and Aroon leadership remain bullish while a rolling 50-bar Z-score dips negative (`< -0.5`) for controlled pullback entries:

- **Entry Conditions (`cond.all`):**
  1. `Aroon(25).up > Aroon(25).down` (bullish Aroon regime)
  2. `ZScore(Close, 50).value < -0.5` (short-term statistical pullback below rolling mean)
  3. `Close > EMA(100).value` (macro uptrend intact)
  4. `risk.maxPositions(max=1, thisInstrumentOnly=true)`
- **Execution & Exit (`act.order` + `risk.exit`):**
  - Long entry size: `0.25 BTC` (Market)
  - Initial stop loss: `2.0 x ATR(14)`
  - Profit target: `2.5R`
  - Breakeven trail: activated at `1.2R` (`0%` offset)
  - Time stop: `80` bars

## Reproduce

Run from repository root:

```bash
dotnet run --project src/Bytex.Cli -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/seois011011-hue-aroon-zscore-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/seois011011-hue-aroon-zscore-reversion/backtest.json --output ./reports
```

## Verified Backtest Result (`result.json`)

- **Dataset:** `write-sample-catalog ./catalog 5000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` + `10 BTC`)
- **Iterations:** `5,000` (`0.783s`)
- **Orders:** `44`
- **Positions:** `14` (`14` closed, `0` open at end of dataset)
- **Win Rate:** `42.9 %` (`6` winners / `8` losers)
- **Average Duration:** `00:33:47.1428571`
- **Ending Balances:** `999,863.65 USDT` (`999863.64914`) / `10.00 BTC`
- **Net PnL:** `-136.35 USDT` (`-0.01%`, all realized)
- **Commissions / Fees:** `373.39 USDT` (`373.38586`)
- **Max Drawdown:** `207.41 USDT` (`0.02%`, `207.40635`)
- **Sharpe / Sortino:** `-8.18` / `-8.25`
- **Profit Factor / Expectancy:** `0.72` / `-9.74`
