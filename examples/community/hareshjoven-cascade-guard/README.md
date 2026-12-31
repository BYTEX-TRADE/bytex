# Cascade guard

A plugin node that switches a strategy off while a liquidation cascade looks likely, an example strategy that uses it, and a harness that replays crash days through any BYTEX document with and without the guard.

**Short version of the evidence:** with its default settings the guard cut the damage of one fast crash by about two thirds, helped a little in another, never tripped in the largest one, and lowered the whole-period return of four of the five documents tested. It is a tool to test on your own strategy, not a free improvement.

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

## The example strategy

The strategy document is [CascadeGuard/strategy.json](CascadeGuard/strategy.json). It uses the guard node, so it needs the plugin loaded.

| | |
| --- | --- |
| Market | Bybit BTCUSDT linear perpetual, 5-minute bars |
| Entry | RSI(14) crosses back above 30 while the close is above EMA(864), and the guard says safe |
| Exit | 1% target, 2% stop, 144-bar time stop, or the guard trips |
| Size | 95% of free balance at 1x, one position at a time |

The strategy loses money. The first version had no EMA filter and lost 79% without the guard and 72% with it. The filter was added once, for that reason, and no other setting was tuned.

## Run it

From the repository root, with the .NET 10 SDK. The data comes from Bybit's public endpoints through the engine's own adapter, needs no key, and is not included here.

```sh
dotnet build examples/community/hareshjoven-cascade-guard/CascadeGuard.Tests -c Release
dotnet run -c Release --project examples/community/hareshjoven-cascade-guard/StressReplay -- fetch --catalog ./catalog --from 2025-08-25 --to 2026-12-22
dotnet run -c Release --project src/Bytex.Cli -- --plugins examples/community/hareshjoven-cascade-guard/CascadeGuard/bin/Release/net10.0 documents validate --document examples/community/hareshjoven-cascade-guard/CascadeGuard/strategy.json
dotnet run -c Release --project src/Bytex.Cli -- --plugins examples/community/hareshjoven-cascade-guard/CascadeGuard/bin/Release/net10.0 backtest --config examples/community/hareshjoven-cascade-guard/backtest.json --output ./reports
```

`fetch` took about a minute. It should report 139,394 bars, 1,453 funding rates, no gaps and this SHA-256 over the values:

```text
ef58d9022f14823e21cdfbc0cad420818e43293c421ad8f48be71b9c9d53c160
```

`backtest.json` covers the last 90 days of that data, 2026-09-23 to 2026-12-22, which keeps `result.json` small. It starts with 100,000 USDT on a margin account, the venue's listed fees (0.02% maker, 0.055% taker), funding charged, no parameter overrides and no seed. Figures to check, in USDT:

| Fills | Closed positions | End balance | Fees | Max drawdown |
| ---: | ---: | ---: | ---: | ---: |
| 47 | 23 | 84,936.14 | 2,074.49 | 16,565.04 (16.32%) |

Built on engine commit `0cc833d`.

## Stress replay

```sh
dotnet run -c Release --project examples/community/hareshjoven-cascade-guard/StressReplay -- run --catalog ./catalog --output stress.json --document <any-document.json>
```

If the document already has a guard, the comparison run switches it off. If it has none, the harness adds one: it gates every buy and closes on a trip. It refuses documents that open shorts, grids and DCA, because it cannot wire those safely.

The crash windows are the five largest daily falls in the data whose windows do not overlap, picked from prices alone. Each runs from the day before to three days after. Measuring starts 31 days in, once the funding history is full.

Drawdown without and with the guard:

| Document | Whole period | 2026-02-05 (-14.0%) | 2026-12-04 (-13.9%) | 2025-10-10 (-7.3%) | 2026-12-10 (-6.9%) | 2026-01-31 (-6.6%) |
| --- | --- | --- | --- | --- | --- | --- |
| guarded-dip-buyer | 38.0 / 38.7 | 0.4 / 0.4 | 2.3 / 2.3 | 0.1 / 0.1 | 4.6 / 4.6 | 0.0 / 0.0 |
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

The guard and its funding node add a median 5.1 microseconds per bar (3.2 to 11.3 over 9 paired runs of 139,394 bars), measured with a guard nothing listens to so that both runs trade identically.

```sh
dotnet run -c Release --project examples/community/hareshjoven-cascade-guard/StressReplay -- overhead --catalog ./catalog --document examples/community/hareshjoven-cascade-guard/StressReplay/Documents/always-long.json
```

## Limits

- One market, one bar length, 16 months, five crash windows. That is too little to call any setting proven.
- All 28 stop fills in the example strategy's full-period run landed exactly on their trigger, even in a crash. Real stops would fill worse, with or without the guard.
- The simulated market orders fill on the bar that triggers them, with no delay.
- Funding warnings need `fundingWindow` settlements of history, 30 days at the default. Live, that history starts empty.
- The guard only sees closed bars. A fall that happens inside one 5-minute bar is over before it can react.

## Tests

```sh
dotnet test examples/community/hareshjoven-cascade-guard/CascadeGuard.Tests -c Release
```

22 tests run the node through the real engine: each warning on its own, trip, cooldown, shorts, restart, and the harness's wiring and measurements.
