# Ichimoku Kumo Cloud Breakout + CCI Momentum + ATR Exit

- **Strategy ID:** `community-seois011011-hue-ichimoku-cci-breakout`
- **Name:** `IchimokuCciBreakout-001`
- **Market:** `bx-market:v2/SIM/BTCUSDT` (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`, 1m bars)
- **Author:** `@seois011011-hue`
- **Engine Commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`

## Trading Idea

A trend-breakout strategy on 1-minute simulated `BTCUSDT` candles combining Ichimoku Kumo cloud structure, Tenkan/Kijun momentum alignment, and Commodity Channel Index (CCI) impulse filtering:

- **Entry (`cond.all`):**
  1. `Close > Ichimoku(9, 26, 52).cloudTop` (price breaks above the active Kumo cloud)
  2. `Ichimoku(9, 26, 52).conversion > Ichimoku(9, 26, 52).base` (Tenkan-sen above Kijun-sen)
  3. `CCI(20) > 100` (strong positive Commodity Channel Index momentum)
  4. `risk.maxPositions(max=1, thisInstrumentOnly=true)` (at most 1 open position on `BTCUSDT`)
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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/seois011011-hue-ichimoku-cci-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/seois011011-hue-ichimoku-cci-breakout/backtest.json --output ./reports
```

## Verified Backtest Result (`result.json`)

- **Dataset:** `write-sample-catalog ./catalog 5000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` + `10 BTC`)
- **Iterations:** `5,000` (`1.104s`)
- **Orders:** `220`
- **Positions:** `68` (`67` closed, `1` open at end of dataset)
- **Win Rate:** `32.8 %` (`22` winners / `45` losers)
- **Average Duration:** `00:50:47.4626865`
- **Ending Balances:** `996,302.86 USDT` (`996302.86359241`) / `10.05 BTC` (`10.045043`)
- **Net PnL:** `-1,106.08 USDT` (`-0.11%`, `-1,099.38` realized, `-6.70` unrealized)
- **Commissions / Fees:** `1,809.72 USDT` (`1809.72082058`)
- **Max Drawdown:** `1,124.92 USDT` (`0.11%`, `1124.91840983`)
- **Sharpe / Sortino:** `-10.84` / `-10.44`
- **Profit Factor / Expectancy:** `0.57` / `-15.44`
