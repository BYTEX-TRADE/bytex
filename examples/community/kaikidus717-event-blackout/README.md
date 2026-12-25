# Event blackout on a Donchian breakout

`examples/community/kaikidus717-event-blackout/` — Community strategy track.

## The question

**Does refusing new entries around scheduled US macro events change what a breakout
strategy earns, or does it only change how often it trades?**

Pre-registered before any backtest was run. Nothing below was chosen after seeing a result.

## Why this idea is new in this repository

Searched the pull request set on 24 December 2026:

| Search | PRs |
|---|---|
| `FOMC` | **0** |
| `CPI` | **0** |
| `news` | **0** |
| `blackout` | 2 — both the `noEntryNear` tick-time fix (#784 closed, #792 open), neither a strategy |
| `macro` | 18 — all "macro trend filter", meaning a moving average, not macro events |

The engine also ships three nodes for exactly this — `risk.noEntryNear`,
`event.proximity`, `event.active` — and no community strategy uses them.

## Why the calendar is carried in the strategy, not in a JSON document

A JSON strategy cannot express this, and the engine's own documentation is wrong about
it. The check, on commit `0cc833d`:

- `src/Bytex.Documents/Annotations/Annotation.cs` defines the event record, and **nothing
  in `src/` ever constructs one** (`new Annotation(` has zero hits outside tests).
- `src/Bytex.Documents/Schema/StrategyDocument.cs` has no annotations array; its only
  annotation member is `modes.live.allowAiAnnotationConditions`.
- `Bytex.Backtest` and `Bytex.Data` contain **zero** references to `Annotation` /
  `CustomData`: the backtest never publishes one.
- `docs/concepts/archive-v2.md` lists six data kinds — `bars, quotes, trades,
  book_deltas, book_depth, funding` — none of which is an event stream, and the CLI has
  no import verb for one.
- `cond.time.window` takes a UTC time of day and weekdays; `flow.timer` takes a bar
  count. No node anywhere takes a list of dates.

So in a backtest `Services.Annotations` is empty, and a document using `risk.noEntryNear`
silently never blocks anything: arm A and arm B would be the same run.
`docs/concepts/documents.md:417` says annotations "replay in a backtest as they arrived
live" — that sentence describes the live runtime, not the backtest.

This is why the calendar is a committed `calendar.json` read by a C# strategy, which the
track allows ("or a C# strategy ... must build and load with your instructions").

## Rules

| Part | Rule |
|---|---|
| Market | `bx-market:v2/BINANCE/BTCUSDT`, spot, cash account |
| Timeframe | 1-hour candles, `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` |
| Entry | Long only, market, when a candle closes above the previous 48-bar high |
| Blackout | No **new** entry from 120 minutes before to 120 minutes after each event |
| Stop | Close below `entry - 2 x ATR(14)` |
| Exit | The stop, or a close below the previous 24-bar low |
| Sizing | 0.5 % of a fixed 100,000 USDT reference capital, divided by the 2 x ATR stop distance, capped at 25 % of that capital in notional |
| Daily limit | 2 % daily loss switch, set in the run configuration, not hand-rolled in the strategy |
| Cooldown | 4 candles after any exit |

The blackout blocks entries only. A position already open keeps its own stop and exit
rule: this is a pause on *starting* a trade, not a flatten.

## Design choices a reviewer will ask about

1. **No resting orders.** Every decision is taken on a closed candle and sent as a market
   order. The pull request queue carries a large number of unresolved reports about
   limit-order and stop-order fill simulation, so this submission does not depend on it.
2. **Fixed reference capital for sizing.** Sizing cannot drift with unrealised PnL, so
   both arms take the same size at the same signal, which is what makes the comparison
   about the blackout and nothing else.
3. **The daily loss switch is the engine's.** `--max-loss 2%` and `--loss-period
   1.00:00:00` on the run, rather than a second implementation inside the strategy.
4. **The window is 120 minutes either side.** A 1-hour candle bar is 60 minutes, so the
   window is four bars wide: two before the event and two after. Everything is computed
   from the calendar's own seconds, so the window does not depend on bar boundaries.

## The arms: A, B, two controls (C, C′) and a cost check (D)

| Arm | Configuration | What it answers |
|---|---|---|
| A | `backtest-off.json` (`blackoutEnabled: false`) | The baseline |
| B | `backtest-on.json` (`blackoutEnabled: true`) | The strategy |
| C | B with `random/calendar-uniform-<seed>.json`, seeds 1..5 | Whether the *timing* of the events matters, or any pause would do |
| C′ | B with `random/calendar-clock-<seed>.json`, seeds 1..5 | Same, but keeping the events' time of day and randomising only the date |
| D | `backtest-2x-off.json` / `backtest-2x-on.json` | Whether the result is a cost artefact |

Arm C is the one most submissions do not run. A blackout is a filter: it removes trades,
and removing trades changes a result whether or not the removed trades were special.

**C′ was added after the first C run**, and the reason is worth stating. The real calendar
blocked 13 of 267 entries; the five uniform random calendars blocked 1 or 2 each. Real
events cluster at fixed UTC hours (12:30/13:30 and 18:00/19:00), and breakouts are not
evenly spread over the day, so a uniformly random calendar is not a fair control. C′ keeps
every event's time of day and randomises only the date: it blocks the same *hours* on
other days, which is the question that matters — did the dates carry information, or was
it just those hours?

## Pre-registration: what was written before the runs

- The rules above were fixed before any backtest was run and were not tuned afterwards.
  The whole window, 2023-01 to 2026-11, is reported in one pass — there is no separate
  holdout, so treat every figure as in-sample.
- **The decision rule: if B and A differ by less than the spread across the control
  calendars, the answer is "no detectable effect; the blackout only reduces the trade
  count", and that is what this README says.**
- Net return, maximum drawdown, position count, win rate, fees and the trades the blackout
  removed are reported for every arm, whatever they show.

## Data

- **Prices:** Binance public monthly 1-hour BTCUSDT archives, 2023-01 to 2026-11.
  `fetch-klines.sh` downloads each month, checks it against the SHA-256 Binance publishes
  next to it, and refuses a mismatch. The verified digests are written to
  `data/binance-1h/checksums.sha256`.
- **Fed decisions:** federalreserve.gov, `monetarypolicy/fomccalendars.htm`.
- **CPI releases:** bls.gov, `schedule/news_release/cpi.htm`.
- Every release time is recorded in UTC. **The daylight-saving trap:** a 14:00 ET
  statement is 19:00 UTC in winter and 18:00 UTC in summer; an 08:30 ET release is
  13:30 UTC in winter and 12:30 UTC in summer. Each row carries `epochSeconds`;
  `build_calendar.py` re-derives the UTC string from it and checks the round trip.
- Two dates were rescheduled and the calendar takes the later, final date: the
  January-2026 CPI moved from 11 February to 13 February 2026 (every BLS schedule
  snapshot from March 2026 onward shows the 13th). The 22 August 2025 Fed item on the
  FOMC page is a notation vote on the Statement on Longer-Run Goals, not a rate decision,
  and is excluded — `build_calendar.py` keeps only meetings that carry a Statement PDF.
- October 2025 has no CPI release: the BLS archive records it as not published because of
  the lapse in federal government appropriations.
- Binance's 1-hour monthly CSV has no header, and the 2025 and later archives use
  microsecond timestamps; the import is per year for that reason.

## Reproduce

From the repository root, with .NET SDK 10:

```sh
# 1. data  (PowerShell twin: fetch-klines.ps1)
bash examples/community/kaikidus717-event-blackout/fetch-klines.sh

# 2. the strategy plugin
dotnet build examples/community/kaikidus717-event-blackout/EventBlackout.csproj -c Release -o ./plugins

# 3. arms A and B
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/kaikidus717-event-blackout/backtest-off.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/kaikidus717-event-blackout/backtest-on.json  --output ./reports

# 4. arms C and C-prime: ten control calendars, same count and window
python examples/community/kaikidus717-event-blackout/make-random-blackouts.py \
  examples/community/kaikidus717-event-blackout/calendar.json \
  --start 2023-01-01T00:00:00Z --end 2026-11-30T23:00:00Z \
  --seeds 1,2,3,4,5 --mode uniform --outdir examples/community/kaikidus717-event-blackout/random
python examples/community/kaikidus717-event-blackout/make-random-blackouts.py \
  examples/community/kaikidus717-event-blackout/calendar.json \
  --start 2023-01-01T00:00:00Z --end 2026-11-30T23:00:00Z \
  --seeds 1,2,3,4,5 --mode clock --outdir examples/community/kaikidus717-event-blackout/random
# each call also writes backtest-c-<mode>-seed<k>.json beside the script, already
# pointing at the calendar just generated; run each of those ten configs:
for f in examples/community/kaikidus717-event-blackout/backtest-c-*.json; do
  dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config "$f" --output ./reports
done

# 5. arm D: doubled cost
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/kaikidus717-event-blackout/backtest-2x-off.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest \
  --config examples/community/kaikidus717-event-blackout/backtest-2x-on.json  --output ./reports
```

Each run writes `reports/<run-id>/result.json`. The submitted `result-*.json` files are
copied from those runs unchanged.

Engine commit `0cc833d`, .NET SDK 10.0.405, Windows x64.

## Results

All figures are the engine's own, from the runs above; `result-*.json` holds each one.

| Arm | Net return | Max drawdown | Positions | Win rate | Fees |
|---|---:|---:|---:|---:|---:|
| A baseline | **−8.01 %** | 22.29 % | 267 | 23.2 % | 13,233 USDT |
| B blackout | **−5.74 %** | 21.61 % | 262 | 23.7 % | 13,002 USDT |
| C uniform, seeds 1–5 | −7.45 % … −8.71 % (mean −8.16 %) | 21.82–22.82 % | 265–267 | 22.8–23.4 % | 13,134–13,234 |
| C′ clock, seeds 1–5 | −6.66 % … −9.71 % (mean −7.71 %) | 21.38–23.69 % | 263–267 | 22.5–23.6 % | 13,039–13,233 |
| D 2× cost, off | −21.24 % | 31.54 % | 267 | 21.7 % | 26,466 USDT |
| D 2× cost, on | −18.74 % | 30.43 % | 262 | 21.8 % | 26,003 USDT |

Arm A rerun from a clean report directory reproduces `−8,007.8474463 USDT` to the last digit.

### The trades the blackout removed

B opens 5 fewer positions than A. Matching entries by open time, 13 entries exist in A and
never in B (blocking an entry shifts the next signal, so the count of blocked signals is
13, not 5):

| Opened (UTC) | Price | PnL USDT |
|---|---:|---:|
| 2023-02-01 19:00 | 23,440.38 | −56.57 |
| 2023-02-14 14:00 | 22,253.70 | +1,888.46 |
| 2023-05-10 12:00 | 28,179.60 | −973.42 |
| 2023-07-26 20:00 | 29,634.04 | −318.66 |
| 2023-11-01 20:00 | 35,442.04 | −651.77 |
| 2023-12-13 19:00 | 42,810.00 | −470.23 |
| 2024-01-11 14:00 | 48,770.35 | −872.02 |
| 2024-05-15 12:00 | 63,979.24 | +973.17 |
| 2025-01-29 20:00 | 104,488.30 | −498.88 |
| 2025-03-12 12:00 | 84,304.42 | −791.00 |
| 2025-03-19 18:00 | 85,741.13 | −637.16 |
| 2026-01-13 15:00 | 93,450.00 | +214.51 |
| 2026-02-13 15:00 | 69,000.96 | −104.71 |

Three winners, ten losers, **−2,298.26 USDT together**. B − A on total PnL is +2,266.24 USDT.

### What the answer is

**No detectable effect.** The blackout blocked 13 of 267 entries, those 13 lost 2,298 USDT
between them, and arm B finished 2.27 points better than arm A — better, in fact, than
all ten control calendars. But the clock control alone spans 3.05 points (−6.66 % to
−9.71 %) by moving the same hours to other dates, and that spread is wider than the
2.27-point difference the blackout produced. The pre-registered rule at the top of this
README says a difference smaller than the control spread is not an effect, so that is the
finding: on this data, the difference between arm A and arm B cannot be told apart from
where the pause happens to fall.

Two things are worth keeping from the run:

- **The hour did more than the event.** C′ kept the events' clock time and randomised only
  the dates, and moved the result across 3.05 points. The dates of the releases carried less
  information than the time of day the breakout met them at.
- **Fees, not the blackout, decide this strategy.** Before fees, arm A made +5,225 USDT;
  commissions of 13,233 USDT turned that into −8.01 %. Doubling the fee rate took A to
  −21.24 % and B to −18.74 %: the blackout shifts the loss, it does not change its sign.

## Limits, stated up front

- One instrument, one timeframe, one venue. The result is about BTC/USDT on 1-hour bars.
- 77 events fall inside the window, 13 of which meet a breakout: far too few to estimate an
  effect, which is exactly what the controls said.
- The strategy trades the close and fills at the next market order, so a blackout window is
  four whole bars wide, not a to-the-minute pause.
- The engine cannot carry an event calendar in a document yet; see the section above.


## Files

| File | What it is |
|---|---|
| `EventBlackoutStrategy.cs`, `Plugin.cs`, `EventBlackout.csproj` | The strategy, its plugin entry point and project |
| `calendar.json` | 79 events (32 FOMC decisions, 47 CPI releases), 2023-01 to 2026-12, with sources and the DST rule; 77 fall inside the backtest window |
| `build_calendar.py` | Builds `calendar.json` from the two saved source pages (not shipped) and re-verifies every row |
| `backtest-off.json` / `backtest-on.json` | Arms A and B, identical but for `blackoutEnabled` |
| `backtest-2x-off.json` / `backtest-2x-on.json` | Arm D, `fees.mode: custom` at 0.20 % / 0.20 % |
| `make-random-blackouts.py` | Builds both control calendars *and* a runnable `backtest-c-*.json` per seed, deterministically |
| `fetch-klines.sh`, `fetch-klines.ps1` | Download, checksum-verify and import the price data |
| `checksums.sha256` | The 47 verified archive digests |
| `result.json` | Engine output of arm B, the submitted configuration |
| `results-controls.csv` | Key figures for all 14 runs |

`result.json` is the engine's own file, copied unnamed from `reports/<run-id>/result.json`
(about 4 MB). Arm A and the ten control runs are not shipped in full: A reruns from
`backtest-off.json`, the controls rebuild from their seeds, and
`results-controls.csv` holds every arm's figures for comparison.

