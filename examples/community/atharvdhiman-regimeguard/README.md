# RegimeGuard | BTCUSDT, one minute

The hypothesis is that a short dip during an uptrend can recover before the trend fails. On each bar, enter long only while flat if EMA(12) exceeds EMA(60) and RSI(7) is below 40. Exit on RSI above 65 or EMA(12) below EMA(60). These are level conditions, so a new dip need not cross a threshold to qualify. Size is 0.1 BTC, cash only, with no averaging down. There is no hard stop. A slow trend reversal or gap can therefore cause losses.

## Reproduction

From a clean BYTEX checkout at 3019939dab7045b6fc9102ba1a93f1e6407f760e with this directory added, use .NET SDK 10.0.405 and an empty catalog path.

~~~sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog catalog 1440
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/atharvdhiman-regimeguard/strategy.json --catalog catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/atharvdhiman-regimeguard/backtest.json --output reports
~~~

The generator uses TestData.RandomWalkBars with seed 7 and starting price 50000. The 1440 bars run from 2025-01-01 00:01 through 2025-01-02 00:00 UTC. SIM uses the sample spot instrument (maker and taker each 0.1%), default bar fills and market orders with no custom slippage model or parameter overrides. Start with 100000 USDT and no BTC.

## Observations

Two runs reproduced 42 orders, 21 closed positions, zero open, one winner and 99671.918351 USDT ending balance. Maximum drawdown was 328.081649 USDT (0.33%). See result.json and compare reports/regimeguard/result.json, ignoring runtime metadata.

The synthetic run lost 118.853 USDT before fees and another 209.228649 USDT in fees. Even removing fees would leave a loss. Frequent entry on dips makes turnover expensive, and a random walk provides no assurance of recovery. This is a reproducibility test, not evidence of a profitable signal.
