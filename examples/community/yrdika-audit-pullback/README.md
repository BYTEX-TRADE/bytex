# Audit pullback (yrdika)

A bare EMA cross trades every reclaim, stretched or not, and pays taker fees
for the privilege. This strategy treats an entry like an audit finding: it
needs three independent pieces of evidence before it acts.

- **Market / input:** SIM BTCUSDT, 1-minute bars (`strategy.json`, document
  format 2.0).
- **Entry (all three, same bar close):** EMA(9) crosses above EMA(21);
  RSI(14) is below 55 (the reclaim is not already stretched); the 60-bar
  post-close cooldown has elapsed. Buys 0.1 BTC at market, only when flat.
- **Exit / risk:** resting stop 1% below the fill, target 2% above it, and a
  240-bar time stop, whichever comes first (`risk.exit`). No averaging down,
  no second position while one is open.

## Reproduce

Engine commit `1aa9c57` (1.0.1). Data is the repository's own synthetic
catalog: 5,000 one-minute bars from the seeded random walk (seed 7, start
price 50,000) that `write-sample-catalog` generates, so no venue account or
external dataset is needed. Starting balances 1,000,000 USDT + 10 BTC, cash
account, simulated venue fees/fills as configured by the sample catalog.

From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yrdika-audit-pullback/strategy.json
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yrdika-audit-pullback/backtest.json --output ./reports
```

## Result (`result.json`, USDT unless stated)

5,000 bars, 2025-01-01 to 2025-01-04: 43 orders, 12 positions (11 closed,
1 open at the end), win rate 54.5%. Total PnL **+175.196108** (realized
+188.097108, unrealized −12.901), commissions 122.010892, max drawdown
139.145336. Ending balances 994,422.785108 USDT + 10.1 BTC (the open
position). Rerunning the commands above reproduces these figures; the data
is synthetic, so this evidences the mechanics and the fee discipline, not a
market edge.
