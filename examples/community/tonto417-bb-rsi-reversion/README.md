# Bollinger Band + RSI Mean Reversion (`tonto417-bb-rsi-reversion`)

## Trading Idea & Market
A long mean-reversion strategy on `bx-market:v2/SIM/BTCUSDT` using 1-minute bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`). It enters when price closes below the lower Bollinger Band while RSI is below the oversold threshold, and closes the position when price crosses back above the middle Bollinger Band.

## Entry, Exit, and Risk Rules
- **Entry:** `close < bbands.lower` AND `rsi.value < rsiOversold` (defaults: `bbPeriod=20`, `bbK=2.0`, `rsiPeriod=14`, `rsiOversold=35`) while flat (`onlyWhenFlat: true`), buying a fixed `0.25 BTC` (`size`).
- **Exit:** Closes the position via `act.close` when `close` crosses above `bbands.middle`.
- **Risk & Sizing:** Fixed `0.25 BTC` order size per trade in a `SIM` cash account starting at `1000000 USDT` and `10 BTC` with `ohlcPath` bar execution.

## Reported Results (`result.json`)
- **Engine commit:** `a0e400c`
- **Period:** `2025-01-01T00:01:00.0000000Z` to `2025-01-04T11:20:00.0000000Z` (5,000 bars, `TestData.RandomWalkBars` default seed `7`, start price `50000`)
- **Orders & Positions:** 2 orders, 1 closed position (0 open), avg duration `00:08:00`
- **USDT:** Start `1000000.00 USDT`, end `999996.82 USDT`, PnL `-3.18 USDT`, fees `25.06 USDT`, max drawdown `15.28 USDT`
- **BTC:** Start `10.00 BTC`, end `10.00 BTC`, PnL `0.00 BTC`

## Reproduce the Run
From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/tonto417-bb-rsi-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/tonto417-bb-rsi-reversion/backtest.json --output ./reports
```

Copy the generated `./reports/tonto417-bb-rsi-reversion-run/result.json` into `examples/community/tonto417-bb-rsi-reversion/result.json` to verify exact reproduction.
