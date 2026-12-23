# RSI-filtered EMA trend

Long-only trend following on 1-minute BTC/USDT bars (SIM venue in the
submitted backtest). The plain EMA cross enters after every vertical move and
pays taker fees on the way back down; this variant adds an RSI gate so it only
enters a fresh cross while momentum is still moderate, and leaves early on an
RSI blow-off instead of waiting for the slow cross down.

## Rules

- **Entry:** EMA(12) crosses above EMA(48) **and** RSI(14) < 65 at that bar.
  Market buy, fixed 0.25 BTC, only when flat.
- **Exit:** EMA(12) crosses below EMA(48), **or** RSI(14) > 80 (blow-off),
  whichever comes first. Market close of the whole position.
- **Sizing / risk:** fixed 0.25 BTC per trade, one position at a time
  (`onlyWhenFlat`), no leverage, cash account. No stop-loss node; the RSI
  blow-off exit is the risk control being tested.

Parameters (`fast`, `slow`, `rsiPeriod`, `rsiCap`, `rsiExit`, `size`) are
document parameters and can be swept without editing the graph.

## Reproduce

Engine: Bytex 1.0.1 (commit `1aa9c57`), .NET SDK 10.0.100.
Data: the repository's synthetic sample catalog, generated locally — no
subscription or redistribution issue.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kepler-1007-rsi-filtered-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/kepler-1007-rsi-filtered-trend/backtest.json \
  --output ./reports
```

`backtest.json` uses starting balances 1,000,000 USDT + 10 BTC, SIM venue,
default simulated fills/fees from the sample catalog, no parameter overrides
(document defaults), 5,000 one-minute bars
(2025-01-01T00:01Z → 2025-01-04T11:20Z).

## Result (result.json, currency USDT)

- Orders 108, positions 54 (54 closed, 0 open), win rate 29.6%
- Ending balance 999,401.72 USDT, realized PnL −598.28 USDT (−0.06%)
- Commissions 1,426.03 USDT, max drawdown 823.57 USDT (0.08%)
- Profit factor 0.66, expectancy −11.08 USDT

Honest read: on this synthetic random-walk series the strategy still loses,
but far less than the shipped EMA-cross example on the same catalog
(−2,966.38 USDT, 178 orders, fees 4,544.11 USDT): the RSI gate cut orders by
~40% and fees by ~69%. This is a fee-avoidance result on synthetic data, not
evidence of an edge on a real venue.

AI assistance was used to author this strategy document and README; the
backtest figures above are from actually running the commands shown.
