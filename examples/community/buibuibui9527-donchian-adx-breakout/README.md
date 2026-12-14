# Donchian-ADX Trend Breakout with ATR Trailing Stop

An original version 2 BYTEX strategy document (`strategy.json`) combining completed-bar Donchian Channel breakouts with ADX/+DI/−DI regime filtering, risk-percent position sizing with a balance ceiling, and an open-ended ATR trailing stop.

## Trading Idea & Rules

- **Market & Timeframe**: `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`).
- **Entry (Long, only when flat)**:
  1. Bar close crosses above the 30-bar Donchian upper channel (`ind.donchian`, `excludeCurrent: true`, confirmed on bar close).
  2. `ADX(14) > 22` filters out low-trend chop.
  3. `+DI > -DI` confirms bullish directional bias.
  4. `risk.cooldown` (10 bars after a losing close) is clear.
- **Position Sizing**: `riskPercent` at `1.0%` of balance against the Donchian lower-band stop, capped by `maxPercentOfBalance: 25%`.
- **Exit & Risk Management (`risk.exit`)**:
  - **Initial stop-loss**: Donchian lower band minus `0.5 × ATR(14)`.
  - **Take-profit**: None (`target.unit: "none"`) so trend moves can extend.
  - **Trailing stop**: Activates after `+1R` profit and trails `2.0 × ATR(14)` behind bar close.
  - **Time stop**: `240` bars (`timeStopBars: 240`).

## Reproducing the Run

Tested on engine commit `a0e400c3438e29dd0839bca6b081491c097606b2` (`.NET 10.0.405`) using the deterministic built-in 5,000-bar synthetic catalog:

```sh
# 1. Generate the reproducible 5,000-bar BTCUSDT catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the strategy document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/buibuibui9527-donchian-adx-breakout/strategy.json --catalog ./catalog

# 3. Run the backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/buibuibui9527-donchian-adx-breakout/backtest.json --output ./reports
```

## Verified Results (`result.json`)

- **Validation**: `valid (0 warnings)`
- **Backtest Window**: `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z` (`5,000` 1m bars)
- **Starting Balances**: `1,000,000.00 USDT`, `10.00 BTC`
- **Total Orders / Positions**: `117` orders, `14` positions (`13` closed, `1` open; `69.2%` win rate; `0` faulted strategies)
- **Ending Balances**: `760,934.67485041 USDT`, `14.394910 BTC`
- **Realized PnL**: `+14,419.51890515 USDT` (`Total PnL: +13,747.96113051 USDT`, `+1.37%`)
- **Total Commissions**: `6,816.56995071 USDT`
- **Max Drawdown**: `5,339.27019079 USDT` (`0.52%`)
- **Profit Factor / Sharpe**: `3.72` / `7.01`
