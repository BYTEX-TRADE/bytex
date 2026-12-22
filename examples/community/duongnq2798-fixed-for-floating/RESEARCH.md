# Research log

Everything from "Pass criteria" up to "Holdout" was written before any 2025 or 2026 data was downloaded, except the first paragraph under "What was tried" and the bracket on unrounded figures under "What development says", which reviews asked for.

## Protocol

- Development: 2021-01 to 2024-12. Every choice was made on it. Holdout: 2025-01 to 2026-11, with nothing tuned on it.
- `freeze.sha256` holds the SHA-256 of the strategy source and `backtest.json` as they were at the freeze, with LF line endings. The criteria have no hash. The hashes cannot prove the order of events, because the frozen hashes and the holdout result reached Git in the same commit. The order is my statement.
- Two of those files have changed since, for the reasons given under "Holdout". Undoing the changes gives the frozen hashes back. `verify` does that and prints a line for each of the six files. By hand, on files with LF line endings:

```sh
sed 's/"closePositionsAtEnd": false/"closePositionsAtEnd": true/' backtest.json | sha256sum
sed -e '/<summary>One clip of a dated leg/,/^$/d' -e 's/ Step(/ Clip(/' SwapBook.cs | sha256sum
```

- The holdout is history, not the future. Before the freeze I had read that another public entry, a spot-perpetual carry, reported about 0.4% a year for 2025-26. No choice was based on it, but it is a hint that carry had become thin.

## Pass criteria, fixed at the freeze

| | Criterion on the holdout |
|---|---|
| P1 | Return above zero at the shipped cost of 10 bp per fill |
| P2 | Drawdown below 10%, account halt not reached |
| P3 | Return not below zero at 15 bp per fill |
| P4 | Sharpe ratio above the "always receive floating" control, both without the account halt |

P1 to P3 ask whether the strategy survives its costs. P4 asks whether the rule adds anything to simply holding the spread.

## What was tried

This is a summary with counts, not a list of every run. Before this entry began, about 22 settings of the plain comparison (trailing funding against the fixed rate, both directions) and a cost range of 5 to 35 bp per fill had already been run in a rough script on the same development years. They looked good at 5 bp and faded by 25 bp, which is why the idea was picked and why costs lead the tests here.

### 1. Prototype, outside the engine: 266 logged runs, 133 for each coin

| Step | Finding | Decision |
|---|---|---|
| Compare trailing funding with the fixed rate, as first planned | Trailing minus fixed had no correlation with what a swap went on to earn, for every look-back from 3 to 180 days | Reject the plain comparison |
| Regress later funding on today's | Funding falls back to about 11% a year, the interest component of the exchange's formula. Half-life 8 to 26 days depending on the horizon | Forecast with a decay to that rate, half-life 14 days |
| Sort swaps by the sign of the forecast carry, held to expiry | BTC +0.68% against -0.71%, ETH +0.88% against -0.68% per swap. Sorting by trailing funding separated nothing | Keep the forecast |
| Trade both directions | The pay-floating side lost money | Receive floating only |
| Roll the dated leg and keep the perpetual | Two fills in place of four | Keep |
| Half-life, look-back, hurdle, band, stop, hour, expiry days, start date | Mostly positive with no isolated peak | Keep the starting values, not the best cell |

### 2. Engine: 5 passes of the 34-row study, about 180 backtests

| Pass | Result at 10 bp | What changed afterwards, and why |
|---|---|---|
| 1 | -12.0% | Two mistakes of mine in the engine limits. One position per instrument refused every second clip. A 4% daily loss limit fired between the two legs' bars, when one leg was marked an hour later than the other. Now 8 positions, and 10% a day, which is one leg moving 20% alone |
| 2 | 6.4%, then 7.1% | Free margin in the simulator ignores the open gain on the perpetual, so rolls after a price fall were refused. Leverage setting 5 to 10; exposure is capped separately |
| 3 | 7.1% | Controls now run without the account halt. A halt is permanent and cut them short |
| 4 | 8.7% | The stop had added up profit over years of rolls; each roll now starts a new one. Account halt 8% to 10%, because three rounds of stops on both coins already cost 9% |
| 5 | 9.2% | `verify` found one leg worth 58,475 USDT unhedged for an hour on 2023-12-27, when volume dried up. An hourly clip is now at most 10% of equity. Largest gap since: 5,933 USDT |

Passes 1 and 2 also had single command-line runs, and pass 5 had three runs with other bar orders: `highFirst` and `lowFirst` gave identical fills, and `closeOnly` cannot trade because it has no opening price.

No parameter of the swap rule (half-life, look-back, hurdle, band, days) was changed after the prototype. Better cells exist in the development table, such as a 7-day look-back at 15.2%. They were left alone.

## What development says before the holdout is opened

- The rule made 9.2% in four years with a 5.9% drawdown.
- The control that always receives floating made 19.4%, twice as much. 18.0 points of that came in 2021. From 2022 to 2024 the rule made about 5.8% and the control about 1.3% (compounded from rounded yearly figures; unrounded it is 5.9% and 1.2%).
- So the rule is not shown to earn more. What it shows is a smaller drawdown and less dependence on one boom.

## Holdout

### First change: one configuration line, after a run that failed

The first holdout run processed every bar and then stopped with "Stop and close could not finish with the available prices and liquidity". `closePositionsAtEnd` tries to sell a whole open leg into 10% of the volume of the last hour, and that hour was too thin. The engine writes no result in that case, so there are no "before" figures to compare with. The console log of that run did list its orders, fills and funding payments, and I had seen its last lines, including four closing fills, but no return or other summary figure.

The only change was `"closePositionsAtEnd": true` to `false` in `backtest.json`: legs still open on 2026-11-30 are valued at their last close. The strategy source was still the frozen one.

### Second change: a gap in the hedge limit, found by a review

The 10% limit on an hourly order was meant to cap what one leg can stand without the other. It did so for one hour only. If the perpetual stopped filling while the quarterly went on trading, the next quarterly order went out regardless. A test with a perpetual that stops trading showed 10, 20, 30, 40 and then 50% of equity unhedged before the broken-leg exit. In the real data the perpetual always filled, so this never happened, but the promised limit was not there.

Now a gap counts against the next order that would widen it, in opening and in closing (`SwapBook.Step`). No parameter changed. The whole run and every table were then made again:

| | Development | Max DD | Sharpe | Holdout | Max DD | Sharpe | Fills |
|---|---|---|---|---|---|---|---|
| Frozen source | +9.17% | 5.93% | 0.74 | -3.33% | 3.96% | -0.96 | 869 |
| With the fix | +9.17% | 5.93% | 0.74 | -3.35% | 3.98% | -0.97 | 878 |

No criterion changed its verdict. The development figures in the sections above are from before the fix; the fix moved none of them by more than 0.03 points.

### Result

| | Criterion | Holdout | |
|---|---|---|---|
| P1 | Return above zero at 10 bp | -3.35% | FAIL |
| P2 | Drawdown below 10%, no halt | 3.98%, no halt | PASS |
| P3 | Return not below zero at 15 bp | -4.13% | FAIL |
| P4 | Sharpe above the control | -0.97 against -0.99 | PASS on paper, a tie in practice |

The strategy did not survive the holdout. No rule or parameter was changed after seeing this, and the holdout was not used to try anything else. The runs made on it are the ones planned at the freeze (the shipped configuration, the controls and the cost table), made once before the second change and once after it, plus repeats of the shipped configuration to confirm that the result is deterministic.

### Why it failed

| Average funding, % a year | 2021 | 2022 | 2023 | 2024 | 2025 | 2026 to November |
|---|---|---|---|---|---|---|
| BTC | 30.6 | 4.2 | 7.9 | 11.9 | 5.1 | 3.4 |
| ETH | 37.5 | 0.8 | 8.3 | 13.0 | 4.9 | 2.2 |

The forecast pulls funding back to 10.95% a year. In the holdout funding stayed at 2 to 5%, so the rule kept expecting a recovery that never came and held one swap per coin almost throughout. 2022 had shown the same weakness in development, with the rule down 1.3%. Costs are not the cause: the price legs lost 9,079 USDT against 7,140 of funding received, before any cost.
