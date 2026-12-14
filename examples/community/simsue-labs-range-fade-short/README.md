**Result (measured, not hoped for).** `result.json` in this folder is the output of `bytex-strategy-run` on this branch (run [49417421071](https://github.com/simsue-labs/ext-f-audit/actions/runs/49417421071)). It is a loss: **7 positions, 21 orders, 0 wins and 7 losses, net -40.73 USDT** on the sample catalogue.

That number is the honest end of the experiment, and it says something specific. Every one of the seven fades was stopped or timed out; none reached its 1.0 R target. With 0.05 BTC per trade, a 1.0 ATR stop and a 1.0 R target, the fee on each round trip is a large share of the possible win, so the strategy needs a hit rate well above one in three just to break even, and on this sample it has none. That is the known failure mode of a small-target mean reversion, and the data says this configuration is in it.

What I would change next, in order: (1) a **maker entry** at the range high instead of a market sell after the close, which removes the fee from the edge calculation and stops paying the spread on every attempt; (2) a **2.0 R target with a 1.5 ATR stop**, because a fade that works should pay more than it risks once the fee is subtracted; (3) widen `maxRSquared` to 0.25, since at 0.15 the gate may be so strict that the seven trades are a sample of near-random bars rather than a sample of ranges. The committed parameters are the version that was judged, not a version tuned until the number looked good, because a tuned number on a synthetic catalogue is not evidence.

**What I expect to be wrong with it.** The sample catalogue is short and synthetic, so the fee line dominates: 1.0 R on a 1.0 ATR stop is a small target, and a small target pays the fee more often per unit of edge than a trend strategy does. Here the run is negative before any tuning, which points at the entry, not only the fees.

**Reproduce.**

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-range-fade-short/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-range-fade-short/backtest.json --output ./reports
```
