# Cascade guard

A strategy that buys dips in an uptrend and risks 1% of its balance on each trade, and a plugin node that keeps it out of the market while a liquidation cascade looks likely. A harness replays crash days through any BYTEX document with and without that guard.

**Short version of the evidence:** the strategy loses money, on the recent data and on five earlier years it had never been run on. The guard cut the damage of one fast crash by about two thirds, helped a little in another, never tripped in the largest one, and lowered the recent whole-period return of four of the five documents tested. On the earlier years it reduced the strategy's loss by 1.6 points. It is a tool to test on your own strategy, not a free improvement.

Figures come from engine 1.0.3 (commit `3019939`) unless the text says 1.0.1 (commit `0cc833d`).

## The strategy

The idea: inside an uptrend, a sharp dip in Bitcoin often bounces. The danger is the dip that turns into a liquidation cascade, so the guard looks for the signs of one before each entry and while a position is open.

The strategy document is [CascadeGuard/strategy.json](CascadeGuard/strategy.json). It uses the guard node, so it needs the plugin loaded.

| | |
| --- | --- |
| Market | Bybit BTCUSDT linear perpetual, 5-minute bars, long only |
| Entry | RSI(14) crosses back above 30 while the close is above EMA(864), three days of bars, and the guard says safe |
| Exit | whichever comes first: 1% target, 2% stop, 144 bars (12 hours), or the guard trips |

### Risk rules

| | |
| --- | --- |
| Risk per trade | 1% of the free balance, lost if the 2% stop fills at its price |
| Position size | risk divided by the distance to the stop, so about 50% of the balance at the defaults |
| Ceiling | never more than 95% of the free balance, so no borrowing at any setting |
| Open positions | one at a time, no adding to a loser |
| Crash rule | no entry while the guard is tripped, and an open position is closed when it trips |

Fees and funding come on top of the 1%. The worst single trade in the two backtests below cost 1.16% of the balance.

The document first spent 95% of the balance on every trade, which put 1.9% at risk. Only the size was changed since. The signals, target, stop, time stop and guard settings are the same.

One rule was added after seeing a result: the first version had no EMA filter and lost 79% of the recent data without the guard and 72% with it (engine 1.0.1, 95% size). No other setting was tuned.

## Results

Both runs start with 100,000 USDT on a margin account and charge Bybit's listed fees (0.02% maker, 0.055% taker) and funding. There are no parameter overrides and no seed.

### Recent prices, 23 September to 22 December 2026

[backtest.json](backtest.json) produces [result.json](result.json). Amounts are in USDT.

| Version | Engine | Fills | Closed positions | End balance | Return | Fees | Max drawdown |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **1% risk per trade (this version)** | 1.0.3 | 46 | 23 | 91,817.19 | -8.18% | 1,120.74 | 8,971.33 (8.90%) |
| 95% of the balance (before) | 1.0.1 and 1.0.3 | 47 | 23 | 84,936.14 | -15.06% | 2,074.49 | 16,565.04 (16.32%) |

The older version gave the same figures on both engines. The smaller loss comes from the smaller positions and nothing else: both versions opened the same 23 trades and won 7 of them. One of the larger positions needed an extra bar to close, which is the 47th fill.

### Older prices, 25 March 2020 to 25 August 2025

The rules and the plan for this test were committed before the strategy was run on any of this data, in [older/PLAN.md](older/PLAN.md). It was run once, and nothing was changed afterwards. [older/backtest.json](older/backtest.json) produces it on engine 1.0.3.

| Fills | Closed positions | Won | End balance | Return | Fees | Max drawdown |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 2,575 | 1,039 | 56.7% | 47,386.37 | -52.61% | 35,607.13 | 55,128.11 (53.79%) |

| Year | Return | Closed positions | Fees |
| --- | ---: | ---: | ---: |
| 2020 from 25 March | -1.9% | 169 | 7,726 |
| 2021 | -22.0% | 225 | 8,878 |
| 2022 | -10.3% | 159 | 5,551 |
| 2023 | -9.0% | 180 | 5,637 |
| 2024 | -19.0% | 195 | 5,170 |
| 2025 to 25 August | -6.4% | 111 | 2,646 |

It lost in every year, while Bitcoin went from 6,500 to about 113,500 USDT. Fees took 35,607 of the 52,614 USDT lost and funding 4,600, which leaves about 12,400 lost on price alone. The entry has no edge here even before costs.

With the guard switched off the same rules lost 54.4% instead of 52.8%, both measured from 25 April 2020 once the guard has its funding history. It tripped 386 times. In all five of the largest crash windows of those years the strategy held no position, with or without the guard. So this test says nothing about the guard in a crash.

The engine's full `result.json` for this run is 60 MB, so the folder has its totals in [older/totals.csv](older/totals.csv), the years in [older/years.csv](older/years.csv) and the guard comparison in [older/stress.csv](older/stress.csv).

## Run it

From the repository root, with the .NET 10 SDK. The data comes from Bybit's public endpoints through the engine's own adapter, needs no key, and is not included here.

```sh
dotnet build examples/community/hareshjoven-cascade-guard/CascadeGuard.Tests -c Release
dotnet run -c Release --project examples/community/hareshjoven-cascade-guard/StressReplay -- fetch --catalog ./catalog --from 2025-08-25 --to 2026-12-22
dotnet run -c Release --project src/Bytex.Cli -- --plugins examples/community/hareshjoven-cascade-guard/CascadeGuard/bin/Release/net10.0 documents validate --document examples/community/hareshjoven-cascade-guard/CascadeGuard/strategy.json
dotnet run -c Release --project src/Bytex.Cli -- --plugins examples/community/hareshjoven-cascade-guard/CascadeGuard/bin/Release/net10.0 backtest --config examples/community/hareshjoven-cascade-guard/backtest.json --output ./reports
```

For the older prices:

```sh
dotnet run -c Release --project examples/community/hareshjoven-cascade-guard/StressReplay -- fetch --catalog ./catalog-older --from 2020-03-15 --to 2025-08-25
dotnet run -c Release --project src/Bytex.Cli -- --plugins examples/community/hareshjoven-cascade-guard/CascadeGuard/bin/Release/net10.0 backtest --config examples/community/hareshjoven-cascade-guard/older/backtest.json --output ./reports
dotnet run -c Release --project examples/community/hareshjoven-cascade-guard/StressReplay -- run --catalog ./catalog-older --output older.json
```

Each `fetch` takes about a minute and should report no gaps and these figures, with the SHA-256 taken over the values:

| Data | Bars | Funding rates | SHA-256 |
| --- | ---: | ---: | --- |
| recent | 139,394 | 1,453 | `ef58d9022f14823e21cdfbc0cad420818e43293c421ad8f48be71b9c9d53c160` |
| older | 569,826 | 5,936 | `f8a816e87b2e22f5c4a870e7f1d4959e1632982b5e2a4b52fc06d43af2635067` |

If the code changes between these commands, run the first one again: the engine rejects a plugin folder that was built from another commit.

## The node

`cascade.guard` counts three warnings on every closed bar.

| Warning | On when |
| --- | --- |
| Volatility jump | mean true range of the last `fast` bars is at least `volJump` times the mean of the rest of the `lookback` |
| Range break | the close is below every prior low in the `lookback` (above every high when protecting shorts) |
| Crowded funding | the funding rate ranks at or above `fundingPercentile` among the last `fundingWindow` settlements (from the bottom for shorts); ties count half |

At `minSignals` warnings it trips. It releases after `cooldownBars` bars in a row below that count. Until its bar window is full it reports not safe.

- **Inputs:** `bars`, and `funding` from `data.funding:rate`.
- **Outputs:** `safe` for a `flow.gate` in front of entries, `tripped` for an `act.close`, and `signals`, `volRatio`, `fundingPercentile`, `rangeBreak`.
- **Defaults:** `lookback` 288, `fast` 6, `volJump` 3, `fundingWindow` 90, `fundingPercentile` 90, `minSignals` 2, `cooldownBars` 144. They were chosen before the first replay and not changed afterwards.
- **Restarts:** the trip, the quiet count and the funding history are saved. Bar windows refill from warm-up.

## Stress replay

The same recent data, on engine 1.0.3. The four other documents gave the same figures on 1.0.1.

```sh
dotnet run -c Release --project examples/community/hareshjoven-cascade-guard/StressReplay -- run --catalog ./catalog --output stress.json --document <any-document.json>
```

If the document already has a guard, the comparison run switches it off. If it has none, the harness adds one: it gates every buy and closes on a trip. It refuses documents that open shorts, grids and DCA, because it cannot wire those safely.

The crash windows are the five largest daily falls in the data whose windows do not overlap, picked from prices alone. Each runs from the day before to three days after. Measuring starts 31 days in, once the funding history is full.

Drawdown without and with the guard:

| Document | Whole period | 2026-02-05 (-14.0%) | 2026-12-04 (-13.9%) | 2025-10-10 (-7.3%) | 2026-12-10 (-6.9%) | 2026-01-31 (-6.6%) |
| --- | --- | --- | --- | --- | --- | --- |
| guarded-dip-buyer | 22.0 / 22.5 | 0.2 / 0.2 | 1.2 / 1.2 | 0.0 / 0.0 | 2.4 / 2.4 | 0.0 / 0.0 |
| always-long (control) | 67.0 / 75.9 | 20.8 / 20.8 | 29.9 / 27.9 | 15.9 / 5.1 | 9.9 / 9.9 | 13.1 / 13.3 |
| ema-cross | 98.8 / 98.3 | 14.1 / 14.1 | 11.9 / 10.3 | 7.0 / 3.6 | 8.9 / 8.9 | 9.7 / 8.3 |
| breakout-retest | 65.3 / 81.7 | 7.9 / 7.9 | 5.0 / 6.8 | 3.6 / 4.0 | 9.1 / 9.1 | 4.8 / 7.9 |
| support-bounce | 77.5 / 93.0 | 4.0 / 3.8 | 3.3 / 8.5 | 4.7 / 2.8 | 4.5 / 9.1 | 3.2 / 2.5 |

All figures are percent. `always-long` holds a position whenever it may, so its difference is the guard alone. The last three are the documents shipped with the engine, moved to this market and to 5-minute bars, which they were not designed for. Returns, time underwater, longest time underwater and fills are in [results/stress.csv](results/stress.csv), and the trip times in [results/trips.csv](results/trips.csv).

What this shows:

- **It works on a sudden crash from calm.** On 10 October 2025 the control's drawdown fell from 15.9% to 5.1%.
- **It misses a crash that builds up.** Before 5 February 2026 volatility was already high, so the jump over its own baseline stayed under 3 and nothing tripped.
- **False alarms are expensive.** It tripped 95 times. On the control that turned a 60.2% loss into 71.1%, from fees and missed rebounds.
- **A smaller balance magnifies later windows.** A fixed-size document that has already lost more shows a larger percentage drawdown even in a window without a trip, as `support-bounce` does on 10 December 2026.

### Sensitivity

`grid` replays 27 settings: `minSignals` 1 to 3, `volJump` 2 to 4, `fundingPercentile` 80 to 95. Every row is in [results/grid-guarded-dip-buyer.csv](results/grid-guarded-dip-buyer.csv) and [results/grid-always-long.csv](results/grid-always-long.csv).

- `minSignals` 1 did best on both documents. On the control it changed the whole-period return by -3.9 to +11.8 points and saved 10.5 to 14.6 points of drawdown in the average crash window. It also tripped 223 to 281 times. The market fell over this period, so any rule that sits out more looks good; this is not evidence that 1 is the better default.
- `minSignals` 2, the default, cost the control 6.9 to 13.7 points of return in all nine combinations.
- `minSignals` 3 trips at most 24 times and changes little.

### Cost

On engine 1.0.1 the guard and its funding node added a median 5.1 microseconds per bar (3.2 to 11.3 over 9 paired runs of 139,394 bars), measured with a guard nothing listens to so that both runs trade identically.

```sh
dotnet run -c Release --project examples/community/hareshjoven-cascade-guard/StressReplay -- overhead --catalog ./catalog --document examples/community/hareshjoven-cascade-guard/StressReplay/Documents/always-long.json
```

## Limits

- One market and one bar length. The older test is one run on one more stretch of the same market.
- The crash comparison covers 16 months and five crash windows. That is too little to call any guard setting proven.
- Every stop fill landed exactly on its trigger, 28 in the example strategy's full recent period and 215 in the older test, even in a crash. Real stops would fill worse and cost more than 1%, with or without the guard.
- The simulated market orders fill on the bar that triggers them, with no delay.
- Funding warnings need `fundingWindow` settlements of history, 30 days at the default. Live, that history starts empty.
- The guard only sees closed bars. A fall that happens inside one 5-minute bar is over before it can react.

## Tests

```sh
dotnet test examples/community/hareshjoven-cascade-guard/CascadeGuard.Tests -c Release
```

29 tests run through the real engine: each warning on its own, trip, cooldown, shorts, restart, the position size and what a stop-out costs, and the harness's wiring and measurements.
