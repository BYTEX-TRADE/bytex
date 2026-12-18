# VWAP & RSI Trend-Pullback

## Strategy Idea
This strategy enters long positions during intraday momentum pullbacks within an established uptrend. It requires price to hold above the daily resetting Volume-Weighted Average Price (ind.vwap) while the 14-period Relative Strength Index (ind.rsi) dips below `35`. To prevent overtrading during choppy price action, a post-loss cooldown (isk.cooldown) blocks new entries for 5 bars after any losing position closes.

## Market & Timeframe
- **Instrument:** `bx-market:v2/SIM/BTCUSDT`
- **Timeframe:** 1-minute bars (`step: 1`, `aggregation: "minute"`)
- **Mode:** Constant run mode (`repeat.enabled = true`) with phase transitions between `entry` and `manage`

## Risk Rules
- **Position Sizing:** Fixed `0.25` BTC per entry (`onlyWhenFlat: true`)
- **Stop Loss:** `1.5 x ATR(14)` below entry price (`risk.exit` with `anchor: "entry"`)
- **Profit Target:** `2.0 x R` (`3.0 x ATR(14)`) above entry price
- **Post-Loss Cooldown:** `5` bars (`risk.cooldown`) before re-arming the entry gate after a losing exit

## Reproduce the Run
- **Engine Commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Dataset:** 3,000 synthetic 1-minute bars generated deterministically via `Bytex.Examples` (`TestData.RandomWalkBars` for `bx-market:v2/SIM/BTCUSDT`)

Run from the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/vwap-rsi-trend-pullback/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 3000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/vwap-rsi-trend-pullback/backtest.json
```

## Backtest Results (`result.json`)
- **Iterations / Bars:** `3000`
- **Total Events / Orders / Positions:** `107` events, `24` orders, `8` closed positions (`0` faulted strategies)
- **Starting Balance:** `1,000,000 USDT` / `10 BTC`
- **Ending Balance:** `999,668.86086305 USDT` / `10.000000 BTC`
- **Realized PnL:** `-331.13913695 USDT` (`-0.0331%`)
- **Total Commissions:** `206.11754341 USDT`
- **Max Drawdown:** `352.00368445 USDT` (`0.0352%`)
- **Profit Factor:** `0.0880`

> **Note:** `equityCurves` was trimmed from the committed `result.json` to keep the pull request diff concise and reviewable. Running the backtest command above regenerates the full output locally.
