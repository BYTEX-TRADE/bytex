# Donchian Breakout + ADX Trend Filter + ATR Trailing Stop

An original version 2 `StrategyDocument` trend-following breakout strategy for `SIM` `BTCUSDT` 1-minute bars (`bx-market:v2/SIM/BTCUSDT`).

## Trading Idea

Raw channel breakouts suffer heavy whipsaw losses during flat rangebound chop. This strategy enters long only when price closes above the prior-bar 20-period Donchian upper channel (`excludeCurrent: true`, preventing self-inclusion) AND `ADX(14) > 20` confirms directional trend strength with `+DI > -DI`, then attaches dynamic volatility-scaled risk management (`2.0 x ATR(14)` stop, `2.2R` target, `1.0R` breakeven trail, and `90`-bar time stop).

- **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Entry Rule (`cond.all`):**
  1. `Close > DonchianUpper(20, excludeCurrent=true)`
  2. `ADX(14) > 20` (`adxMin`)
  3. `+DI > -DI` (`ind.adx` directional bias)
  4. `risk.maxPositions(max=1, thisInstrumentOnly=true)` is satisfied
- **Order & Risk Management (`act.order` + `risk.exit`):**
  - Enters long with a fixed `0.25 BTC` market order (`onlyWhenFlat: true`)
  - Initial stop loss placed at `entry - 2.0 x ATR(14)` (`atrStopMultiple`)
  - Profit target placed at `2.2R` (`targetR`)
  - Trails stop to breakeven (`0%` offset) once open profit reaches `1.0R`
  - Exits stalled positions automatically after `90` bars (`timeStopBars`)

## Input Dataset & Engine Revision

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Dataset generator:** deterministic 5,000-bar synthetic sample from `Bytex.Examples` (`write-sample-catalog ./catalog 5000`, `2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z`, taker fee `0.1%`, starting balances `1000000 USDT`, `10 BTC`)

## Reproduce the Run

Run from the repository root (`bytex`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/seois011011-hue-donchian-adx-trend/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/seois011011-hue-donchian-adx-trend/backtest.json \
  --output ./reports
```

The engine writes `./reports/seois011011-hue-donchian-adx-trend/result.json`, matching `result.json` identically across repeated runs.

## Verified Backtest Figures (`result.json`)

| Metric | Value | Units |
|---|---|---|
| Iterations | `5000` (`0.897s`) | 1-minute bars |
| Total Orders | `158` | orders |
| Total Positions | `51` (`51` closed, `0` open) | positions |
| Win Rate | `29.4 %` (`15` winners / `36` losers) | % closed positions |
| Ending Quote Balance | `998,954.78` | `USDT` (from `1,000,000.00 USDT`) |
| Ending Base Balance | `10.000000` | `BTC` (from `10.00 BTC`) |
| Net PnL (`USDT`) | `-1,045.22` (`-0.10%`) | `USDT` (`-1,045.22` realized, `0.00` unrealized) |
| Total Commissions | `1,361.04` | `USDT` |
| Max Drawdown (`USDT`) | `1,054.32` (`0.11%`) | `USDT` |