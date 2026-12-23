# Harbor Reclaim

Long-only reclaim strategy by @rama-maman.

## Idea

Price often dips below a slow trend line and then reclaims it. Most of those reclaims are just bounces inside a range. Harbor Reclaim only buys the reclaim when momentum and trend strength agree, so the entry is a trend resuming rather than a dead-cat bounce.

## Rules

Entry (all must hold on a closed 1h bar):

1. Close crosses back above EMA(55).
2. RSI(14) is above 42, so momentum has already turned up but is not yet stretched.
3. ADX(14) is above 18, so there is a trend behind the move.

Risk and exit:

- Position size risks 1% of equity against a stop 2 x ATR(14) below entry.
- Take profit at 3 x ATR(14); stop loss at 2 x ATR(14).

Parameters (`emaPeriod` 55, `rsiPeriod` 14, `rsiFloor` 42, `adxPeriod` 14, `adxFloor` 18, `atrPeriod` 14) are declared in `strategy.json` and pinned in `backtest.json`.

## How to run

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/rama-maman-harbor-reclaim/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/rama-maman-harbor-reclaim/backtest.json
```

## Results

Honest status: validation and backtest are being run in GitHub Actions on my fork; see the run log linked from the pull request. No performance figures are claimed here until that backtest output is in hand - this README will be updated with the exact result JSON figures (or the failure) rather than invented numbers. The bundled catalog data is simulated, so any figures describe the simulation, not live market performance.

## AI disclosure

This strategy and its documentation were prepared with AI assistance (Muse) and reviewed before submitting. The rules above are the author's; the run evidence is linked from the pull request.
