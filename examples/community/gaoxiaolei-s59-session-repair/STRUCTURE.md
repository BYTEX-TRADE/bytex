# Does the decline continue after a failed recovery?

**No persistent downside signal emerged.** Six hours after failure, prices fell 5.31 bp on average in development and rose 8.55 bp in the holdout. Neither interval excludes zero. Buying a second recovery with higher lows lost 4.11 USDT per closed trade after costs in the holdout. I kept the default unchanged.

[Fixed design](structure-plan.md) · [Event estimates](structure-events.csv) · [70 Bytex runs](structure-runs.csv) · [Excluded dates](structure-omitted.csv) · [Reproduction](#reproduce)

## Signal and clock

1. Use the first three consecutive minute closes above the UTC open after a low at least 0.30% below it. The third close must arrive by 16:00 UTC. This is the original one-shot recovery.
2. Classify the 30 minutes **before the three confirming bars**. A higher low means the second 15-minute minimum strictly exceeds the first. Keep early signals with less history in their own group.
3. A failure is the first close strictly below the open in the next 60 minutes. Start the continuation measurement at this close. The failure is never used to decide a trade at the earlier recovery.
4. Wait at most 60 more minutes for another three closes above the open, ending by 17:00. Buy only if the earlier structure was rising and the lowest price from the failure through the second confirmation strictly exceeds the session low frozen at the first recovery. A rejection consumes this signal. No third attempt.

For example, a first confirmation at 00:33 uses lows from minutes 1–15 and 16–30. Closes 31–33 establish the recovery. If minute 34 fails, the earliest new entry is 00:37. The [counterfactual test](test_structure.py) gives the same history two opposite endings. Both versions enter at the same minute and then exit by stop or target.

## Independent historical check

I reused 2022–23 BTC, ETH and SOL as development data. The eight holdout blocks are 2024 and 2025 BNB, LTC, XRP and ADA. Their 96 Binance monthly spot archives have no overlap with the three earlier archive lists. The check changes years and assets together. Other experiments used some of these dates on different assets, and coins can share shocks. This is a historical test, not an independent live trial. The local plan was fixed before I measured returns.

| Six hours from failure | First signals | Failed within 1h | Price lower after 6h | Mean downside, bp | 95% interval, bp |
|---|---:|---:|---:|---:|---:|
| Development | 1,604 | 1,153 | 586 | +5.31 | [−12.52, +25.84] |
| Held out | 2,236 | 1,614 | 775 | −8.55 | [−19.07, +2.44] |
| Held out · higher low | 1,050 | 772 | 376 | −9.25 | [−22.39, +4.24] |
| Held out · flat or lower low | 677 | 476 | 231 | +1.04 | [−13.76, +16.85] |
| Held out · early | 509 | 366 | 168 | −19.53 | [−43.55, +6.25] |

![Six-hour downside estimates by structure](structure.svg)

Downside is 10,000 × (1 − later close / failure close). A positive value means further decline. This measures the price path only. There are no short orders, borrow or leverage. The [event table](structure-events.csv) includes one-hour diagnostics and net long marks at both horizons, subtracting 10 bp on each side including the changed exit notional.

For 1,585 failures with a complete same-year comparison, the extra downside versus the same clock exactly seven days earlier averaged −0.63 bp [−11.32, +10.64]. The comparison does not require a signal on the earlier date. It matches time of week but cannot control every market condition.

## What the engine actually traded

All five arms use the same ATR ceiling, 25 bp room check, loss cooldown, closed-equity brake, 0.6% stop, 1.2% target and six-hour timeout. The first arm includes the account brake. It differs from the stock JSON default, which can run without plugins. The older optional volume and trend gates are off throughout. Each asset-year starts with 100,000 USDT in a separate SIM cash account. Totals below are sums across eight blocks, with no shared equity or compounding.

| Held-out rule | Trades | Fees, USDT | Net USDT | Net / trade | Worst block drawdown, USDT | Positive blocks |
|---|---:|---:|---:|---:|---:|---:|
| First recovery | 484 | 2,511.70 | −1,582.54 | −3.27 | 732.37 | 1/8 |
| First with higher low | 285 | 1,582.91 | −550.11 | −1.93 | 478.79 | 2/8 |
| Second, no structure filters | 393 | 2,011.99 | −1,340.17 | −3.41 | 758.23 | 1/8 |
| Second with both low checks | 228 | 1,275.54 | −936.94 | −4.11 | 549.62 | 2/8 |
| Same candidate, double fees | 229 | 2,459.53 | −1,969.13 | −8.60 | 651.96 | 0/8 |

**Why the candidate failed.** Of 574 qualifying second signals, 248 passed ATR and price room. The engine took 228 after cooldown and the account brake, which paused five otherwise eligible entries. Gross P&L of 338.60 USDT covers about 2.65 bp per side at the observed turnover, below the simulated 10 bp. This is a fixed-fill diagnostic. Changing fees can change sizing, loss streaks and even trade count, as in the 20 bp stress run.

The candidate's 95% month-bootstrap interval for mean net USDT per trade was [−6.80, −1.22]. Only LTC 2025 and ADA 2024 finished positive. The candidate reduced worst drawdown relative to first recovery, but missed the profit, breadth, relative expectancy and stress requirements. In development it lost 552.61 USDT over 183 trades, versus 813.61 over 337 for first recovery. Fewer trades reduced total losses while mean loss increased from 2.41 to 3.02 USDT.

**Why I did not switch to the higher-low first entry.** That control had the smallest loss in the holdout, yet its interval was [−4.83, +1.47] USDT per trade and the development mean was −3.05. Choosing it after seeing the holdout would reuse the test data. No threshold was changed.

## Reproduce

Use the [pinned checkout and prerequisites](README.md#reproduce), Python 3.10+ and fresh output paths. This study adds a stateful [minute-bar node](Brake/StructureNode.cs) to the existing optional plugin. The engine source stays unchanged. Test the synthetic paths without downloading market data, then run the two historical samples in order.

```sh
set -e
entry=examples/community/gaoxiaolei-s59-session-repair
dotnet build -c Release -m:1
dotnet test "$entry/Brake.Tests" -c Release -m:1
python3 -B -m unittest discover -s "$entry"
python3 -B "$entry/test_structure.py" --replay ../recovery-counterfactual
for sample in dev test; do
    for phase in events engine verify; do
        python3 -B "$entry/structure.py" "$phase" "$sample" --root ../recovery-work --jobs 2
    done
done
python3 -B "$entry/structure_chart.py" > ../structure.svg
```

- The [runner](structure.py) verifies 72 [development](archives.sha256) and 96 [holdout](structure.sha256) archive digests. Pre-downloaded ZIPs may be placed in `../recovery-work/cache`. Use exchange timestamps in milliseconds through 2024 and microseconds from 2025. Convert to completed minute closes. Omit four incomplete asset-days in 2023 and none in the holdout. Windows count observed bars across omitted dates. Structure resets each UTC day. State and equity reset each January.
- For a single replay, the generated document and configuration are `candidate.json` and `candidate-config.json` under `../recovery-work/test/XRP/2025/`, for example. The plugin directory is `$entry/Brake/bin/Release/net10.0`. Each arm keeps orders, fills and positions under its own `session-repair` folder. Use the same machine paths as the generated configuration.
- Simulated ticks are 0.01 for BTC and ETH, 0.0001 for SOL, LTC and BNB, and 0.00001 for XRP and ADA. Size increment is 0.000001. The 5% free-cash and 5,000 USDT caps apply alongside [fixed unit limits](structure-plan.md). Dollar means depend on these sizes.
- The Python scan independently reconstructs the signal clock, filters, cooldown and brake decisions. It checks every buy timestamp, order size, fees, ending cash and flat positions. The six first-entry development controls must reproduce the earlier [brake rows](controls.csv). Verification compares all generated rows and omitted dates with the shipped tables.
- Intervals resample whole calendar months 5,000 times with seed 2718, keeping markets together. Each draw pools the sums and counts. Only 24 months per sample are available. Intervals are descriptive and do not adjust for testing several subgroups.
