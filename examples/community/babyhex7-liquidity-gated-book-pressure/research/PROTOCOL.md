# Research protocol

Written before the perpetual in-sample grid was run (2026-12-22, ~03:55 UTC). The out-of-sample catalog
(the first day of every month of 2025) is not opened by anything until the parameters below are locked.

## Data split

| Set | Days | Used for |
|---|---|---|
| In-sample | 2024-01-01 … 2024-12-01 (12 days) | event study, grid, ablations, parameter choice |
| Out-of-sample | 2025-01-01 … 2025-12-01 (12 days) | one run of the locked parameters, its controls, nothing else |

Each day is a Tardis `book_snapshot_25` file sampled to one snapshot per second (about 86,400 per day). Days are
not contiguous, so every day starts a new session: the strategy needs a fresh warm-up and holds nothing overnight.

## What happened before this protocol

1. Event study on the spot in-sample days: breakouts confirmed by bid pressure only drift on when the book behind
   them is at least as deep as usual (+5.1 bps over 60 min, n = 392); on a thin book the drift is gone. That is
   why the depth gate exists. *(Those figures came from 11 days: the 2024-12 file was missing at the time. With
   all twelve, rerun for the README: +4.2 bps, n = 427, and the same conclusion; `event-study-results.txt`.)*
2. Spot grid (`insample-grid.json`, taker 0.10 %): gross edge about +15 bps per trade (pre-fix figure; the rerun after the timing fix gives a median of 10.1 bps, see the README), net negative everywhere
   because a spot round trip costs about 20 bps. That result is the reason for moving to the USDT-M perpetual
   (taker 0.05 %, 10 bps round trip) and making the strategy symmetric so it can also short.

## Amendment: a timing bug found in the first perpetual runs (2026-12-22, ~04:20 UTC)

The first two perpetual grid runs showed 3,112 of 3,139 signals refused by the risk governor and one session per
run instead of twelve. Cause: the engine publishes book snapshots on a timer, re-sending the cached book every second
also across the month-long gaps between test days. The strategy took its time from the clock, so it never saw a gap:
no new session, no fresh warm-up, a halted governor stayed halted for the rest of the run, and stale books filled the
one-minute history. It now takes its time from the book's own last update and skips unchanged books
(`tests/SessionGapTests.cs` fails without the fix).

Every backtest before the fix is void. That includes the spot grid that motivated the move to the perpetual, so the
spot grid was rerun with the fixed code (`reports-lgbp/insample`), and its table in the README is the rerun. The
perpetual grid was restarted from scratch. The event study (step 1 above) read the raw files directly and is not affected.

## Perpetual grid

`insample-perp-grid.json`: breakoutMinutes {15, 30, 60} x pressureThreshold {0.1, 0.2, 0.3} x targetR {1.5, 2.0, 3.0},
depthQualityRatio 0.5, shorts allowed, funding charged from Binance's settled rates. Plus ablations at the default
point (30 / 0.2 / 2.0): naive execution, depth gate off, pressure filter off, both off, long only.

## Selection rule (declared before the grid ran)

1. Only the 27 grid points are candidates; ablations are never chosen.
2. A candidate needs at least 30 closed trades in-sample.
3. Score = mean in-sample net PnL of the point and its grid neighbours (one step along any one axis, so 3 to 6
   neighbours). This prefers a plateau over a lucky peak.
4. Highest score wins; a tie goes to the point closest to the default (30 / 0.2 / 2.0).
5. The chosen point is run once on the out-of-sample days. Whatever it returns is the headline, good or bad.

## Out-of-sample controls (same locked parameters)

- naive execution (one market order, no slicing, no exit-liquidity check)
- depth gate off; pressure filter off
- capacity: 1,000,000 and 5,000,000 USDT starting equity, gated vs naive
- fee sensitivity: taker 0.075 % via `feeModel`
- determinism: the headline run twice, compared by SHA-256 of `result.json` without the wall-clock fields

## After the out-of-sample run: a second holdout (declared 2026-12-22, ~06:05 UTC)

The 2025 run lost (−4.58 %), and 2025 has now been seen, so it can no longer test anything. Any further work on the
signal treats 2024 and 2025 together as in-sample. A new holdout is declared here, before that work starts: the
first day of every month of **2026** (2026-01-01 … 2026-12-01, Binance USDT-M BTCUSDT book_snapshot_25, same
pipeline). It is downloaded but no backtest reads it until a revised version is locked with its own written rule.
It is then run once and reported as is, next to the 2025 result, whatever it shows.

## Decision on a revised version, and what the 2026 holdout is used for (2026-12-22, ~06:55 UTC)

Before writing any revised strategy, `perp_event_study.py` measured on the raw 2024 and 2025 perpetual files
whether any breakout condition (range 30 / 60 / 240 min x pressure bucket x depth state x horizon 30 min … 4 h)
moved more than the 10 bps round-trip cost in **both** years (`perp-event-study-results.txt`). None followed
through by more than that (cells with fewer than 20 events are not printed); one reversal cell (240 min range, pressure < 0.1,
deep, 240 min horizon) averaged −18.6 / −15.1 bps with disagreeing medians. On a deep book, strong
pressure (> 0.3) on the 60-minute range pointed the right way in both years at every horizon, but by 3 to 10 bps (table in the README), under the cost and inside
the noise of 44 to 67 events per cell. A revised taker version would have been fitted to noise, and a maker version
cannot be judged honestly on one-second snapshots without trades (no queue, no adverse selection). So there is no
revised version.

The 2026 holdout is therefore used for the **unchanged** version: `backtest.json` with its locked parameters, run
once on 2026, reported beside 2025. Eleven days, 2026-01-01 … 2026-11-01: Binance has not yet published the
December 2026 funding archive, and the funding data comes from published archives only.
