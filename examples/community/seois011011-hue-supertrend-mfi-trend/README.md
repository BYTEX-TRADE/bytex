# Supertrend Regime + HMA Breakout + MFI Volume Filter

- **Strategy ID:** `community-seois011011-hue-supertrend-mfi-trend`
- **Name:** `SupertrendMfiTrend-001`
- **Market:** `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`, 1m bars)
- **Author:** `@seois011011-hue`
- **Engine Commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`

## Trading Idea

A regime-filtered trend-following breakout strategy on 1-minute simulated `BTCUSDT` candles combining volatility regime direction, low-lag moving-average crossover, and volume-weighted momentum:

- **Entry (`cond.all`):**
  1. `Supertrend(10, 2.5).direction > 0` (bullish Supertrend regime)
  2. `Close` crosses above `HMA(21)` (`cond.cross`, `direction: "above"`)
  3. `MFI(14) > 50` (positive Money Flow Index volume confirmation)
  4. `risk.maxPositions(max=1, thisInstrumentOnly=true)` (at most 1 open position on `BTCUSDT`)
- **Execution & Exit (`act.order` + `risk.exit`):**
  - Long entry size: `0.25 BTC` (Market)
  - Initial stop loss: `1.8 x ATR(14)`
  - Profit target: `2.2R`
  - Breakeven trail: activated at `1.0R` (`0%` offset)
  - Time stop: `80` bars

## Reproduce

Run from repository root:

```bash
dotnet run --project src/Bytex.Cli -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/seois011011-hue-supertrend-mfi-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/seois011011-hue-supertrend-mfi-trend/backtest.json --output ./reports
```

## Verified Backtest Result (`result.json`)

- **Dataset:** `write-sample-catalog ./catalog 5000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` + `10 BTC`)
- **Iterations:** `5,000` (`1.144s`)
- **Orders:** `191`
- **Positions:** `60` (`60` closed, `0` open)
- **Win Rate:** `31.7 %` (`19` winners / `41` losers)
- **Average Duration:** `00:41:10`
- **Ending Balances:** `999,026.02 USDT` (`999026.02456828`) / `10.000000 BTC`
- **Net PnL:** `-973.98 USDT` (`-0.10%`, `-973.97543172` realized, `0.00` unrealized)
- **Commissions / Fees:** `1,601.06 USDT` (`1601.06021478`)
- **Max Drawdown:** `1,003.56 USDT` (`0.10%`, `1003.55644172`)
- **Sharpe / Sortino:** `-17.36` / `-12.45`
- **Profit Factor / Expectancy:** `0.51` / `-16.23`
