# Quiet trend dip

Original community strategy by StrongerMa69. It buys only a momentum
recovery inside an established uptrend, rather than every dip or every trend
cross.

## Rules

- Market: SIM BTCUSDT, 1-minute provider bars.
- Trend gate: close above EMA(100).
- Strength gate: ADX(14) at least 18.
- Entry trigger: RSI(14) crosses back above 35.
- Size: fixed 0.1 BTC, only when flat.
- Exit: 1.5 ATR(14) stop from entry, 2R target, move stop to breakeven
  after 1R, and a 180-bar time stop.

## Reproduce

Engine commit: see the pull request base (`main` at submission).
Data: the repository's generated sample catalog, 5,000 one-minute bars,
written by the shipped example. No external or paid data is required.

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/strongerma69-quiet-trend-dip/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/strongerma69-quiet-trend-dip/backtest.json --output ./reports
```

Starting balances are 1,000,000 USDT and 10 BTC. Fees and fills are the
Engine's default simulated-venue assumptions for this configuration.

## Verified result

From `result.json`, produced by the commands above:

- Period: 2025-01-01T00:01:00Z to 2025-01-04T11:20:00Z, 5,000 bars.
- Orders: 21; positions: 7 closed, 0 open; win rate 28.6%.
- USDT: 1,000,000.00 to 999,926.699329, PnL -73.300671 USDT.
- Fees: 75.927671 USDT; maximum drawdown 73.300671 USDT.

The sample is a seeded synthetic random walk, so this is a reproducibility
check of the document and risk rules, not evidence of live profitability.
