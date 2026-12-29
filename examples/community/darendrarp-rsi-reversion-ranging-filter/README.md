# RSI reversion with ranging-market filter

Mean-reversion long entry for ranging markets, by @darendrarp.

## Idea

An RSI bounce is only a bounce when the market is not in a strong trend.
This strategy buys when all four hold on the same bar:

- RSI(14) is back above 30 (oversold pressure has passed),
- RSI(14) is still below 50 (the move is not already extended),
- RSI is rising over the last 3 bars (momentum has turned, not just paused),
- ADX(14) is below 25 (trend strength is low: ranging, not a downtrend).

Exits: 0.8% stop, 1.6% target (2R), or a 240-bar time stop. One position at
a time (`onlyWhenFlat`), fixed 0.1 BTC size by default.

## Run it

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/darendrarp-rsi-reversion-ranging-filter/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/darendrarp-rsi-reversion-ranging-filter/backtest.json
```

## Result on the sample catalog

5,000 one-minute bars, 2025-01-01 to 2025-01-04 (synthetic sample data):
75 orders, 20 closed positions, 60% win rate, PnL +361.30 USDT (+0.04% on
the 1,000,000 USDT starting balance, position size 0.1 BTC), max drawdown
215.50 USDT, profit factor 2.38. One position was still open at the end.
Full numbers in `result.json`. Synthetic data proves the document runs; it
is not evidence the strategy is profitable on a real market.

AI assistance was used to draft this strategy and README; the author ran the
validation and backtest commands above and the numbers are from that run.
