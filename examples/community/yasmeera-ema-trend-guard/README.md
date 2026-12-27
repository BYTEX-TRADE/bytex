# EMA trend guard (yasmeera)

Idea: stay long BTC/USDT only while the 12-period EMA is above the 48-period
EMA, but refuse entries when RSI(14) is already overbought (>= 70) and sit out
30 bars after every close. The shipped EMA-cross example has neither guard, so
it re-enters immediately into exhausted moves; the RSI gate and the cooldown
are the difference, not the EMA periods. Sized at 10% of balance per entry.

- Market: BTC/USDT spot (SIM market key for the backtest catalog)
- Timeframe: 1-minute candles from the seeded sample catalog, bar close
- Entry: fast EMA (12) crosses above slow EMA (48) AND RSI(14) < 70 AND
  cooldown (30 bars after any close) has expired -> market buy, 10% of balance
- Exit: fast EMA crosses below slow EMA -> close position (reduce-only)
- Risk rules: spot only (no shorting, no leverage), 10% sizing cap per entry,
  flat whenever the trend filter is down, 30-bar cooldown after every close.
  No stop-loss node; the trend cross is the exit, which is the known weakness
  in choppy ranges.

## Reproduce

Engine commit `0cc833d`, .NET SDK 10.0.405. Data: the repository's seeded
sample catalog (synthetic random walk, start price 50000), 5,000 one-minute
bars, 2025-01-01T00:01Z to 2025-01-04T11:20Z. Starting balance 100,000 USDT,
no BTC. Fees/fills are the simulated venue defaults (taker commission,
book-depth partial fills).

From the engine repo root, with this directory copied to
`examples/community/yasmeera-ema-trend-guard/`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/yasmeera-ema-trend-guard/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/yasmeera-ema-trend-guard/backtest.json --output ./reports
```

## Result (result.json, rerun reproduced the same figures)

- Orders 64, positions 32 (all closed), win rate 21.9% (7 winners, 25 losers)
- USDT: start 100,000.00, end 99,642.94, PnL -357.06 (-0.36%), fees 638.94
- Max drawdown 479.62 USDT (0.48%), profit factor 0.63

Honest read: on this synthetic random walk the strategy loses, mostly to
fees. The guards cut order count versus the plain EMA-cross example on the
same data (178 orders there, 64 here) but do not turn a random walk into an
edge. Reported as run; no parameter tuning was done against this dataset.
