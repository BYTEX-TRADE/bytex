# Donchian breakout with ADX trend filter

Long-only breakout strategy as a version 2 strategy document. It buys when the
close breaks above the prior 20-bar Donchian upper band **and** ADX(14) is
above 25, so breakouts in a trendless market are skipped. Every position is
protected by a 1.5% stop, a 3% target, and a 240-bar time stop, whichever
comes first. Fixed size 0.1 BTC, one position at a time.

- Market: SIM BTCUSDT spot, 1-minute bars
- Entry: close crosses above Donchian(20, excludeCurrent) upper, ADX(14) > 25
- Exit: stop -1.5%, target +3%, or 240 bars in position
- Sizing: fixed 0.1 BTC, only when flat

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. The data is the
repository's own deterministic sample catalog (random walk, seed 7, start
price 50,000), so no download or subscription is needed:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/kingfathur-donchian-adx-breakout/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/kingfathur-donchian-adx-breakout/backtest.json --output ./reports
```

Validator output: `valid (0 warnings)`.

## Result (result.json, from the run above)

- Period 2025-01-01T00:01Z to 2025-01-14T21:20Z, 20,000 bars
- Orders 232, positions 58 (58 closed, 0 open), win rate 81.0%
- USDT 1,000,000.00 -> 1,002,351.90, realized PnL +2,351.90 USDT,
  commissions 802.05 USDT, max drawdown 226.27 USDT

Honest caveat: the sample random walk has a positive drift by construction,
so these figures prove the document runs and reproduces, not that the
strategy has an edge on real market data. Rerunning the commands above
reproduces the same figures.

AI-assisted: an AI agent wrote the document and ran the commands; the
validator and backtest output above are the engine's real output.
