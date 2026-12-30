# Audit — Depeg strategy

Independent audit 2026-12-30, local only. Nothing submitted, forked, starred
or posted. Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`,
.NET SDK 10.0.405. Verdict: **pack meets the local submission requirements
after the fixes below; fork, Discord and DoraHacks steps are still pending
owner action and are not done.**

## Checklist

| Requirement | Status | Evidence |
| --- | --- | --- |
| One directory `examples/community/<handle>-<name>/` | Pass | `Agozie180-depeg-strategy/` is the only change in `git status` |
| `strategy.json` v2, name exactly "Depeg strategy" | Pass | `schemaVersion 2.0`, `name` checked in file |
| Timeframes 1m/15m/1h/24h/7d/1M actually wired | Pass | Six `candleSeriesDefinitions` (minute 1/15, hour 1, day 1, week 1, month 1), each with `data.bars` node and edges into compare nodes |
| Thresholds/sizing/re-entry match README | Pass | 0.995/0.990 tiers (tick + bar), `tierQuantity` parameter default 5,000, re-entry after 24h cooldown + 0.999 held 60 bars + 15m/1h 0.999 + 1d/1w/1M 0.998, buy 99% of balance — all read from `strategy.json` |
| `documents validate` passing | Pass with warning | Re-run in audit: valid, 2 warnings (`NO_EXIT`, tick evaluation), explained in README |
| `backtest.json` runnable, paths relative to repo root | Pass | README commands run copy-paste from repo root in audit: fetch, validate, backtest all succeeded |
| `result.json` is engine output, rerun same numbers | Pass | Two clean backtest runs in audit; both identical to submitted `result.json` except `runStarted`/`runFinished`/`elapsedSeconds` |
| README idea/market/timeframe/entry/exit/sizing/risk | Pass | README sections checked against strategy file |
| Exact reproduce commands | Pass | `fetch-data.sh` syntax-checked and run end to end: 12/12 Binance `.CHECKSUM` OK, 95,232 bars imported, catalog check clean |
| Engine commit, data source/period/acquisition/checksums | Pass after fix | Commit, Binance archive Oct–Nov 2026, fetch script, 12 SHA-256 in README; evidence hashes fixed (below) |
| Checkable figures fills/final/drawdown, currency/units | Pass after fix | 3 orders, 11 fills, ending 9,810.31 USD1 + 89.23630686 USDT, fees 19.71205164 USDT traced to `result.json` fills/accounts; max drawdown added with per-currency caveat |
| Original, no copy with changed numbers | Pass (search-limited) | Duplicate search recorded in `verification.md`: no depeg-exit guard found; lexical GitHub search, not exhaustive |
| CONTRIBUTING: original work, Apache 2.0, determinism | Pass locally | AI assistance disclosed in README; backtest twice identical. Owner confirms licensing/originality on submission |
| CONTRIBUTING: tests | N/A with reason | No engine code changed; evidence is validate + reproducible backtest. PR description should say so |
| One change per PR | Pending | Pack is one directory; PR not opened |
| Fork repo | **Pending owner action** | Not done |
| Join Discord (required for reward) | **Pending owner action** | Not done |
| DoraHacks submission (GitHub + Discord usernames, PR link) | **Pending owner action** | Not done; deadline 7 Jan 2027 00:59 UTC+1 |

## Claim audit

Traced to source: fill times/prices/fees, ending balances, total fees,
sell proceeds 9,900.59 USDT, valued end 9,899.45 USDT, hold trough
9,400/9,403.50, hold-to-recovery 9,999.90, cost vs holding about 100 USDT,
October minimum close and zero trades, 160 records / 20 windows / 9 coins,
aggregate timeframe and threshold sums, false exits 2/9 normal windows,
UST saving +7,449.29, USDe gap to 0.9700, simulation cross-check difference
8.00 USDT (0.08%). Simulation records are labelled simulation in README,
summary, records.csv `method` column and `simulate.py` header; excluded
coins and reasons are stated; no profit, capital or only-fee guarantee
anywhere in the pack.

## Fixes made in audit

1. **Median was wrong.** README and `evidence/summary.md` claimed median
   guard−hold −136.97 USDT; the five clean values (+7,449.29, +35.08,
   −94.31, −136.97, −310.37) give median **−94.31**. Both corrected.
2. **`evidence/checksums.txt` contained only filenames, no hashes.**
   Populated with the real SHA-256 of the 20 archives; all 22 local
   `.CHECKSUM` files (20 used + 2 FRAX inspection) verified OK.
3. **Maximum drawdown figure missing** from README results. Added engine
   per-currency figures (597.56595594 USDT, 0 USD1) with the caveat that
   USDT equity starts at 0, so it is not a portfolio drawdown percentage.
4. Removed audit-generated `catalog/`, `depeg-data/`, `depeg-csv/` and
   `reports/` from the repo root so the only change is the entry directory.

## Remaining risks / not verified

- Real depeg fills: slippage, spread, thin books, venue outages and
  withdrawal halts are not modelled; simulated bar-path fills only.
- Fee 0.1% and instrument definition are stated assumptions (venue fetch
  geo-blocked HTTP 451); tick/size precision not verified against Binance.
- One engine backtest event (USD1); breadth evidence is labelled
  simulation with simplified re-entry, not engine output.
- Converting into USDT swaps peg risk; USDT's own depeg risk is stated,
  not measured.
- `tierQuantity` must be set to half the holding and reset after each re-entry; dynamic percent-of-holding sizing tested and not supported for a held starting balance (0 orders).
- `result.json` is 7.6 MB (equity curves). Acceptable as engine output,
  but large for a PR.

## Limitation-fix addendum (2026-12-30)

Owner asked to focus on limitations, fix properly, stop overstating.
Changes: tick evaluation, 24h re-entry cooldown, `tierQuantity`
parameter, slippage/fee/confirmation sensitivity evidence
(`evidence/sensitivity.csv`), detailed limitations table in README
section 7 (fixed / partially / cannot-fix per limitation), overstated
language softened (no absolute capital-protection claim). Confirmation
bars and limit-order floor were tested/considered and rejected with
numbers/reasons recorded. Multi-venue confirmation and split-quote exit
checked against node catalog: not expressible (`act.order` has no
instrument parameter), documented as cannot-fix. Final validate valid
with 2 warnings; backtest twice identical figures (see
`verification.md`). Nothing pushed or submitted in this pass; awaiting
owner approval.
