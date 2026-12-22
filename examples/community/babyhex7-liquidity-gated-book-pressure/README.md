# Liquidity-Gated Book Pressure (BTCUSDT perpetual, order book)

A C# strategy that trades **from the order book, not from candles**. It reads 25 levels of the Binance BTCUSDT
book every second and uses them three ways:

1. **Signal**: a one-minute range breakout is taken only when the smoothed book imbalance pushes the same way
   (bids heavier for a long, asks heavier for a short).
2. **Gate**: the breakout is ignored when the side it runs into is thin against its own last hour. On a thin book,
   imbalance is a ratio of small numbers. In-sample it carried no information (see *Research*).
3. **Execution**: the position is sized by risk, then refused if the visible book could not take it back within
   5 bps. It is entered and exited in child orders, each sized so that its average fill price stays within 1 bp of the mid and
   it takes no more than 25 % of the visible size.

The question it answers, and that a candle strategy cannot: *how much of a signal's edge survives the book you
actually trade into, and at what size does it stop surviving?*

## Result, out of sample (the headline): it loses, in two separate years

The parameters were locked on 2024 by a rule written down before the grid ran ([`research/PROTOCOL.md`](research/PROTOCOL.md)),
then run once on the twelve 2025 days. This is that run: [`backtest.json`](backtest.json) and
[`result.json.gz`](result.json.gz) (the engine's `result.json`, gzipped because its per-second equity curve makes it
96 MB; `gunzip -k result.json.gz` restores it byte for byte, SHA-256 `8df54cb3…39b95c3`).

| Figure (USDT unless stated) | **Out-of-sample 2025** (reported run) | Second holdout 2026 | In-sample 2024 |
|---|---:|---:|---:|
| Days | 12 | 11 | 12 |
| Starting equity | 100,000.00 | 100,000.00 | 100,000.00 |
| Ending equity | **95,417.71** | 95,598.88 | 107,330.87 |
| Net PnL | **−4,582.29 (−4.58 %)** | −4,401.12 (−4.40 %) | +7,330.87 (+7.33 %) |
| Commissions | 4,695.67 | 4,177.31 | 4,818.30 |
| Funding paid (−) / received (+) | −8.87 | +1.80 | −49.45 |
| Gross before commissions | +113.38 | −223.81 | +12,149.18 |
| Max drawdown | 6,577.46 (6.51 %) | 4,651.36 (4.64 %) | 1.80 % |
| Trades (long / short) | 96 (49 / 47) | 86 (44 / 42) | 95 (50 / 45) |
| Win rate | 34.4 % | 37.2 % | 49.5 % |
| Orders / fills | 198 / 312 | 191 / 282 | — |
| Months positive | 3 of 12 | 4 of 11 | 7 of 12 |

The 2026 column is the same `backtest.json` with only the catalog (and the run id) changed
([`backtest-holdout-2026.json`](backtest-holdout-2026.json), summary in
[`research/holdout-2026-summary.txt`](research/holdout-2026-summary.txt)). It was declared in the protocol before
the 2026 data was read, and run once after the decision in *Research* §6 not to build a revised version. December
2026 is left out because Binance had not yet published that month's funding archive.

Figures a reviewer can check in `result.json`: `currencies[0].endingBalance` = 95417.70782383,
`currencies[0].totalCommissions` = 4695.6719261, `currencies[0].maxDrawdownPercent` = 6.507…, `trades.closedPositions`
= 96, `len(fills)` = 312, `len(funding)` = 17, `applied` = `["bookDepth","funding","partialFills"]`.
The run is deterministic: run twice, the two `result.json` files hash the same without their wall-clock fields
([`research/determinism-results.txt`](research/determinism-results.txt)), and rebuilding both catalogs from the raw
files with `prepare-data.sh` and running it a third time gives the same hash, `39e977e9…fe4357`. A fresh
`result.json` differs from the one here only in `runStarted`, `runFinished` and `elapsedSeconds`.

**Reading.** Out of sample the signal had no edge left, in either year: gross +113 USDT on 96 trades in 2025 and
−224 on 86 in 2026, about zero, so the loss is the commissions. The in-sample profit leaned on one month (August 2024, +3,296 of +7,331) and on a parameter at the edge of
the grid (pressure 0.3 was the highest level tried). The edge position was known when the parameters were locked;
the monthly split was only looked at after the out-of-sample run. What does hold up is the measurement of
execution, below.

## Market, data and window

| | |
|---|---|
| Market | Binance USDT-M perpetual BTCUSDT, `bx-market:v2/BINANCE/BTCUSDT-PERP` (instrument: `btcusdt-binance-perp.instrument`, JSON fetched from the venue by the engine and named `.instrument` so the examples' JSON check does not read it as a strategy document; fees 0.02 % maker / 0.05 % taker) |
| Input | `book_depth`: L2 snapshots, 25 levels a side, sampled to 1 per second, plus `funding` settlements |
| Book source | [Tardis.dev](https://docs.tardis.dev/downloadable-csv-files) `binance-futures/book_snapshot_25`, the first day of every month (free, no API key) |
| Funding source | Binance's published settled rates, `data.binance.vision/data/futures/um/monthly/fundingRate/BTCUSDT/` |
| In-sample | 2024-01-01 … 2024-12-01, 12 days (all research and parameter choice) |
| Out-of-sample | 2025-01-01 … 2025-12-01, 12 days, run once with locked parameters |
| Second holdout | 2026-01-01 … 2026-11-01, 11 days, same locked parameters, run once |
| Venue model | `bookType: L2`: market orders walk the replayed book (`applied: bookDepth, partialFills, funding`) |
| Account | margin, 100,000 USDT, leverage 1 (the strategy never holds more than 0.5x equity) |

Every downloaded file is pinned by SHA-256 in [`data.sha256`](data.sha256): 35 perpetual book days, 35 funding
months and the 24 spot book days of the first version. `prepare-data.sh` builds the 2024 and 2025 catalogs; for 2026,
run its perpetual `prep` call once more with `--catalog ./data-lgbp/catalog-perp-2026` and `--dates` set to the first
day of each month from 2026-01-01 to 2026-11-01.
The funding archives' hashes are the ones Binance publishes beside each file.

## Rules

All prices are mids of the replayed book. One position at a time, long or short.

**Session.** Every data day is a session: the strategy warms up for 60 minutes, opens nothing after 22:00 UTC,
and is flat by 23:30 UTC. A gap of more than 120 s in the data starts a new session.

**Signal (every book update, flat only).**
- `pressure` = EMA(60 updates) of `BookImbalance(25)` = (bid size − ask size) / (bid size + ask size) over 25 levels.
- `range` = high and low of the last `breakoutMinutes` (30) one-minute mid closes.
- Long: mid > range high and pressure ≥ `pressureThreshold`. Short: mid < range low and pressure ≤ −`pressureThreshold`.
  The code's default is 0.2; the reported run uses 0.3, chosen in-sample (see *Research*).
- A breakout is used once. That side re-arms only after the mid has been back inside the range.
- **Depth gate**: the visible notional on the side being run into (asks for a long, bids for a short) must be at
  least `depthQualityRatio` (0.5) × its median over the last 60 one-minute samples.

**Risk.**
- Stop distance = max(2 × σ₁ₘ × √30 × mid, 40 bps), where σ₁ₘ is the standard deviation of the last 60 one-minute returns.
- Size = min(0.5 % of equity ÷ stop distance, 0.5 × equity ÷ mid, free cash ÷ mid), rounded to the 0.001 BTC step.
- Target = entry ± `targetR` (2.0) × stop distance. At +1R the stop moves to entry plus both taker fees.
- Time stop after 120 minutes. Flatten at 23:30 UTC.
- Session governor: no new trade once the session has lost 1.5 % of its starting equity, and a 60-minute
  cool-down after two losing trades in a row.

**Execution (liquidity-gated mode).**
- Before entering: the opposite side of the book (bids for a long, asks for a short) must hold the whole position
  within 5 bps of the mid, or the signal is refused.
- Entry children: each is min(remaining, size whose average price is within 1 bp of the mid, 25 % of visible size) and waits while the
  pressure points against the trade. One child in flight at a time. Whatever is filled after 120 s is the position.
- Exit children: the same, with 5 bps instead of 1 bp for stops and the end-of-day flatten.
- `execution: "naive"` turns all of this off: one market order in, one out. It is the control.

## Run it

From the repository root, with the .NET 10 SDK:

```sh
# 1. data: ~2 GB of downloads, every file checked against data.sha256 (about 4 minutes after the download)
bash examples/community/babyhex7-liquidity-gated-book-pressure/prepare-data.sh

# 2. plugin
dotnet build -c Release examples/community/babyhex7-liquidity-gated-book-pressure/Babyhex7.LiquidityGatedBookPressure.csproj \
  -o ./data-lgbp/plugins/lgbp

# 3. the reported run (out-of-sample, locked parameters), about one minute
dotnet run -c Release --project src/Bytex.Cli -- --plugins ./data-lgbp/plugins \
  backtest --config examples/community/babyhex7-liquidity-gated-book-pressure/backtest.json
# writes ./reports-lgbp/lgbp-oos/result.json and summary.txt; compare with result.json.gz and result-summary.txt here

# 4. controls and determinism (out-of-sample), about fifteen minutes
python3 examples/community/babyhex7-liquidity-gated-book-pressure/research/oos_controls.py
python3 examples/community/babyhex7-liquidity-gated-book-pressure/research/determinism.py

# 5. tests (25, including scenario tests on hand-built books)
dotnet test examples/community/babyhex7-liquidity-gated-book-pressure/tests -c Release
```

The research lives in [`research/`](research), each script with its output beside it: `event_study.py` (raw
files, before any strategy code), `insample-grid.json` (the spot grid), `insample-perp-grid.json` (the perpetual
grid and ablations), `select_params.py` (the parameter choice, applied mechanically), `oos_controls.py` (the
out-of-sample controls), `determinism.py` (the reported run twice, compared) and `summarize.py` (tables from
`result.json`). Run a grid with `backtest --config <grid>.json` as in step 3; the spot grid and the event study need `prepare-data.sh --spot` first. The protocol, written before the
perpetual grid ran and amended as things happened, is [`research/PROTOCOL.md`](research/PROTOCOL.md).

## Research

### 1. Event study (spot, in-sample days, raw files)

Before any strategy code: every break above the 15-minute high on the twelve 2024 spot days, split by what the book
looked like ([`research/event_study.py`](research/event_study.py), output in
[`research/event-study-results.txt`](research/event-study-results.txt)).

| Breakout condition | n | Mean mid return after 30 min | after 60 min (hit rate) |
|---|---:|---:|---:|
| Ask side not thin, bid pressure behind it | 427 | +4.3 bps | +4.2 bps (0.52) |
| Ask side not thin, no pressure | 181 | −0.7 bps | −12.1 bps (0.44) |
| Thin ask side, bid pressure | 1,325 | +0.6 bps | −0.5 bps (0.49) |
| Thin ask side, no pressure | 239 | +3.1 bps | −4.9 bps (0.50) |

The starting idea had been that a thin book lets a breakout run ("liquidity vacuum"). The data said the opposite:
pressure only means something when the book behind it is real. That is why the depth gate exists.

### 2. Spot first, and why the strategy left spot

The first version was long-only on Binance spot BTCUSDT (taker 0.10 %, so a round trip costs 20 bps). Its 2024 grid,
rerun with the fixed code (section 5): [`research/insample-spot-results.md`](research/insample-spot-results.md).

| | 27 grid points | Default point (30 / 0.2 / 2.0) |
|---|---|---|
| Net PnL | **all 27 negative**, −1,590 … −6,766 USDT | −2,436 USDT |
| Gross before commissions | all positive, +1,344 … +6,824 USDT | +5,487 USDT |
| Gross per round trip | 3.6 … 15.9 bps (median 10.1) | 13.9 bps |
| Cost per round trip | 20 bps | 20 bps |

The signal had a gross edge on spot, smaller than the cost of trading it. The ablations agreed with the event study
(depth gate off: 6.1 bps; both filters off: 5.5 bps, against 13.9 with them). That is why the strategy moved to the
USDT-M perpetual, where a taker round trip costs 10 bps, and was made symmetric so it can short. The 2025 spot days
were never run.

### 3. Perpetual in-sample grid (2024, shorts allowed, funding charged)

Full table: [`research/insample-perp-results.md`](research/insample-perp-results.md). The pressure threshold is the
axis that matters: every one of the nine 0.3 points made money, most 0.1 and 0.2 points lost.

| Pressure threshold | Net PnL range over its 9 points (USDT) | Max drawdown range |
|---|---|---|
| 0.1 | −6,654 … +1,971 | 2.5 – 8.4 % |
| 0.2 | −4,221 … +2,427 | 2.7 – 5.8 % |
| 0.3 | +1,418 … +8,527 | 1.8 – 2.5 % |

Ablations at the default point (30 / 0.2 / 2.0, net +2,427): depth gate off −2,639; pressure filter off −1,027;
both off −1,048; long only −43; naive execution +2,423. So in-sample each filter earned its place, the shorts
carried the result (long only −43 against +2,427 with both sides), and execution style changed nothing at 100,000 USDT.

`select_params.py` applied the declared rule (best mean of a point and its grid neighbours, at least 30 trades) and
chose **breakout 30 min, pressure 0.3, target 2R** (plateau score +5,239, own net +7,331, 95 trades):
[`research/insample-perp-selection.md`](research/insample-perp-selection.md).

### 4. Out-of-sample controls (2025, locked parameters, one thing changed at a time)

[`research/oos-controls-results.md`](research/oos-controls-results.md), produced by `research/oos_controls.py`.

| Variant | Start | Trades | Net PnL | Return | Commissions | Max DD | Orders | Entry / exit slippage vs arrival mid | Refused for exit liquidity |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **Reported run (gated)** | 100k | 96 | −4,582 | −4.58 % | 4,696 | 6.51 % | 198 | 0.01 / 0.11 bps | 0 |
| Naive execution | 100k | 96 | −4,581 | −4.58 % | 4,696 | 6.50 % | 192 | 0.01 / 0.10 bps | 0 |
| Depth gate off | 100k | 112 | −3,595 | −3.60 % | 5,500 | 3.79 % | 293 | 0.12 / −0.01 bps | 0 |
| Pressure filter off | 100k | 127 | −3,988 | −3.99 % | 6,128 | 6.04 % | 272 | −0.09 / 0.12 bps | 2 |
| Long only | 100k | 69 | −2,298 | −2.30 % | 3,401 | 3.28 % | 141 | 0.02 / 0.01 bps | 0 |
| Taker fee 0.075 % | 100k | 96 | −6,838 | −6.84 % | 6,962 | 8.18 % | 198 | 0.01 / 0.11 bps | 0 |
| Gated, 1M | 1M | 97 | −48,617 | −4.86 % | 47,400 | 6.59 % | 657 | 0.23 / 0.29 bps | 3 |
| Naive, 1M | 1M | 96 | −46,863 | −4.69 % | 46,982 | 6.59 % | 249 | 0.08 / 0.19 bps | 0 |
| Gated, 5M | 5M | 58 | −192,249 | −3.84 % | 142,737 | 4.21 % | 1,368 | 0.50 / 0.50 bps | 195 |
| Naive, 5M | 5M | 96 | −242,513 | −4.85 % | 234,690 | 6.70 % | 758 | 0.35 / 0.40 bps | 0 |

What the controls say:

- **Out of sample the filters made it worse, not better.** Before commissions, the reported run made +113 USDT;
  with the depth gate off +1,904, with the pressure filter off +2,140. In 2024 the ablations (at the default point) pointed the other
  way. That reversal is the clearest sign the in-sample filters were fitted to 2024 rather than found.
- **At 100k the loss is the commissions.** Every 100k variant is between +113 and +2,140 USDT before commissions and
  between 3,401 and 6,962 in commissions; a 0.075 % taker makes the run 2.3 points worse. The edge to beat is 10 bps
  a round trip on the perpetual, and the signal did not have it in 2025.
- **The BTCUSDT perpetual book is deep.** At 100k the gated and naive runs differ by 2 USDT, at 1M by 3.7 % of the loss (1,754 USDT, 0.18 points of equity), and
  slippage stays around half a basis point even at 5M equity (0.5008 bps on the gated exits) (2.5M notional a trade).
- **At 5M the exit-liquidity check is the control that acts.** It refused 195 signals whose exit the visible book
  could not take within 5 bps, so the gated run made 58 trades instead of 96 and lost 50,000 USDT less. Most of that
  saving is simply fewer trades of a losing signal; it says the gate works as a capacity limit, not that it makes money.
- **Slicing a momentum entry costs drift.** At 1M the gated entries paid 0.23 bps against 0.08 for naive: children
  that wait for the next second and for pressure to agree arrive after the price has moved. On a book this deep,
  waiting costs more than impact.

### 5. A timing bug found on the way, and why it matters for any book strategy here

The engine publishes book snapshots on a timer, re-sending the cached book every interval, also through a data gap.
These catalogs jump a month between days, so a strategy that reads `Clock` sees one endless session: no new warm-up,
and a risk governor halted on one day stays halted for the rest of the run. The first grid showed it (3,112 of 3,139
signals refused). The strategy now takes its time from `OrderBook.TsLast` and skips unchanged books;
[`tests/SessionGapTests.cs`](tests/SessionGapTests.cs) fails without the fix. Every number in this README was
produced after it; [`research/PROTOCOL.md`](research/PROTOCOL.md) records what was rerun.

### 6. Was a revised version worth building? No

After 2025 lost, [`research/perp_event_study.py`](research/perp_event_study.py) measured on the raw 2024 and 2025
perpetual files whether any breakout condition (range 30 / 60 / 240 min × pressure bucket × depth state × horizon
30 min … 4 h) moved more than the 10 bps round-trip cost in **both** years
([`research/perp-event-study-results.txt`](research/perp-event-study-results.txt)). No condition followed through by more than that in both years (cells with fewer than 20 events are not printed). One cell moved the other way in both: the 240-minute range, pressure < 0.1, deep book, 240-minute horizon: −18.6 bps (n = 69) in 2024 and −15.1 (n = 52) in 2025, but the medians disagree (+4.6 / −3.8).

| Breakout of the 60-minute range, strong pressure (> 0.3), deep book | 2024 | 2025 |
|---|---:|---:|
| Events | 44 | 67 |
| Signed return after 30 min | +6.3 bps | +3.4 bps |
| after 60 min | +6.9 bps | +10.4 bps |
| after 120 min | +6.7 bps | +9.8 bps |
| after 240 min | +9.7 bps | +4.5 bps |

On a deep book, strong book pressure does point the right way, in both years and at every horizon, but by less than a taker round
trip costs and within the noise of a few dozen events. A revised taker version would have been fitted to noise. A
maker version could halve the cost, but one-second snapshots without trades cannot say honestly when a resting order
fills or how badly it is picked off. So the strategy stays as submitted, and the 2026 holdout was spent on it
unchanged.

### Tests

`dotnet test examples/community/babyhex7-liquidity-gated-book-pressure/tests -c Release`: 25 tests. Book arithmetic
against hand-worked values (quantity within a slippage bound, sweeps, notional), the risk governor, decimal math, the
snapshot sampler, and end-to-end scenarios through `BacktestEngine` on scripted books: a gated entry split so no child
walks past its bound, refusals by the exit-liquidity check and by the depth gate (the depth-gate refusal has a control that does
trade; the two exit-liquidity refusals do not), the naive single order, a short sliced against the bids on a margin account, and the session-gap case.

## Limitations

- **The book is a 1-second snapshot, not a full replay.** Each snapshot replaces the simulated book, so liquidity
  taken by a child is back at the next second. The child limits (≤ 25 % of visible, one in flight) keep a run far
  from relying on that, but impact that lasts longer than a second is not modelled.
- **25 levels.** Size beyond the 25th level is invisible to the strategy and to the simulator. A market order larger
  than the visible book fills what is there and the rest is canceled
  ([`OrderMatchingEngine.cs`](../../../src/Bytex.Backtest/OrderMatchingEngine.cs), "the walk is over"). The naive
  control then sends the remainder at the next snapshot, so at the capacity sizes it is, if anything, flattered.
- **Taker only.** No resting orders, so no queue position and no maker rebates are assumed.
- **Funding is charged at the last traded price**, not a separate mark price. That is how the simulator values
  it, and the difference is a few basis points of a 0.01 % payment.
- **Twelve days a year.** One day a month is what is free. Each day is an independent session, so no overnight
  risk is tested. The sample is small: a reader should treat the out-of-sample figures as one draw, not a distribution.
- The per-trade net that the session governor counts is fills and fees only. Funding is in the engine's PnL
  but not in the governor's count.
- **A non-urgent exit (target, time stop) is not re-checked for the stop or the 23:30 flatten once it has started**
  (`LiquidityGatedBookPressure.cs`, `ManagePosition` returns while the phase is Exiting). If the book within 1 bp
  holds less than the minimum order quantity, that exit also waits. Neither happened in the shipped runs (the longest
  trade ends at 02:00:02), but the "flat by 23:30" rule is not guaranteed in that case.
- The 50 USDT minimum order value is not checked before a child is sent, and the session governor reads the engine
  clock, not the book time. The run figures quoted above (long/short split, fills, funding, months positive) are
  reproduced by [`research/run_stats.py`](research/run_stats.py) into `research/run-stats-results.txt`.

## Use of AI

Written with Claude (Anthropic) as a coding assistant. Every run here was executed locally by the author and the
numbers come from the engine's own `result.json` files.
