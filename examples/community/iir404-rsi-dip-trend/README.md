# RSI dip in an uptrend

A mean-reversion entry with a trend filter, submitted as a JSON strategy document
(Engine document format version 2). AI-assisted: the strategy document was drafted
by an AI agent (Scout) for the account owner, then validated and backtested with
the Engine itself; every figure below comes from that run.

## Trading idea

Buy short-term oversold dips only while the market is already trending up, so the
trade is a pullback recovery rather than catching a falling knife:

- **Trend filter:** close must be above EMA(50).
- **Dip trigger:** RSI(14) must be recovering, above 40 but still below 55, so the
  entry happens after the dip starts turning, not at the first oversold print and
  not once the move is already hot.
- **Exit:** ATR-based stop 2.5 ATR under entry, target at the high of the last
  60 bars, trailing to breakeven after 1R.
- **Sizing:** fixed 0.05 BTC, one position at a time (`onlyWhenFlat`).

Market: SIM BTCUSDT, 1-minute bars.

## Reproduce

Engine commit used: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.
Data: the repository's synthetic sample catalog, generated with

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
```

(5,000 one-minute bars, seeded random walk, starting balances 1,000,000 USDT and
10 BTC.) This is generated data, not a real market; the run checks that the
strategy executes end to end, not that it is profitable live.

From the repository root, with the catalog written as above and this directory
copied to `examples/community/iir404-rsi-dip-trend/`:

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/iir404-rsi-dip-trend/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/iir404-rsi-dip-trend/backtest.json --output ./reports
```

`backtest.json` paths are relative to the directory the command runs from; adjust
`catalogPath` and `documentPath` if you run it from elsewhere.

## Result (from `result.json`, this run)

- Period: 2025-01-01T00:01Z to 2025-01-04T11:20Z, 5,000 iterations
- Orders: 347; positions: 116 (115 closed, 1 open)
- Win rate: 30.4% (35 winners, 80 losers)
- USDT: start 1,000,000.00, end 996,543.99, PnL -579.80 USDT (-0.06%),
  fees 614.41 USDT

Honest read: on a seeded random walk there is no dip-recovery edge to harvest, so
the strategy roughly breaks even before fees and loses the fees. The value of the
entry is the complete, runnable document with trend filter, RSI trigger and
ATR risk exits, plus a reproducible result a reviewer can check.
