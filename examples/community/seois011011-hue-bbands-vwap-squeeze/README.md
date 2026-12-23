# Bollinger Upper Breakout + Daily VWAP + OBV Slope + Cooldown/Daily-Loss Exit

- **Author:** `seois011011-hue`
- **Market & Timeframe:** `SIM BTCUSDT` 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Document ID:** `community-seois011011-hue-bbands-vwap-squeeze`

## Strategy Logic

Enters a long `0.25 BTC` market position when price breaks out above volatility resistance with intraday value and volume-slope confirmation, gated by strict per-instrument and post-loss risk limits:

- **Entry Conditions (`cond.all`):**
  1. `Close > BBands(20, 2.0).upper` (upper Bollinger Band breakout)
  2. `Close > VWAP().value` (price holds above daily resetting VWAP)
  3. `Slope(OBV(), 5).value > 0` (positive 5-bar On-Balance Volume slope confirms buying flow)
  4. Risk Gate (`cond.all`):
     - `risk.maxPositions(max=1, thisInstrumentOnly=true)`
     - `risk.cooldown(bars=15, afterAnyClose=false)` (15-bar pause after any losing trade)
     - `risk.dailyLoss(limit=500, unit=quote)` (stops new entries if UTC daily realised loss reaches `500 USDT`)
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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/seois011011-hue-bbands-vwap-squeeze/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/seois011011-hue-bbands-vwap-squeeze/backtest.json --output ./reports
```

## Verified Backtest Result (`result.json`)

- **Dataset:** `write-sample-catalog ./catalog 5000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` + `10 BTC`)
- **Iterations:** `5,000` (`0.588s`)
- **Orders:** `182`
- **Positions:** `56` (`56` closed, `0` open at end of dataset)
- **Win Rate:** `35.7 %` (`20` winners / `36` losers)
- **Average Duration:** `00:51:45` (`3,105s`)
- **Ending Balances:** `999,273.29 USDT` (`999273.29304725`) / `10.00 BTC`
- **Net PnL:** `-726.71 USDT` (`-0.07%`, all realized)
- **Commissions / Fees:** `1,497.15 USDT` (`1497.15038524`)
- **Max Drawdown:** `736.03 USDT` (`0.07%`, `736.02772275`)
- **Sharpe / Sortino:** `-8.23` / `-8.67`
- **Profit Factor / Expectancy:** `0.62` / `-12.98`
