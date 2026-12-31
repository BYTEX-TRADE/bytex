# Wick Reclaim

Wick Reclaim tests whether a bullish lower-wick rejection during a short-term
pullback leads to a rebound. It evaluates completed one-minute BTC/USDT spot
candles on the simulated SIM venue.

- Enter long at market while flat when RSI(14) is below 45 and the candle
  qualifies as a bullish pin bar. The lower wick must occupy at least 60% of
  the candle range and the body can occupy at most 25%.
- Buy a fixed 0.02 BTC. Place a stop 0.35% below entry and a target 1.5 times
  that distance above entry. Request a market exit after 24 bars.
- Start with 10,000 USDT and no BTC. The synthetic spot instrument charges
  0.1% maker and taker fees. This uses the engine's default bar-based simulated
  execution settings.

## Reproduce

From the repository root with the .NET 10 SDK, use a fresh catalog directory.
The bundled generator produces 5,000 synthetic one-minute bars using seed 7
and an initial price of 50,000 USDT. Candle close timestamps run from
2025-01-01 00:01 through 2025-01-04 11:20 UTC. The engine baseline is
a0e400c3438e29dd0839bca6b081491c097606b2.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog-wick-reclaim 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/Suryansh00769-wick-reclaim/strategy.json --catalog ./catalog-wick-reclaim
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/Suryansh00769-wick-reclaim/backtest.json --output ./reports
```

The synthetic replay checks signal and order behavior under repeatable inputs.
It does not measure performance on historical market data.

## Backtest result

The engine processed 5,000 bars and recorded 96 fills across 48 closed
positions (14 winners, 34 losers). It ended flat with 9,925.39 USDT, down
74.61 USDT from the initial balance. Total fees were 101.70 USDT, and maximum
drawdown was 74.89 USDT. See the unedited engine output in [result.json](result.json).

Validated with .NET SDK 10.0.405. A second run reproduced the orders, fills,
positions, equity curves and reported metrics. Wall-clock timing fields vary.
