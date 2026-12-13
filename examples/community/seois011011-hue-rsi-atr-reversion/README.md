# Regime-Filtered RSI + Bollinger Mean Reversion

An original version 2 `StrategyDocument` mean-reversion strategy for ranging regimes on `SIM` `BTCUSDT` 1-minute bars (`bx-market:v2/SIM/BTCUSDT`).

## Trading Idea

Standard oscillator strategies keep catching falling knives during sharp directional breakouts. This strategy gates long mean-reversion entries behind a trend-strength ceiling (`ADX < adxMax`) and pairs momentum exhaustion (`RSI < rsiOversold`) with a price dislocation check (`close < Bollinger lower band`), then attaches volatility-scaled risk controls (`ATR` stop loss, R-multiple profit target, 1R breakeven trailing stop, and bar-count time stop).

- **Market & Timeframe:** `bx-market:v2/SIM/BTCUSDT`, 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Entry Rule (`cond.all`):**
  1. `RSI(14) < 35` (`rsiOversold`)
  2. `Close < BollingerLower(20, 2.0)` (`bbPeriod`, `bbWidth`)
  3. `ADX(14) < 35` (`adxMax`, avoids high-ADX trending selloffs)
  4. `risk.maxPositions(max=1, thisInstrumentOnly=true)` is satisfied
- **Order & Risk Management (`act.order` + `risk.exit`):**
  - Enters long with a fixed `0.25 BTC` market order (`onlyWhenFlat: true`)
  - Initial stop loss placed at `entry - 2.0 x ATR(14)`
  - Profit target placed at `1.8R`
  - Trails stop to breakeven (`0%` offset lock-in) once open profit reaches `1.0R`
  - Closes any stalled trade automatically after `60` bars (`timeStopBars`)

## Input Dataset & Engine Revision

- **Engine commit:** `a0e400c3438e29dd0839bca6b081491c097606b2`
- **Dataset generator:** deterministic 5,000-bar synthetic random-walk sample from `Bytex.Examples` (`seed=7`, `startPrice=50000`, `2025-01-01T00:01:00Z` -> `2025-01-04T11:20:00Z`, taker fee `0.1%`, starting balances `1000000 USDT`, `10 BTC`)

## Reproduce the Run

Run from the repository root (`bytex`):

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/seois011011-hue-rsi-atr-reversion/strategy.json \
  --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/seois011011-hue-rsi-atr-reversion/backtest.json \
  --output ./reports
```

The engine writes `./reports/seois011011-hue-rsi-atr-reversion/result.json`, reproduced identically in `result.json` here.

## Verified Backtest Figures (`result.json`)

| Metric | Value | Units |
|---|---|---|
| Iterations | `5000` (`1.034s`) | 1-minute bars |
| Total Orders | `119` | orders |
| Total Positions | `37` (`36` closed, `1` open) | positions |
| Win Rate | `25.0 %` (`9` winners / `27` losers) | % closed positions |
| Ending Quote Balance | `984,709.85` | `USDT` (from `1,000,000.00 USDT`) |
| Ending Base Balance | `10.250000` | `BTC` (from `10.00 BTC`) |
| Net PnL (`USDT`) | `-909.13` (`-0.09%`) | `USDT` (`-935.02` realized, `+25.89` unrealized) |
| Total Commissions | `962.03` | `USDT` |
| Max Drawdown (`USDT`) | `981.58` (`0.10%`) | `USDT` |
