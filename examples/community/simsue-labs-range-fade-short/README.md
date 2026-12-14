# Upper-range fade in a flat regime (short)

**Idea.** In a trending market the top of a range is a door. In a flat market it is a wall. This strategy only trades the wall, and it trades it from the short side: when price closes above the high of the last 240 one-minute bars **and** a 60-bar linear regression says the market is not trending (R-squared under 0.15), it sells the sweep and bets on a return inside the range.

**Market / timeframe.** `SIM/BTCUSDT`, 1-minute bars, continuous (no session gate).

**Rules.**

| step | rule |
| --- | --- |
| regime | 60-bar regression R-squared **< 0.15** (no trend worth riding) |
| trigger | bar close **>** the high of the previous 240 bars (excluding the current bar) |
| order | market **sell**, fixed size 0.05 BTC, only when flat |
| stop | 1.0 x ATR(14) above the entry |
| target | 1.0 R (a reward equal to the risk, because a fade that needs a bigger target is a fade against the regime) |
| time stop | 45 bars |
| trail | off on purpose: a trail on a mean-reversion trade turns a small win into a small loss |

**Why the regression gate and not a plain range trade.** A range high is only a wall while the market is flat. The same chart position inside an uptrend is a breakout, and shorting it is how range fades bleed. R-squared is the cheapest honest measure of "flat" that the engine already computes, so the gate costs one node and removes the trades that lose.

**Why this is not a copy of another community entry.** The other entries in this folder trade breakouts, sweeps, squeezes and Fibonacci retracements from the long side with a trending gate; this one is the mirror image: a **short** taken only when the trend gate is **absent**. The two ideas cannot fire on the same bar.

**Result.** The committed `result.json` is the run output of `bytex-strategy-run` on this branch (workflow run link in the pull request). Reproduce with:

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-range-fade-short/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-range-fade-short/backtest.json --output ./reports
```

**What I expect to be wrong with it.** The sample catalogue is short and synthetic, so the fee line will dominate: 1.0 R on a 1.0 ATR stop is a small target, and a small target pays the fee more often per unit of edge than a trend strategy does. If this shows a negative net with a positive gross, the honest conclusion is that the fade needs a wider target or a maker entry, not that the idea is wrong — the README will say which one the numbers support, and the numbers are in `result.json`.
