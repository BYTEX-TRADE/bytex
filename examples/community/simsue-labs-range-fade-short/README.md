# Upper-range fade in a flat regime (short)

**Idea.** In a trending market the top of a range is a door. In a flat market it is a wall. This strategy only trades the wall, and it trades it from the short side: when price closes above the high of the last 240 one-minute bars **and** a linear regression says the market is not trending, it sells the sweep and bets on a return inside the range.

**Market / timeframe.** `SIM/BTCUSDT`, 1-minute bars, continuous (no session gate).

**Rules (v2, the committed version).**

| step | rule |
| --- | --- |
| regime | 60-bar regression R-squared **< 0.25** |
| trigger | bar close **>** the high of the previous 240 bars (excluding the current bar) |
| order | market **sell**, fixed size 0.05 BTC, only when flat |
| stop | **1.5** x ATR(14) above the entry |
| target | **2.0 R** |
| time stop | **120** bars |
| trail | off on purpose: a trail on a mean-reversion trade turns a small win into a small loss |

**Why the regression gate and not a plain range trade.** A range high is only a wall while the market is flat. The same chart position inside an uptrend is a breakout, and shorting it is how range fades bleed. R-squared is the cheapest honest measure of "flat" that the engine already computes, so the gate costs one node and removes the trades that lose.

**Two runs, and what the second one says.** Both are outputs of `bytex-strategy-run` on this branch:

| version | parameters | result |
| --- | --- | --- |
| v1 | R2 < 0.15, 1.0 ATR stop, 1.0 R target, 45-bar time stop | 7 positions, 21 orders, **0 wins**, net **-40.73 USDT** (run [49417421071](https://github.com/simsue-labs/ext-f-audit/actions/runs/49417421071)) |
| v2 | R2 < 0.25, 1.5 ATR stop, 2.0 R target, 120-bar time stop | 9 positions, 27 orders, **2 wins**, net **-67.64 USDT** (run [49418724026](https://github.com/simsue-labs/ext-f-audit/actions/runs/49418724026)) |

The second run was the change the first one pointed at, and it made the loss larger: the wider gate found two more trades, and both wins still did not pay for the seven that lost. The honest reading is that widening the target does not rescue this entry, because the entry is **late**: by the time a one-minute close is above a 240-bar high, the sweep has happened and the reversion has already started, so the fee is paid on a trade whose edge is mostly spent.

**What I would change next, in order.** (1) A **maker entry at the range high** instead of a market sell after the close, which puts the fee at zero and stops paying the spread on every attempt. (2) A **higher-timeframe range**: a 240-bar high on one-minute bars is a small structure, and the same idea on 15-minute or 1-hour bars would trade fewer, larger fades where the fee is a smaller share. (3) Only then revisit the target, because both runs say the target is not what is broken.

**What this entry is not.** It is not a copy of the other community strategies: those are long-side breakouts, sweeps, squeezes and retracements with a trending gate, and this is a **short** taken only when the trend gate is **absent**, so the two designs cannot fire on the same bar.

**Reproduce.**

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/simsue-labs-range-fade-short/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/simsue-labs-range-fade-short/backtest.json --output ./reports
```
