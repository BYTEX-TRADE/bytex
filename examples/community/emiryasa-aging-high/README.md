# Aging High

How much does it cost to wait for a pullback after a recent high? This small experiment uses the age of two extremes instead of their distance in price. It trades a synthetic SIM BTC/USDT one-minute series.

## Signal and exposure

- Aroon(32) uses the current bar and the preceding 32 bars. Require 70 < Up < 94 and Down < 30. The latest high is 2–9 bars old and the latest low is at least 23 bars old.
- Require at least two consecutive red candles (close below open). A high on the current or previous bar rules out an entry even if those candles are red.
- When flat, buy 0.01 BTC at market. Use a 0.6% stop from the fill, a target at twice the initial stop distance and a 16-bar timeout. No trailing, leverage, averaging or parameter overrides. A persistent signal can re-enter after exit.

## Reproduce from the repository root

Tested with .NET 10.0.401 at a0e400c3438e29dd0839bca6b081491c097606b2. Use a fresh aging-catalog directory. The built-in RandomWalkBars generator uses seed 7, a starting price of 50,000 USDT and 5,000 one-minute bars from 2025-01-01 00:01 to 2025-01-04 11:20 UTC. No external downloads of market data or API keys are required.

```sh
dotnet build
dotnet run --no-build --project examples/Bytex.Examples -- write-sample-catalog ./aging-catalog 5000
dotnet run --no-build --project src/Bytex.Cli -- documents validate --document examples/community/emiryasa-aging-high/strategy.json --catalog ./aging-catalog
dotnet run --no-build --project src/Bytex.Cli -- backtest --config examples/community/emiryasa-aging-high/backtest.json --output ./reports
```

Compare reports/aging-high/result.json with the committed result.json. SIM uses cash netting with 10,000 USDT, no initial BTC, the sample instrument's 0.1% maker and taker fees and the default bar-based fill settings. No custom slippage model is configured.

## What happened

| Measure | Result |
| --- | ---: |
| Fills | 178 |
| Closed positions | 89 |
| Open positions at end | 0 |
| Ending USDT balance | 9,920.48547040 |
| Fees in USDT | 94.37232960 |
| Net P&L in USDT | −79.51452960 |
| Maximum drawdown in USDT | 79.51452960 |

The gross gain of 14.8578 USDT covered only about 16% of commissions. The short holding window makes turnover costly even at a small fixed size. This single synthetic path demonstrates execution and accounting. It cannot establish a trading edge. Two runs matched on all top-level fields except runStarted, runFinished and elapsedSeconds.
