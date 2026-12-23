# Keltner Upper Breakout + MACD Histogram Momentum + ATR Exit

- **Strategy ID:** `community-seois011011-hue-macd-keltner-momentum`
- **Name:** `MacdKeltnerMomentum-001`
- **Market:** `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`, 1m bars)
- **Author:** `@seois011011-hue`
- **Engine Commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`

## Trading Idea

A momentum-confirmed volatility breakout long strategy on 1-minute simulated `BTCUSDT` candles:

- **Entry (`cond.all`):**
  1. `Close > KeltnerUpper(20, 1.5, atrPeriod=14)` (price breaks above the upper Keltner Channel)
  2. `MACD(12, 26, 9).value > MACD.signal` (MACD line above signal line)
  3. `MACD(12, 26, 9).histogram > 0` (positive MACD histogram momentum)
  4. `risk.maxPositions(max=1, thisInstrumentOnly=true)` (at most 1 open position on `BTCUSDT`)
- **Execution & Exit (`act.order` + `risk.exit`):**
  - Long entry size: `0.25 BTC`
  - Initial stop loss: `2.0 x ATR(14)`
  - Profit target: `2.0R`
  - Breakeven trail: activated at `1.0R` (`0%` offset)
  - Time stop: `75` bars

## Reproduce

Run from repository root:

```bash
dotnet run --project src/Bytex.Cli -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate examples/community/seois011011-hue-macd-keltner-momentum/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate examples/community/seois011011-hue-macd-keltner-momentum/backtest.json
dotnet run --project src/Bytex.Cli -- backtest examples/community/seois011011-hue-macd-keltner-momentum/backtest.json --catalog ./catalog
```

## Verified Backtest Result (`result.json`)

- **Dataset:** `write-sample-catalog ./catalog 5000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` + `10 BTC`)
- **Iterations:** `5,000` (`0.857s`)
- **Orders:** `151`
- **Positions:** `46` (`46` closed, `0` open)
- **Win Rate:** `37.0 %` (`17` winners / `29` losers)
- **Average Duration:** `00:44:26.0869565`
- **Ending Balances:** `999,547.18 USDT` (`999547.17920214`) / `10.000000 BTC`
- **Net PnL:** `-452.82 USDT` (`-0.05%`, `-452.82079786` realized, `0.00` unrealized)
- **Commissions / Fees:** `1,230.50 USDT` (`1230.49776196`)
- **Max Drawdown:** `616.52 USDT` (`0.06%`, `616.52382583`)
- **Sharpe / Sortino:** `-6.11` / `-7.23`
- **Profit Factor / Expectancy:** `0.64` / `-9.84`
