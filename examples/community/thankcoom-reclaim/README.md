# Reclaim | Is there room to pay for a round trip?

A long-only pullback experiment for SIM BTCUSDT. A recovery through the lower band can arrive too late to leave room for fees. The graph tests this directly at the signal close. This is a synthetic execution experiment, with negative net results.

## Rules
At each completed one-minute bar, wait for EMA(480) readiness, require the 120-bar Bollinger center (2 standard deviations for the bands) above that EMA, and require no open position. Enter on a close crossing back above the lower band only if the center is at least 0.30% above the close. That leaves approximately 10 bp beyond two 10 bp taker fees at the signal. The center moves and execution prices can differ, so the check cannot guarantee a net gain.

Buy 0.05 BTC at market. Close the long at market on the first close at or above the moving center, below the lower band, or after 60 bars held. Fixed quantity, no averaging down. These are close-based conditions, with no intrabar loss cap. No leverage or live credentials.

## Reproduction from a clean repository root
Base 0cc833dadc17d5e616a2109f1c7f184541184ab8, macOS arm64, .NET SDK 10.0.405. Use a fresh data directory. The example generator uses TestData.RandomWalkBars (seed 7, initial 50000 USDT, 30000 minutes). First/last close UTC 2025-01-01 00:01 and 2025-01-21 20:00. No overrides. Cash starts at 100000 USDT and 0 BTC. OHLC path with engine defaults for fills and no additional slippage model.

~~~sh
d=examples/community/thankcoom-reclaim
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./reclaim-data 30000
dotnet run --project src/Bytex.Cli -- documents validate --document "$d/strategy.json" --catalog ./reclaim-data
dotnet run --project src/Bytex.Cli -- backtest --config "$d/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli -- backtest --config "$d/backtest.json" --output ./repeat
cmp reports/reclaim/fills.csv repeat/reclaim/fills.csv
~~~

## Reconciliation
Two runs produced identical fills. 204 fills, 102 closed positions, 34 winners, 68 losers, no residual BTC. Gross +34.0325000 USDT less 843.7657715 USDT fees gives -809.7332715 USDT net. Ending cash 99190.2667285 USDT, maximum drawdown 830.909934 USDT. Compare financial fields rather than wall-clock times in result.json.

Static cost sensitivity: holding fills fixed, turnover = 843.7657715 / 0.001. At 5 bp per side net would be -387.85038575 USDT. Break-even is about 0.40 bp per side. The initial room filter alone did not cover failed recoveries. This single generated path was used during development and gives no out-of-sample evidence. AI-assisted implementation and analysis.
