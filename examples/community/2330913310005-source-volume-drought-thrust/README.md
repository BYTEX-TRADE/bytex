# Volume drought thrust

Breakouts that start from an active market and breakouts that start from a quiet one are different trades. This strategy only takes the second kind. It arms after several bars in a row of below-average volume, and fires only if the base then breaks on volume that is clearly above average.

If price closes under the base while the set-up is armed, the set-up is cancelled: the quiet period resolved the other way.

## Market and timeframe

`bx-market:v2/SIM/BTCUSDT`, spot, one-minute last-price bars. Long only.

## Rules

- **Arm:** the z-score of bar volume (`ind.zscore`, 50 bars) is below 0 for 5 bars in a row. `flow.latch` remembers it.
- **Disarm:** a close under the low of the previous 15 bars. Finishing a trade also disarms.
- **Entry, when flat and armed:** the close is above the high of the previous 15 bars, and the volume z-score of that same bar is at least 1. Market buy.
- **Exit:** stop 0.5 ATR(14) under the base low, target 2R, stop moved to breakeven after 1R, or a time stop after 60 bars.

The volume node reads the bar's own volume, so both the quiet stretch and the thrust are judged on closed bars only.

## Position size and risk

- Risk 0.5% of the balance on the stop (`riskPercent`), and never more than 25% of the free balance in one position (`maxPercentOfBalance`), on a cash account of 10,000 USDT.
- One position at a time.
- Every position has a stop from the bar it opens on.
- The size is kept near 0.05 BTC on purpose. The simulated venue lets an order take only a share of each bar's volume, and at this size every entry and every stop fills whole, so the figures do not depend on how a partly filled stop is treated.

## How it differs from the shipped examples

`breakout-retest` breaks a 20-bar range with an RSI cap and never looks at volume. Here volume decides both halves of the trade: its absence creates the set-up and its return confirms the entry. The latch with a price-based cancel has no counterpart in the shipped documents.

## Reproduce

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. From the repository root, with no existing `./catalog`:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/2330913310005-source-volume-drought-thrust/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/2330913310005-source-volume-drought-thrust/backtest.json --output ./reports
```

The data is generated, not downloaded: 5,000 bars, seed 7, start price 50,000 USDT, from 2025-01-01 00:01 to 2025-01-04 11:20 UTC. Fees are the sample instrument's 0.1% maker and taker. No parameter overrides, and the venue's default fill settings. Compare `reports/volume-drought-thrust/result.json` with the `result.json` here. Only `runStarted`, `runFinished` and `elapsedSeconds` should differ.

For the second column, delete `./catalog`, run the first command with `20000` in place of `5000`, and run the backtest again.

## Results

| Figure | 5,000 bars (`result.json`) | 20,000 bars |
| --- | ---: | ---: |
| Fills | 34 | 154 |
| Positions | 17, all closed | 77, all closed |
| Winners / losers | 10 / 7 | 44 / 33 |
| Final account value | 10,017.20 USDT | 10,088.10 USDT |
| Net P&L | +17.20 USDT (+0.17%) | +88.10 USDT (+0.88%) |
| Fees | 85.11 USDT | 386.45 USDT |
| Max drawdown | 36.34 USDT (0.36%) | 61.06 USDT (0.61%) |
| Profit factor | 1.24 | 1.30 |
| Average holding time | 59 minutes | 56 minutes |

## What the result means

The small gain is not evidence of an edge. In the sample generator, volume is drawn independently of price, so the volume filter cannot know anything here, and the walk itself drifts upward (the step is `NextDouble() - 0.48`, not `- 0.5`). A long-only strategy that holds for about an hour collects some of that drift. Real volume data is the only fair test of the idea.

The signal parameters are the first values chosen, not the best of a search.
