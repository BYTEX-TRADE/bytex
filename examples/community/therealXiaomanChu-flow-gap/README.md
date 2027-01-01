# Two-bar money flow gap

On one-minute SIM BTC/USDT spot bars, the Money Flow Index (MFI) weights
changes in typical price by traded value. Wilder RSI measures changes in
the close. A few large up bars can therefore outweigh a series of smaller
down bars in MFI while RSI stays weak. This example tests whether price
rebounds after that disagreement persists.

## Rules

- At each close, require MFI(14) > 50, RSI(14) < 45 and MFI − RSI > 12
  points. All three tests must hold on two consecutive eligible closes.
- When flat, buy 0.01 BTC at market. No shorts, leverage or scaling in.
- Place a stop two ATR(14) below entry and a target twice that distance
  above entry. Neither level trails. Exit at market after 30 bars if
  neither order has filled.
- Block new signals for 14 bars after any close, then require two eligible
  closes again. The earliest re-entry in this sample is 15 minutes later.

## Reproduce

From the repository root with .NET 10, start with an empty
`artifacts/flow-gap/catalog`. Tested at `a0e400c` with SDK 10.0.405.
The optional reconciliation uses only the Python 3 standard library.

```sh
entry=examples/community/therealXiaomanChu-flow-gap
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./artifacts/flow-gap/catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document "$entry/strategy.json" --catalog ./artifacts/flow-gap/catalog
dotnet run --project src/Bytex.Cli -- backtest --config "$entry/backtest.json" --output ./artifacts/flow-gap/reports
python3 "$entry/verify.py" ./artifacts/flow-gap/reports/flow-gap/result.json
```

[The built-in generator](../../Bytex.Examples/TestData.cs) produces 5,000
synthetic minute bars with seed 7 and initial price 50,000 USDT. The first
close is 2025-01-01 00:01 UTC and the last is 2025-01-04 11:20 UTC. The SIM
cash account starts with 10,000 USDT and zero BTC. Maker and taker fees
are both 0.1%. The engine uses the OHLC path, default fill model and 10%
bar volume limit. No fill hit the limit. No parameter overrides are used.

## Result

The [engine report](result.json) contains 85 orders, 48 fills and 24 closed
long positions. Eleven hit the stop and thirteen reached the time limit.
None hit the target. The first buy filled at 50,030.43 USDT at 01:20 UTC
on January 1 and its stop filled at 49,885.06 USDT 29 minutes later.

| Measure | USDT |
| --- | ---: |
| Gross result from fill prices | −4.31410000 |
| Fees | 24.93992210 |
| Net result | −29.25402210 |
| Ending balance | 9,970.74597790 |
| Maximum drawdown | 30.00213480 |

The sample lost 0.293% after fees. Volume is generated independently of
the price changes, so this run tests signal timing and execution mechanics.
It supplies no evidence of an edge in real markets. The verifier compares
every field except the three wall-clock timing fields, then recomputes
profit and fees from the fills and checks the position and timing limits.
