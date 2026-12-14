# Ichimoku Cloud and Linear Regression Slope Trend Follower

An original version 2 BYTEX strategy document (`strategy.json`) combining Ichimoku Kinko Hyo cloud breakout structure with least-squares linear regression slope and `R²` goodness-of-fit filtering, ATR-buffered cloud-bottom stops, and an ATR trailing stop.

## Trading Idea & Rules

- **Market & Timeframe**: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Entry (Long, only when flat)**:
  1. Bar close is above the current-bar Ichimoku cloud top (`ichi:cloudTop`, `9/26/52`).
  2. Tenkan-sen (`ichi:conversion`) crosses above Kijun-sen (`ichi:base`) on bar close.
  3. 25-bar least-squares linear regression slope (`reg:slope`) is positive (`> 0`).
  4. Linear regression fit (`reg:rSquared > 0.35`) filters out noisy whipsaw drifts.
- **Position Sizing**: `riskPercent` at `1.0%` of balance against the cloud-bottom stop, capped at `maxPercentOfBalance: 25%`.
- **Exit & Risk Management (`risk.exit`)**:
  - **Stop-loss**: Ichimoku cloud bottom minus `0.5 × ATR(14)`.
  - **Profit target**: `3.0R`.
  - **Trailing stop**: Trails `2.0 × ATR(14)` behind close after `+1.0R`.
  - **Time stop**: `300` bars.

## Reproducing the Run

Tested on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` (`.NET 10.0.405`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buibuibui9527-ichimoku-linreg-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buibuibui9527-ichimoku-linreg-trend/backtest.json --output ./reports
```

## Verified Results (`result.json`)

- **Validation**: `valid (0 warnings)`
- **Backtest Window**: `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` (`5,000` 1m bars)
- **Starting Balances**: `1,000,000.00 USDT`, `10.00 BTC`
- **Total Orders / Positions**: `12` orders, `4` positions (`4` closed, `0` open; `100.0%` win rate; `0` faulted strategies)
- **Ending Balances**: `1,007,663.31799342 USDT`, `10.000000 BTC`
- **Realized PnL**: `+7,663.31799344 USDT` (`+0.766%`)
- **Total Commissions**: `2,016.26323926 USDT`
- **Max Drawdown**: `1,061.76105627 USDT` (`0.106%`)
- **Sharpe Ratio / Expectancy**: `16.49` / `+1,915.83 USDT`
