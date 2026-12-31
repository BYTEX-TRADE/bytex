# Depeg strategy

<p align="center">
  <img src="assets/logo.png" alt="Depeg strategy logo" width="160">
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-Apache--2.0-blue.svg" alt="License Apache-2.0"></a>
  <img src="https://img.shields.io/badge/BYTEX-Community%20strategy-purple" alt="BYTEX Community strategy">
  <img src="https://img.shields.io/badge/Strategy-JSON%20document%20v2-teal" alt="Strategy JSON document v2">
  <img src="https://img.shields.io/badge/Validate-passing-brightgreen" alt="documents validate passing">
  <img src="https://img.shields.io/badge/Timeframes-1m%20%7C%2015m%20%7C%201h%20%7C%2024h%20%7C%207d%20%7C%201M-blue" alt="Timeframes">
  <img src="https://img.shields.io/badge/Evidence-160%20records%20%7C%209%20stablecoins-orange" alt="Evidence 160 records 9 stablecoins">
  <img src="https://img.shields.io/badge/Backtest-reproducible-brightgreen" alt="Backtest reproducible">
  <img src="https://img.shields.io/badge/Market-USD1%2FUSDT%20Binance-yellow" alt="Market USD1 USDT Binance">
</p>

**A stablecoin depeg guard for the BYTEX trading engine.**
**BYTEX Community strategy track entry by Agozie180.**

> Stablecoins are where people park capital they cannot afford to lose:
> salary, trading capital, business money, prize money. They trust the $1
> peg and stop watching the chart. Depeg strategy watches it for them,
> every minute, across six timeframes, and exits in tiers when the
> market price breaks away from $1. In some measured events that reduced
> loss; in others it cost money versus holding. It is not a profit
> strategy and it does not guarantee protection. This README measures
> both outcomes and states the limits plainly.

| | |
| --- | --- |
| **Strategy name** | Depeg strategy |
| **Type** | BYTEX strategy document (JSON, schema v2), no C# required |
| **Market in backtest** | USD1/USDT spot, Binance |
| **Starting balance** | 10,000 USD1, 0 USDT (a holder, not a trader opening a position) |
| **Timeframes** | 1m, 15m, 1h, 24h (1d), 7d (1w), 1M (1mo) |
| **Exit tiers** | Sell half below $0.995, sell the rest below $0.990 |
| **Re-entry** | Only after peg recovery holds across all timeframes |
| **Evidence** | 1 BYTEX engine backtest + 160 measured records, 9 stablecoins |
| **Headline result** | UST collapse: saved 7,449 USDT of 10,000. Recovering depegs: median cost 92.45 USDT per 10,000 vs holding |


## Submission summary (short version)

- **Idea:** a stablecoin depeg guard for a holder. Exit early in tiers
  when the market price breaks away from the $1 peg, re-enter only
  after peg recovery holds. Loss-reduction, not profit, and not a
  guarantee of exit at par.
- **Market:** USD1/USDT spot on Binance in the backtest; starting
  balance 10,000 USD1, 0 USDT.
- **Timeframes:** 1m fast exit trigger, 15m and 1h confirmation/backup,
  24h (1d), 7d (1w) and 1M (1mo) peg-regime context.
- **Risk rules:** sell half below $0.995, sell the rest below $0.990,
  one instrument, no leverage, no shorting, market orders only,
  24h re-entry cooldown, re-entry only after multi-timeframe peg
  recovery. Tier size is the `tierQuantity` parameter.
- **Backtest:** `backtest.json` plus `result.json` (engine output).
  Rerunning the config in section 5 reproduces the same figures:
  3 orders, ending 9,810.31 USD1 + 89.23630686 USDT, fees
  19.71205164 USDT.
- **Validation:** `bytex documents validate` passes for
  `strategy.json` (valid, 2 explained warnings: tick evaluation cost
  and `NO_EXIT`, because exit is tiered sells in phases).
- **Originality:** original strategy, not a copy of an existing
  example with changed numbers. Existing examples are EMA-cross,
  breakout-retest and support-bounce; this is a peg-deviation guard
  with tiered exit and recovery re-entry.
---

## 1. The problem

A dollar stablecoin is supposed to trade at $1. In practice, repeatedly,
it does not:

- **USD1** (Trump-family World Liberty Financial) fell to **$0.94 on
  Binance on 28 Nov 2026**, on a weekend, and recovered the same day.
  Only eligible BitGo customers could redeem directly at $1; everyone
  else faced the market price.
- **USDC** fell to about **$0.87 in March 2023** during the Silicon
  Valley Bank failure.
- **FDUSD** fell to about **$0.87 in April 2025**. **USDe** printed about
  **$0.65 on Binance in October 2025**. **TUSD** fell to about **$0.97 in
  January 2024**.
- **UST** collapsed in May 2022 and never recovered. Holders who waited
  lost almost everything.

Three facts make this a community problem, not a trader problem:

1. **Holders are not watching.** The whole point of a stablecoin is that
   you do not have to watch it. Depegs happen at night, on weekends,
   during bank failures and liquidation cascades.
2. **Humans are slow, depegs are fast.** USD1 went from $1 to $0.94 in
   about an hour. By the time a holder sees a headline, the exit price
   is already gone.
3. **Redemption at $1 is not available to everyone.** For USD1, direct
   redemption was limited to eligible issuer customers. Retail holders
   only have the market. A market exit rule is one option they can actually use,
   with the limits in section 7.

## 2. The solution

Depeg strategy is a guard that sits on a stablecoin holding and converts
it to a more liquid stablecoin (USDT in the backtest) early, in tiers,
when the peg breaks — then buys back only after the peg has demonstrably
recovered.

It does **not** try to profit from a depeg. It does **not** guarantee
exit at par. In the measured sample it cost money in most recovering depegs and
reduced loss in the one collapse. Whether that trade-off is worth it
depends on the holder; the numbers below are the basis for deciding.

Deviation is measured against the $1 peg:

```
depeg_bps = (1 - price) x 10,000
$0.995 = 50 bps below peg      $0.990 = 100 bps below peg
```

Bar comparisons use candle closes. In live/paper running the document
also evaluates on quote/trade ticks (`evaluation: either`, `data.price`),
so a tick below a tier can trigger before the 1m candle closes. That
tick path is **not** proven by the bar-data backtest, and a single bad
tick print can cause a false exit. See Limitations.

### How it works

```
                 HOLDING 10,000 stablecoin
                          |
        tick or 1m close < $0.995 ? ---- no ----> keep holding, keep watching
                          | yes
                 SELL HALF (5,000)  ->  REDUCED
                          |
        close < $0.990 ? ------- no ----> keep watching
                          | yes
                 SELL THE REST      ->  EXITED (holding USDT)
                          |
        24h cooldown passed + peg recovered on 1m (60 bars >= $0.999)
        + 15m/1h >= $0.999 + 1d/1w/1M >= $0.998 ?
                          | yes
                 BUY BACK with 99% of USDT  ->  HOLDING
```

Exit is fast and tiered. Re-entry is deliberately slow. That asymmetry
is the strategy: getting out early matters more than getting back in
early, and re-entering into a still-broken peg is how holders lose twice.

### Multi-timeframe design

Normal exchange timeframes, each with a defined job. The fastest
timeframe is the trigger; slower timeframes never delay an exit.

| Timeframe | Role | Rule |
| --- | --- | --- |
| **tick** | Live intrabar trigger | Tick price < $0.995 / < $0.990 fires the same tiers before the 1m close. Live/paper only; not in bar backtest data. |
| **1m** | Fast exit trigger | Close < $0.995 sells half. Close < $0.990 sells the rest. |
| **15m** | Confirmation / backup | Same $0.995 / $0.990 tiers if the 1m feed gaps. |
| **1h** | Confirmation / backup | Same $0.995 / $0.990 tiers. |
| **24h (1d)** | Peg-regime context | Daily close < $0.995: regime broken, exit the rest. Daily close >= $0.998 required to re-enter. |
| **7d (1w)** | Peg-regime context | Weekly close < $0.995 exits the rest. Weekly close >= $0.998 required to re-enter. |
| **1M (1mo)** | Peg-regime context | Monthly close < $0.995 exits the rest. Monthly close >= $0.998 required to re-enter. |

Phases: `holding -> reduced -> exited -> holding`. If price gaps
straight through both tiers in one bar, both sell orders fire and the
full holding exits at the gapped price — the tiers help when price
travels through them, they cannot invent a price that never traded.

**Re-entry (all must hold):** at least 1,440 primary (1m) bars — 24h —
have passed since the full exit filled, 1m close >= $0.999 for 60
consecutive bars, 15m close >= $0.999, 1h close >= $0.999, and the
latest 1d, 1w and 1M closes all >= $0.998. Then buy back with 99% of
free USDT. The cooldown is whipsaw mitigation, not proof against a
second depeg.

**Sizing and risk:** tier quantity is the document parameter
`tierQuantity` (default 5,000, half of the 10,000 backtest holding).
Set it to half the amount actually held before running, and reset it
after every re-entry, because the bought-back amount differs from the
original holding. Dynamic percent-of-holding sizing was tested and is
**not supported for a held starting balance** in this document format:
`act.scaleOut`/`act.close` produced 0 orders and `data.position`
quantity was 0, because a starting balance is not an open position;
`percentOfBalance` sizes from free quote balance, which starts at 0.
A 2,500-balance run with `tierQuantity` 1,250 was verified in the
engine (3 orders, ending 2,452.57 USD1 + 22.30135237 USDT). One
instrument, no leverage, no shorting, market orders only. The validator
reports two warnings: `NO_EXIT` (exit is tiered sells in phases, not a
`risk.exit` node on an opened position) and tick evaluation cost/data
requirement. Both are expected and explained here rather than hidden.

## 3. Why the community would use this

1. **It is aimed at parked capital, not trading capital.** Salary, savings,
   business float, hackathon prizes — money held in stablecoins
   precisely because it must not move.
2. **It is awake when the holder is not.** 1-minute monitoring, tiered
   exit, no headline needed.
3. **The cost is measured, not marketed.** Across five clean depeg
   events, the median cost versus holding was 92.45 USDT per 10,000.
   In the one collapse, it saved 7,449 USDT. A user can decide with
   real numbers whether the cost is worth it.
4. **Rules are simple and checkable.** Two price tiers, one re-entry
   rule, no prediction, no signal seller, no black box. Anyone can
   rerun the backtest and the 160-record evidence pack.
5. **It uses BYTEX as intended.** One JSON document, backtest and sandbox/live document, portable in principle across
   venues BYTEX supports (only Binance USD1/USDT was tested here).
   Retargeting to another pair is an instrument edit plus resetting
   `tierQuantity`; it was not tested for other pairs in the engine.

Who should **not** use it: holders who can redeem directly with the
issuer at $1, and holders who fully trust their stablecoin and would
rather carry collapse risk than pay the measured cost in recovering
depegs. Both are legitimate choices; the evidence below lets each
holder make it with open eyes.

## 4. Evidence

### 4.1 BYTEX engine backtest (the submitted result)

Real Binance archive data, USD1/USDT spot, October–November 2026,
all six timeframes. October is the normal period; November contains
the 28 Nov depeg to $0.94.

- **October (normal): zero trades.** Minimum 1m close 0.99889, never
  below the $0.995 tier. False-exit cost in this window: zero.
- **28 Nov 2026:** sold 5,000 USD1 at **0.99488** (06:30:59 UTC, 1m
  close broke 50 bps), sold 5,000 at **0.98722** (06:41:59 UTC, 100 bps
  tier), bought back 9,810.31 USD1 at 0.99910–0.99915 after peg
  recovery and the 24h cooldown (29 Nov, from 10:49:59 UTC).
- **Ending balances:** 9,810.31 USD1 + 89.23630686 USDT. Total fees
  19.71205164 USDT. Valued at the final close (0.99999): **9,899.45
  USDT** against 10,000 at par. 3 orders, 11 fills, 95,232 bars.
- **Honest comparison:** holding marked **9,400 USDT** at the $0.94
  trough; the guard had already received 9,900.59 USDT after sell
  fees. But USD1 recovered, so holding to the end was worth 9,999.90
  USDT and the guard **cost about 100 USDT** versus waiting in this V-shaped depeg.

Engine per-currency maximum drawdown: 597.56595594 USDT and 0 USD1
(USDT equity starts at 0, so this is not a portfolio drawdown
percentage). Backtest run twice from clean output: identical figures
(only timing fields differ). `result.json` is the engine's own output.

### 4.2 Expanded evidence: 160 records, 9 stablecoins

One event proves a mechanism, not a strategy. `evidence/` therefore
contains **160 measured records**: 9 stablecoins with real Binance
archive data (USD1, USDC, TUSD, FDUSD, UST, USDe, BUSD, USDP, RLUSD),
20 event and normal windows, timeframes 1m/15m/1h/1d, and five
threshold variants. Simulation records are labelled as simulation,
cross-checked against the engine result above (simulation 9,907.45 vs
engine valued 9,899.45 USDT, 8.00 USDT / 0.08% difference, explained
by close fills vs engine bar-path fills and re-entry timing). Full method, sources, checksums and the
complete table: `evidence/summary.md`, `evidence/records.csv`,
`evidence/simulate.py`, `evidence/checksums.txt`.

Guard vs holding, base tiers $0.995/$0.990, 1m, 10,000 start:

| Event | Low | Guard end | Hold end | Guard − hold |
| --- | ---: | ---: | ---: | ---: |
| UST collapse, May 2022 | 0.225 | 9,907.08 | 2,457.79 | **+7,449.29** |
| TUSD, Jan 2024 | 0.9551 | 9,914.08 | 9,879.00 | +35.08 |
| USD1, Nov 2026 | 0.94 | 9,907.45 | 9,999.90 | −92.45 |
| FDUSD, Apr 2025 | 0.8726 | 9,847.03 | 9,984.00 | −136.97 |
| USDe, Oct 2025 | 0.65 | 9,681.67 | 9,993.00 | −311.33 |

- Median across the five clean events: **−92.45 USDT**.
- False exits: **2 of 9** normal windows (costs 14.97 and 58.95 USDT).
- Gap risk is real: USDe's first 1m close below $0.995 was **$0.9700**.
  Both tiers filled there. Early exit reduces loss; it does not erase it.
- Threshold sweep (0.998/0.995 down to 0.990/0.980): no variant
  dominates. Tighter tiers pay more fees and false-exit more; looser
  tiers exit later. The submitted **0.995/0.990** tiers stand on
  evidence, not preference.
- Coins with real depegs but no Binance archive pair for their event
  months (DAI, MIM, LUSD, USR, USDR, hyUSD and others) are listed as
  excluded with reasons in `evidence/summary.md`. Nothing was simulated
  from invented prices. USDT cannot be measured against itself; that
  limitation is stated, not hidden.

## 5. Reproduce it

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Data: Binance
public archive (`data.binance.vision`), USD1USDT spot klines 2026-10
and 2026-11 at 1m, 15m, 1h, 1d, 1w, 1mo. Bar timestamps are Binance
close times, so a bar is only seen once closed. Fees 0.1% maker/taker
(stated assumption in `usd1usdt-instrument.json`; venue instrument
fetch was geo-blocked, HTTP 451, so the instrument is supplied here).
Fills are the engine's simulated bar-path fills; no extra slippage
model. No seed: deterministic. Raw data is not redistributed;
`fetch-data.sh` downloads it and verifies Binance `.CHECKSUM` files
(12/12 SHA-256 verified for the submitted run; hashes in
`evidence/checksums.txt`).

From the BYTEX repository root, with the .NET 10 SDK:

```sh
sh examples/community/Agozie180-depeg-strategy/fetch-data.sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Agozie180-depeg-strategy/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Agozie180-depeg-strategy/backtest.json \
  --output ./reports
```

Expected: validation passes with two explained warnings (`NO_EXIT`, tick evaluation);
backtest ends at 9,810.31 USD1 + 89.23630686 USDT, fees
19.71205164 USDT, matching `result.json`. Run it twice: figures are
identical.

## 6. Files in this entry

| File | What it is |
| --- | --- |
| `strategy.json` | The strategy document (JSON v2, name "Depeg strategy") |
| `backtest.json` | Runnable engine backtest configuration |
| `result.json` | Engine output from that configuration |
| `fetch-data.sh` | Downloads Binance archive data, verifies checksums, builds catalog |
| `usd1usdt-instrument.json` | Instrument definition (fee assumption stated) |
| `evidence/summary.md` | 160-record method, findings, exclusions, sources |
| `evidence/records.csv` | All 160 measured records |
| `evidence/sensitivity.csv` | Slippage, fee and confirmation sensitivity (13 rows) |
| `evidence/simulate.py` | Reproduction script for the evidence records |
| `evidence/checksums.txt` | SHA-256 for every archive used |
| `verification.md` | Verification log: every check run and its outcome |
| `AUDIT.md` | Independent audit against track requirements, fixes made |

## 7. Limitations — what was fixed, what was not

This section is deliberately detailed. "Fixed" means changed in the
document and retested. "Partially" means mitigated or measured, not
solved. "Cannot fix" means the document format or the market does not
allow it, and claiming otherwise would be overstating.

| Limitation | Status | What was done | What remains / measured impact |
| --- | --- | --- | --- |
| Price gaps through both tiers (USDe first 1m close below $0.995 was $0.9700) | Partially | Tick evaluation (`either` + `data.price`) added so live/paper running can fire intrabar, before the 1m close. Limit-order floor was rejected: a limit sell at e.g. $0.98 in a gap to $0.94 simply does not fill and leaves the holder in. | A true gap still fills at the gapped price; no rule invents a price that never traded. Tick path is not proven by the bar-data backtest (identical figures with and without it, because the catalog has bars only), needs tick data live, and one bad tick print can false-exit. |
| Real slippage, spread, thin book, venue outage not modelled | Partially (measured) | Sensitivity in `evidence/sensitivity.csv`: adverse exit slippage 10/25/50/100 bps across 20 windows. | At 50 bps slippage the 20-window sum falls from +5,637.54 to +5,222.89 USDT and the excl.-UST sum from −1,811.76 to −2,176.86. Outages and withdrawal halts cannot be modelled from klines at all; if the venue is down, the strategy cannot exit there. |
| Single venue price | Cannot fix in this entry | Checked document support: orders act on the primary instrument only (`act.order` has no instrument parameter). A second instrument can be watched, but confirming on it delays exit and OR-ing it adds false exits. | Venue-specific dislocation can false-exit, or a depeg elsewhere can be missed. Future design: watch a second venue/pair, exit immediately on tier 2 anywhere, require second-venue agreement only for tier 1 — that design is **not** implemented or tested here. |
| Converting into USDT swaps peg risk | Cannot fix in this pair | Checked: a split exit into a second quote (e.g. USDC) is not expressible, because orders act on the primary instrument only. | If USDT depegs at the same time, proceeds lose value too. USDT's own deviations are the risk converted into. Mitigation is outside this document: redeem to fiat or split manually. |
| Fixed 5,000 tiers assume 10,000 holding | Partially | `tierQuantity` parameter added (default 5,000). Dynamic sizing tested in engine: `act.scaleOut`/`act.close` gave 0 orders, `data.position` quantity 0, `percentOfBalance` sizes from free quote (starts 0) — none work for a held starting balance. 2,500-balance run with `tierQuantity` 1,250 verified. | Operator must set `tierQuantity` to half the holding before running and reset it after each re-entry (bought-back amount differs). The document does not do this automatically; forgetting means under- or over-selling. |
| False exits (2 of 9 normal windows) | Measured, not adopted | Tier-1 confirmation tested in simulation: 2 bars → 1/9 false, 3 bars → 0/9 false. | Confirmation delays real exits: USD1 cost worsens −92.45 → −117.43 at 3 bars, FDUSD −136.97 → −209.28; excl.-UST sum worsens −1,811.76 → −1,833.26. Not adopted, because fast exit is the point. False exits remain a real cost (14.97 and 58.95 USDT in the two windows). |
| Fee/instrument assumption (venue fetch geo-blocked, HTTP 451) | Partially (measured) | Fee sensitivity: 0.05% / 0.1% / 0.2% in `evidence/sensitivity.csv`. | 20-window sum +5,702.95 / +5,637.54 / +5,506.78 USDT. Actual venue fees, minimums and tick size for a live account were not verified. |
| Simulation is not the engine | Labelled and quantified | 160 records are simulation (close fills, no higher-timeframe regime, no tick path); 1 record is the engine backtest. Cross-check on USD1: simulation 9,907.45 vs engine valued 9,899.45 USDT. | 8.00 USDT (0.08%) difference on that event. Simulation direction is usable; last digits are not engine truth. |
| Weekly/monthly regime data is stale by construction | Fixed for exit, cost measured for re-entry | Wiring verified: 1d/1w/1M conditions feed only the tier-2 OR and the re-entry AND. They can add an exit, never block one. | Re-entry can wait on a stale monthly close. Re-entry hold sensitivity: 15/60/240/1,440 minutes gave 20-window sums +5,633.58 / +5,637.54 / +5,629.80 / +5,616.27 (pre-cooldown simulation). Slow re-entry is a cost in recovering depegs. |
| Re-entry into a broken peg / whipsaw | Partially | 24h cooldown after full exit added (`cond.time.afterBars`, 1,440 primary bars), on top of the 60-bar $0.999 hold and multi-timeframe recovery. | In simulation the cooldown changed the 20-window sum by +0.91 USDT — neutral in this sample, not proof. A second depeg after re-entry is still possible; max-re-entries caps made no difference in the sample (no window re-entered more than once). |
| One engine event, one pair | Cannot fix here | Breadth evidence covers 9 stablecoins in simulation. | Engine proof is USD1/USDT on Binance, Oct–Nov 2026 only. Other pairs/venues in the engine are untested. |
| In most recovering depegs measured, the guard cost more than holding | Stated, not hidden | Median −92.45 USDT per 10,000 across five clean events; only UST (collapse) and TUSD Jan 2024 were positive. | Anyone presenting this as free protection is overstating it. This entry does not. |

## 8. Requirements checklist

- [x] Original strategy in `examples/community/Agozie180-depeg-strategy/`
- [x] JSON strategy document, `documents validate` passing
- [x] README: idea, market, timeframes, entry/exit, sizing, risk
- [x] Backtest config + engine result, rerunnable to the same numbers
- [x] Dataset source, period, acquisition and SHA-256 checksums recorded
- [x] Deterministic: backtest twice, identical figures
- [x] No raw market data redistributed; fetch script supplied
- [ ] Fork, pull request, Discord, DoraHacks submission (submission steps)

## Author and disclosure

Agozie180. AI assistance was used to draft the
strategy document and this README; the strategy was then validated and
backtested as described, and every figure above is real engine output
or labelled simulation, checked against the fills and records.

## Licence

Apache License 2.0. See the `LICENSE` file in the repository root.
