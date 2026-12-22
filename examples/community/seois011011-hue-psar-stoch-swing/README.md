# Hull MA + Parabolic SAR Trend + Stochastics Pullback Cross + ATR Exit

- **Author:** `seois011011-hue`
- **Market & Timeframe:** `SIM BTCUSDT` 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Document ID:** `community-seois011011-hue-psar-stoch-swing`

## Strategy Logic

Enters a long `0.25 BTC` market position during aligned fast trend + SAR bullish regimes when a short-term Stochastics pullback turns higher before hitting overbought territory:

- **Entry Conditions (`cond.all`):**
  1. `Close > HMA(50).value` (price holds above 50-bar Hull Moving Average)
  2. `PSAR(0.02, 0.2).direction > 0` (Parabolic SAR is in bullish regime)
  3. `Stochastics(14, 3).k` crosses `above` `Stochastics(14, 3).d` (`cond.cross`)
  4. `Stochastics(14, 3).k < 65` (avoids chasing overbought swings)
  5. `risk.maxPositions(max=1, thisInstrumentOnly=true)` (at most 1 open position on `BTCUSDT`)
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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/seois011011-hue-psar-stoch-swing/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/seois011011-hue-psar-stoch-swing/backtest.json --output ./reports
```

## Verified Backtest Result (`result.json`)

- **Dataset:** `write-sample-catalog ./catalog 5000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`, starting balances `1,000,000 USDT` + `10 BTC`)
- **Iterations:** `5,000` (`0.431s`)
- **Orders:** `133`
- **Positions:** `43` (`42` closed, `1` open at end of dataset)
- **Win Rate:** `35.7 %` (`15` winners / `27` losers)
- **Average Duration:** `00:34:21.4285714`
- **Ending Balances:** `997,673.70 USDT` (`997673.70447222`) / `10.03 BTC` (`10.028423`)
- **Net PnL:** `-691.29 USDT` (`-0.07%`, `-689.73` realized, `-1.55` unrealized)
- **Commissions / Fees:** `1,130.83 USDT` (`1130.83439467`)
- **Max Drawdown:** `757.96 USDT` (`0.08%`, `757.96241427`)
- **Sharpe / Sortino:** `-8.16` / `-8.14`
- **Profit Factor / Expectancy:** `0.51` / `-15.78`
