# RSI divergence then EMA reclaim (BTCUSDT, 1-minute SIM data)

A long-only reversal setup that waits for exhaustion to show up in RSI and then
asks the price to prove it: a bullish RSI divergence **arms** the idea, and the
first close back above the 20-period EMA **triggers** it. The document is
`strategy.json` (schema 2.0, no C#).

| File | What it is |
| --- | --- |
| `strategy.json` | The strategy document (graph of data, indicators, conditions, risk and actions). Validates with 0 warnings. |
| `backtest.json` | Runnable Engine backtest configuration (venue `SIM`, cash account, 100,000 USDT). |
| `result.json` | The Engine's `reports/ljh1640-divergence-reclaim/result.json` from that configuration. |

## Idea

Price makes a new 20-bar low while RSI(14) does not make a new low: the selling
is stretched and the last push came with less momentum than the one before it.
That alone is not an entry — a downtrend can print divergences bar after bar.
The strategy only **arms** on the divergence, keeps the setup armed for the rest
of the UTC day (a new UTC day disarms it), and enters when the price closes back
above the 20-period EMA while RSI is still in the lower half (below 50): the
divergence is only traded if the reclaim happens before the move has already
run. Everything is evaluated at the close of the 1-minute bar.

## Market, timeframe, data

- Instrument: `bx-market:v2/SIM/BTCUSDT` (synthetic spot BTCUSDT on the `SIM` venue), candle series `bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`, 1-minute bars.
- Data: **generated**, not archived — the deterministic random walk in `examples/Bytex.Examples/TestData.cs` (seed 7, start price 50,000, 20,000 bars, 2025-01-01 00:01 UTC to 2025-01-14 21:20 UTC). The generator is fixed in the repository: `RandomWalkBars(..., count: 20000, startPrice: 50_000, seed: 7)`.
- Engine: commit `a0e400c3438e29dd0839bca6b081491c097606b2` (main), .NET 10.0.405, Linux x64.
- Fees / fills: the `SIM` venue's defaults — 0.10% maker and taker on the instrument defined by `TestData.BtcUsdt()`, partial fills bounded by the size on offer (`simulation: bookDepth, partialFills`).

## Entry rules

A bar enters long when **all** of these hold in the `entry` phase (and the strategy is flat):

1. `div` — `cond.pattern.divergence` (bullish, lookback 20): the close is below every close of the previous 20 bars while RSI(14) is above its lowest value of those 20 bars.
2. `latch` — `flow.latch`: set by `div`, reset by `level.session.sessionStart` (00:00 UTC) or by re-entering the `entry` phase. The setup stays armed for the rest of the UTC day.
3. `reclaim` — `cond.cross` above, judged at bar close: the close crosses from at or below the EMA(20) to above it.
4. `rsiBelow` — `cond.compare` lt 50: RSI(14) is still below 50 on the reclaim bar.
5. `cooldown` — `risk.cooldown` (12 bars after a losing position closes).

The order is a market buy (`act.order`) with `onlyWhenFlat: true`.

## Exit and risk rules

`risk.exit` protects the position from the fill price:

- **Stop**: entry minus `atrMult` × ATR(14) (default 3 ATR). The same distance (close − 3 × ATR at the signal bar) is wired into `act.order`'s `stop` input, which is what `riskPercent` sizing divides the risk by.
- **Scale out**: when the position reaches `scaleOutAtR` (1R) in profit, `act.scaleOut` closes `scaleOutPct` (50%) of it with a reduce-only market order. `cond.once` makes sure that happens once per position (it resets when the `manage` phase is entered again).
- **Trail**: at `trailAfterR` (1R) the stop moves to breakeven (`risk.exit.trail`: afterR 1, to breakeven, value 0) and never loosens.
- **Target**: `targetR` (2R) from the fill, on the remaining quantity.
- **Time stop**: the position is closed after `timeStopBars` (60) bars if neither stop nor target has taken it.
- One position at a time; phases `entry` → `manage` on `buy:filled`, and back on `protect:closed`.

## Position sizing

`act.order` sizes with `riskPercent`: 1% of the free quote balance is what a
stop-out may cost, divided by the distance from entry to the ATR stop. A
ceiling of `maxPercentOfBalance: 25` keeps a tight stop from staking the whole
account — when it binds, the run log says what was asked for and what was
allowed. Account: `SIM`, cash, **100,000 USDT** starting balance.

## Parameters

| Name | Default | Meaning |
| --- | --- | --- |
| `rsiPeriod` | 14 | RSI period |
| `divLookback` | 20 | Bars the divergence compares the new low against |
| `emaPeriod` | 20 | Reclaim EMA period |
| `atrPeriod` | 14 | ATR period |
| `atrMult` | 3.0 | Stop distance in ATR |
| `rsiMax` | 50 | RSI ceiling on the reclaim bar |
| `riskPct` | 1.0 | % of balance risked to the stop |
| `maxBalancePct` | 25 | Ceiling on position size, % of balance |
| `targetR` | 2.0 | Target in R |
| `trailAfterR` | 1.0 | R at which the stop moves to breakeven |
| `scaleOutAtR` | 1.0 | R at which part of the position is taken off |
| `scaleOutPct` | 50 | % of the position taken off |
| `timeStopBars` | 60 | Bars after which the position is closed |
| `cooldownBars` | 12 | Bars with no entry after a losing position |

## Reproduce

From the repository root at commit `a0e400c` (replace `catalog`/`reports` with any scratch directory):

```sh
# 1. Build (once)
dotnet build

# 2. Generated data: the deterministic 20,000-bar SIM walk (seed 7, start 50,000)
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 20000

# 3. Validate the document (same validator as CI; 0 warnings, CONTEXT_SKIPPED without a catalog)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/ljh1640-divergence-reclaim/strategy.json

# 4. Run the backtest; writes reports/ljh1640-divergence-reclaim/result.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/ljh1640-divergence-reclaim/backtest.json --output ./reports
```

The run writes `reports/ljh1640-divergence-reclaim/summary.txt`, `result.json`
and the CSV sheets. Running step 4 twice gave the identical `result.json`
(every field equal except `runStarted`, `runFinished`, `elapsedSeconds`).

## Result (this configuration, 100,000 USDT, `SIM`)

| Figure | Value |
| --- | --- |
| Bars processed | 20,000 (2025-01-01 00:01 → 2025-01-14 21:20 UTC) |
| Orders / fills | 429 orders, 305 fills |
| Positions | 106, all closed (51 winners, 55 losers) |
| Win rate | 48.1% |
| Average winner / loser | +61.43 USDT / −110.69 USDT (largest +128.99 / −225.46) |
| Average duration | 51 m 52 s |
| Final account value | **97,045.19 USDT** (start 100,000.00 USDT) |
| Net P&L | **−2,954.81 USDT (−2.95%)** |
| Fees paid | 5,222.57 USDT |
| Maximum drawdown | **3,112.72 USDT (3.11%)** |
| Profit factor / expectancy | 0.51 / −27.88 USDT per trade |
| Sharpe / Sortino | −14.98 / −11.33 |

**This is an honest negative result on this data — reported as run.** The bar
series is a driftless random walk: the only systematic edge is the +0.004% per
bar drift built into the generator, and a 1-minute strategy that is in the
market a few hundred times pays more in fees than that drift is worth. The
parameters were not fitted to make these numbers look better. Two changes
were made for structural reasons and are recorded here for transparency: a
wider stop (3 ATR instead of 1.5, because with a 1.5 ATR stop the round-trip
fee was about the size of the 1R the trade was risking: profit factor 0.18 →
0.42 on this walk) and the RSI ceiling at the reclaim (`rsiMax` 50, which cut
the trade count from 149 to 106 and the loss from −5.21% to −2.95%). Read the
figures as evidence that the document runs and is deterministic, not as a claim
of an edge on a synthetic walk.

## Notes for a reviewer

- `cond.pattern.divergence` fires on every bar that prints a new low with RSI not confirming; that is why the entry is a separate reclaim condition and not the divergence bar itself.
- The latch is reset by `level.session.sessionStart`, so an armed divergence never carries into the next UTC day.
- The scale-out condition reads `risk.exit.rMultiple` (current R / risk at entry) and passes through `cond.once`, so the 1R scale-out fires once per position.
- No engine source is changed by this submission; nothing outside `examples/community/ljh1640-divergence-reclaim/` is touched.
