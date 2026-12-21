# Swing sweep reclaim

A long-only BTC/USDT minute strategy. It buys when price pokes under the last confirmed swing low and closes back above it, but only while the trend is up and sellers are still exhausted. The stop sits under the sweep, half the position comes off at 1R, the rest runs to 6R.

The idea: a stop run under an obvious swing low is a liquidity grab, not a trend change. If the next close is back above that low and money flow never recovered, the sellers who forced the break are the ones trapped. Buying the reclaim puts the entry where their stops sit.

## Rules

Long only, one position at a time, evaluated on the close of each 1-minute bar.

Entry, all four true on the same bar:
1. Close crosses above the last confirmed swing low (pivot with 7 bars on each side).
2. Price is above the 200-bar EMA.
3. MFI(14) is below 25.
4. No entry within 20 bars of a losing close.

Exit:
- Stop at the sweep low minus 2 ATR(14), placed when the position opens.
- Target 6R.
- 50% off at 1R, stop trailed to breakeven after 1R.
- No time stop.

Sizing: 2% of balance risked against the fill-to-stop distance.

## Files

- `strategy.json`: the Engine v2 strategy document.
- `backtest.json`: the runnable configuration.
- `result.json`: the Engine result from that configuration.

## Reproduce it

From this directory, with the Engine built from commit `1aa9c579` (release 1.0.1):

```sh
dotnet run --project ../../src/Bytex.Cli -- documents validate --document ./strategy.json
dotnet run --project ../../examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project ../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

`write-sample-catalog` builds the data: 5,000 one-minute bars of a synthetic BTC/USDT random walk starting at 2025-01-01 00:01 UTC, written to `./catalog`. It ships with the repository and takes no seed argument. The walk rises about 15% over the 5,000 bars, which matters for a long-only strategy and is why the sample flatters trend entries.

The Engine writes `reports/<run-id>/result.json`. Copy it to `result.json` if you want to diff against mine.

I ran the configuration twice. Trades, fills, orders, positions, equity and account values came out identical. Only `runStarted`, `runFinished` and `elapsedSeconds` differ.

## Figures from `result.json`

Currency is USDT, start balance 100,000.

- 5,000 bars, 49 orders, 5 positions (4 closed, 1 open at the end of the sample).
- Net +1,384.46 USDT, +1.38%, after 997.43 USDT of commission.
- Max drawdown 394.38 USDT, 0.39%.
- 4 closed trades, all winners. Average hold about 6 hours.

## What this sample does not show

Four closed trades prove nothing. A 4-for-4 run is what one rising sample produces, not evidence of an edge.

I chose these parameters by sweeping them on this same sample: swing strength 7, MFI cap 25, stop 2 ATR, target 6R, risk 2%. Earlier settings traded 18 times for -2.03%. So the 1.38% is in-sample by construction. Treat it as a reproducibility check, not a forecast.

The data is a random walk, not real BTC. It has no sessions, no news, no funding, and its volatility does not cluster the way a real market does. A real test needs a real catalog; the strategy is written to run against one unchanged, only the `catalogPath` and `candleSeries` in `backtest.json` move.

Fees matter more than the entry here. At 49 orders the commission was 997 USDT against a 1,384 USDT gross gain, so a slightly worse fill assumption turns this into a loser.
