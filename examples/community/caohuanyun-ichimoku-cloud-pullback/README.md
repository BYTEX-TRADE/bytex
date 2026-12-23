# Ichimoku cloud pullback reclaim

> **TL;DR — read this first.** A pure Ichimoku v2 strategy *document* (no
> engine code changes) that buys the conversion-line reclaim after a
> pullback, on a bar meeting three Ichimoku uptrend conditions only
> (no trend-duration filter; see Idea), instead of chasing a cloud
> breakout. On the seeded synthetic catalog it **loses money, and that is
> the reported result**: gross +47.08 USDT before commissions, commissions
> 3,966.59 USDT, net realized PnL -3,919.52 USDT (-0.39%) over 75 closed
> positions. Gross PnL is small and positive in total (+0.12 bps of executed
> notional) on this one seeded synthetic series, but only 21 of 75
> positions are gross-positive and median gross PnL is -26.28 USDT, so
> that total is not a signal edge; 0.1% taker fees at 1-minute frequency
> then overwhelm it. What this
> entry offers a reviewer is a runnable, seeded document (verified by two
> fresh-catalog reruns at this commit; see Reproduce) that
> exercises the engine's displacement semantics (`cloudTop` /
> `chikouReference`) plus an honest negative baseline with a full
> parameter neighbourhood — not a profitable system, and no live-profit
> claim is made anywhere below.

Files in this submission: [`strategy.json`](strategy.json) (the
document graph), [`backtest.json`](backtest.json) (the run
configuration), [`result.json`](result.json) (the engine output
reported below).

## Idea

A common textbook Ichimoku entry buys strength (price above the cloud,
conversion above base, chikou clear); no claim is made here about how
most submitted entries actually trigger. This strategy waits for the
pullback instead. In an
uptrend as defined by three entry-bar conditions only — no trend-duration
filter is measured (close above the cloud top that applies to the current
bar, close above the close from 26 bars ago at the defaults (the base period,
which is also the displacement; see Parameters) — the chikou comparison — and
conversion line above base line), it buys only when the close **reclaims the
conversion line from below**. The dip has to happen and be bought back; a
market that never pulls back is never chased.

This uses the engine's own cloud semantics deliberately: `cloudTop` is the
cloud over the current bar (spans computed `displacement` bars ago), not
`spanAAhead`/`spanBAhead`, and `chikouReference` is the close from
`displacement` bars ago, as documented in `docs/concepts/indicators.md`.

## Market and timeframe

- Instrument: `SIM/BTCUSDT` (simulated venue), 1-minute bars, last price.
- Document metadata (in `strategy.json`): difficulty `simple`, market
  regime `trending`, tags `trend` / `ichimoku` / `pullback` / `community`.
- Data: the repository's seeded synthetic catalog (see Reproduce). Synthetic
  data shows the document ran on the seeded catalog (two fresh-catalog reruns reproduced the figures
  exactly; see Reproduce); it says
  nothing about
  live profitability, and no such claim is made.

## Entry (all must hold on the bar close)

1. Close > `cloudTop` — price is above the cloud over this bar.
2. Close > `chikouReference` — close is above the close `base` bars ago
   (26 at the defaults).
3. Conversion line > base line — short-term momentum agrees.
4. Close crosses above the conversion line on this bar — the pullback reclaim.

## Exit (either)

- Close crosses below `cloudTop` — price fell back into the cloud.
- Conversion line crosses below the base line — momentum turned.

Long only, one position at a time (`onlyWhenFlat`), market orders, fixed
size 0.5 BTC. There is no intra-bar stop; exits are judged at bar close, so
a fast move through the cloud is acted on at the close, not at the cloud
top. Judging is not the same as completing the fill: under the venue's
participation limit (`barVolumeShare` 0.1), 62 of the 151 orders filled
across more than one bar, so realised exit prices can be later than the
signal bar.

### How the document graph encodes this

So a reviewer can check the claim against `strategy.json` in one pass
(12 nodes, 21 edges):

| Condition above | Nodes | Wiring |
| --- | --- | --- |
| Bars + indicator | `bars` (`data.bars`), `ichi` (`ind.ichimoku`, params `conversion`/`base`/`spanB`) | `bars:bars → ichi:bars` |
| Entry 1: close > cloud top | `aboveCloud` (`cond.compare gt`) | `bars:close → a`, `ichi:cloudTop → b` |
| Entry 2: chikou clear | `chikouClear` (`cond.compare gt`) | `bars:close → a`, `ichi:chikouReference → b` |
| Entry 3: conversion > base | `tkBullish` (`cond.compare gt`) | `ichi:conversion → a`, `ichi:base → b` |
| Entry 4: reclaim cross | `reclaim` (`cond.cross above`) | `bars:close → value`, `ichi:conversion → reference` |
| Entry gate | `entry` (`cond.all`) → `buy` (`act.order`, market, `onlyWhenFlat`, fixed `size`) | four conditions → `entry:a–d`, `entry:out → buy:trigger` |
| Exit: cloud break | `cloudBreak` (`cond.cross below`) | `bars:close → value`, `ichi:cloudTop → reference` |
| Exit: TK cross down | `tkBearish` (`cond.cross below`) | `ichi:conversion → value`, `ichi:base → reference` |
| Exit gate | `exitSignal` (`cond.any`) → `exit` (`act.close`) | both crosses → `exitSignal:a/b`, `exitSignal:out → exit:trigger` |

Note what the graph does *not* guarantee: the pullback bar itself may have
dipped into or below the cloud — only the entry bar's close is required to
be above `cloudTop`. The name says "pullback reclaim", not "stayed above
the cloud", for exactly that reason.

### How this differs from the other Ichimoku entries

Compared on 2026-12-20 against the titles of the 21 open Ichimoku
community PRs then visible (including #2550 kumo breakout, #2567 MFI +
linear-regression pullback, and #2650 Ichimoku + CMO breakout), and
rechecked on 2026-12-23 (19 open PRs with Ichimoku in the title; no
checked title describes a conversion-line reclaim gated by cloud +
chikou + TK alignment) — a title-level snapshot, not a review of each
PR's graph, and not a permanent uniqueness claim:

| | This entry | Cloud (kumo) breakout entries | Indicator-overlay pullback entries |
| --- | --- | --- | --- |
| Entry trigger | Conversion-line **reclaim** after a pullback | Title implies a cloud breakout; exact trigger not verified (graph not reviewed) | Title implies a pullback plus an added oscillator/regression; exact trigger not verified (graph not reviewed) |
| Indicators | Ichimoku only, one `ind.ichimoku` node | Not verified (title-level check only) | Title names an added MFI / linear-regression / CMO overlay; graph not reviewed |
| Displacement semantics | Uses current-bar `cloudTop` + `chikouReference` as documented | Not verified (title-level check only) | Not verified (title-level check only) |
| Reported result | Net loss, gross/fee decomposition, 9-cell neighbourhood all losing | Not verified (title-level check only) | Not verified (title-level check only) |

On that title-level snapshot, no checked title describes this entry
event (reclaim cross gated by cloud + chikou + TK alignment); because
the other graphs were not reviewed, this is not a claim that no existing
entry shares the graph or differs only by parameters. The classic
9/26/52 defaults are used, and the neighbourhood below was reported
after the centre run rather than used to select the submitted cell
(the defaults are not the best cell). Honestly
scoped: every component here is textbook Ichimoku — no new indicator or
new trading concept is claimed. The only differentiation claimed is this
specific combination and graph wiring, plus the measurement below.

## Parameters

| Name | Default | Meaning |
| --- | --- | --- |
| `conversion` | 9 | Conversion (tenkan) period |
| `base` | 26 | Base (kijun) period; also the displacement |
| `spanB` | 52 | Span B (senkou B) period |
| `size` | 0.5 | Fixed order size in BTC |

Defaults are the classic 9/26/52, not tuned to this dataset. Two document
warts a reviewer changing parameters should know: the parameter ranges in
`strategy.json` do not enforce `conversion < base < spanB` (keep that
ordering manually; the `size` step is 0.1 against a 0.001 minimum), and the
document `description` says "26 bars ago" because that is the chikou lag at
the default base/displacement — change `base` and the lag moves with it.
A small
parameter neighbourhood was run on the same catalog (conversion 7/9/11 ×
base 22/26/30, spanB 52, size 0.5 BTC; ending balance in USDT):

| conversion \ base | 22 | 26 | 30 |
| --- | --- | --- | --- |
| 7 | 995,346.36 | 995,641.93 | 995,664.41 |
| 9 | 995,852.55 | **996,080.48** | 996,394.54 |
| 11 | 996,494.69 | 996,589.64 | 996,900.77 |

Every cell loses money on this synthetic series: the result is a plateau of
losses, not a spike, and the classic defaults are not the best cell. Fees
dominate — at 0.5 BTC per trade on 1-minute bars, commissions
(3,440.96–4,358.08 USDT across the grid, 65–82 positions per cell) exceed
the small positive gross total (+47.08 USDT at the centre cell; median
gross PnL is negative, see below) on this seeded random-walk series. That gross total
is not evidence of a signal edge: the typical trade loses before fees. A slower
timeframe or a fee-aware entry filter would be the next thing to try;
neither is claimed here.

Two caveats on reading the grid. First, it is a joint sensitivity, not an
isolated base-period effect: the `ind.ichimoku` document node exposes no
separate displacement parameter, and the engine defaults displacement to
the base period, so the base 22/30 columns also move the cloud and chikou
lag to 22/30 bars. Second, provenance: the centre cell (9/26) is the
submitted run below; the other eight cells are separate runs on the same
seeded catalog. To reproduce any cell, copy `backtest.json`, change only
`engine.runId` and the `conversion`/`base` values in
`parameterOverrides` (spanB 52 and size 0.5 unchanged), and rerun the
backtest command in Reproduce against the same `./catalog`. The
20,000-bar out-of-sample check reproduces the same way with
`write-sample-catalog ./catalog-oos 20000` and `catalogPath` pointed at
`./catalog-oos` (all other config values unchanged).

## Reproduce

Engine commit: `9a6856b`. .NET SDK: 10.0.405
(`dotnet --version`), Ubuntu 24.04.5 LTS x86_64. From the repository root:

```sh
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/caohuanyun-ichimoku-cloud-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/caohuanyun-ichimoku-cloud-pullback/backtest.json --output ./reports
```

Validation result: `Ichimoku cloud pullback reclaim: valid (0 warnings)`;
the same holds with `--catalog ./catalog` added. The backtest writes
`reports/caohuanyun-ichimoku-cloud-pullback/result.json`; the submitted
`result.json` is that engine output, unedited. The catalog generator is
seeded (seed 7, below), and reproducibility is verified, not assumed:
the three commands were rerun twice from two independently generated
fresh catalogs at `9a6856b`, and both reruns reproduced every figure
below exactly (151 orders, 218 fills, ending balance
996,080.48240935 USDT; run timestamps and elapsed time aside, the two
`result.json` files are field-for-field identical). Correction note: an
earlier version of this submission reported 150 orders / ending
996,320.83 USDT from a catalog directory that had been written twice
(10,000 engine iterations over duplicated bar segments); that result
was not reproducible from a fresh catalog and has been replaced by the
verified figures below.

Data provenance: `write-sample-catalog` writes the sample instrument and
5,000 seeded synthetic minute bars (`TestData.RandomWalkBars`, seed 7,
start price 50,000 USDT, starting 2025-01-01T00:00:00Z; the generator's
other parameters are whatever that code defines at `9a6856b` — they are
not pinned in `backtest.json`). No external or
redistributed market data is used. Starting balances: 1,000,000 USDT and
10 BTC on the SIM cash venue (also pinned in `backtest.json`). Fee
assumption: the sample SIM spot instrument (`TestData.BtcUsdt`, as read
in the source at `9a6856b`) charges maker and taker fees of 0.001 (0.1%)
each; only the taker rate is exercised here — all 218 fills in
`result.json` are taker fills at 0.1%, and the maker rate is not
evidenced by this run;
fills are the simulated venue's defaults on the synthetic bars (market
orders; `result.json` reports `participation.barVolumeShare` 0.1, and the
engine records a per-order `slippage` figure — mean +13.65, median +14.16,
range -35.71 to +39.70 USDT/BTC across the 151 orders — already embedded
in each order's `avgPx` and therefore in the PnL below, not charged
separately). Provenance caveat: that `slippage` field is engine-computed
against its per-fill reference price (adverse-positive), and it cannot be
recomputed from `result.json` alone — sell orders carry no
`sizingReferencePrice`. Treat the slippage summary as an engine-reported diagnostic, not
an independently auditable figure; the PnL figures below do not depend on
it. For completeness, `result.json` records
`simulation: [bookDepth, partialFills]` with `applied: [partialFills]`,
and `marginSources: [unrecorded]`; this is a cash spot backtest and no
margin behaviour is claimed. Parameter
overrides are exactly the defaults in the table above (9/26/52, size 0.5),
also pinned in `backtest.json`.

## Results (checkable figures)

From the submitted `result.json` (period 2025-01-01T00:01:00Z to
2025-01-04T11:20:00Z, 5,000 bars / 5,000 engine iterations as reported
in `result.json`, currency USDT unless stated):

| Figure | Value |
| --- | --- |
| Orders | 151 |
| Fills | 218 |
| Positions (closed / open) | 75 (75 / 0) |
| Winners / losers | 16 / 59 (win rate 21.3%) |
| Ending balance | 996,080.48240935 USDT (from 1,000,000 USDT) |
| Realized PnL | -3,919.51759065 USDT (-0.39%) |
| Commissions | 3,966.59295766 USDT |
| Maximum drawdown | 4,051.72091065 USDT (0.41%) |
| Profit factor | 0.25 |
| Expectancy | -52.26 USDT per position |
| BTC balance | 10 BTC start and end |

No funding payments, liquidations, module charges or faulted strategies
are recorded in `result.json`, and unrealized PnL is 0 (no open position).

A 60-second check that needs no engine build — it recomputes the headline
figures from the raw `positions`/`fills` rows rather than trusting the
summary block (run inside this directory; money fields carry a ` USDT`
suffix, hence the split):

```sh
python3 - <<'PY'
import json, statistics
r = json.load(open("result.json")); p, f, o = r["positions"], r["fills"], r["orders"]
num = lambda s: float(str(s).split()[0])
net = sum(num(x["realizedPnl"]) for x in p); fees = sum(num(x["commission"]) for x in f)
vals = [num(x["realizedPnl"]) for x in p]
print(f"orders={len(o)} fills={len(f)} positions={len(p)} wins={sum(v > 0 for v in vals)}")
print(f"net={net:.2f} fees={fees:.2f} gross={net + fees:.2f} median_net={statistics.median(vals):.2f}")
q = statistics.quantiles(vals, n=4, method="exclusive")
wins = sorted((v for v in vals if v > 0), reverse=True)
streak = best = 0
for v in vals:
    streak = streak + 1 if v < 0 else 0; best = max(best, streak)
print(f"quartiles={q[0]:.2f}/{q[1]:.2f}/{q[2]:.2f} split={sum(vals[:37]):.2f}/{sum(vals[37:]):.2f} "
      f"top3_share={sum(wins[:3]) / sum(wins) * 100:.1f}% pf={sum(wins) / -sum(v for v in vals if v < 0):.2f} streak={best}")
assert (len(o), len(f), len(p)) == (151, 218, 75)
assert abs(net + 3919.52) < 0.01 and abs(fees - 3966.59) < 0.01
assert [round(x, 2) for x in q] == [-99.25, -78.57, -41.30] and best == 17
assert abs(sum(vals[:37]) + 2267.14) < 0.01 and abs(sum(vals[37:]) + 1652.38) < 0.01
print("OK: matches Results + derived tables (rounding to cents)")
PY
```

Expected output: `orders=151 fills=218 positions=75 wins=16`,
`net=-3919.52 fees=3966.59 gross=47.08 median_net=-78.57`,
`quartiles=-99.25/-78.57/-41.30 split=-2267.14/-1652.38
top3_share=50.3% pf=0.25 streak=17`, then the OK line. This verifies
internal consistency of the submitted file only; it does not rerun the
strategy (see Reproduce for that).
The strategy loses money on this synthetic series, mostly to commissions.
That is reported as-is: this entry demonstrates the combination above
as a runnable, seeded document strategy and an honest measurement of
it, not a profitable system.

### Where the money went (derived from the same `result.json`)

| Figure | Value |
| --- | --- |
| Gross PnL before commissions (net + commissions) | +47.08 USDT (+0.63 USDT/position) |
| Gross-positive positions | 21 of 75; median gross PnL -26.28 USDT and median entry-to-exit price move -9.9 bps, against a ~20 bps round-trip fee hurdle — the typical trade loses even before fees, and 5 gross-positive trades were turned net-negative by commissions |
| Commissions | 3,966.59 USDT (52.89 USDT/position, 0.10% of 3,966,592.96 USDT executed notional) |
| Average winner / average loser (net) | +80.29 / -88.21 USDT |
| Largest winner / largest loser (net) | +299.31 / -165.59 USDT |
| Holding time | mean 19.1 min, median 14 min, range 1–82 min; in the market 28.7% of the 5,000 bars |
| Longest losing streak | 17 consecutive losing positions |
| Holding time, winners vs losers | winners mean 48.5 min (median 46), losers mean 11.2 min (median 8) — descriptive only: conditioning on the outcome, and with `exitReason` unattributable (see Limitations), this does not show either exit rule caused the asymmetry |
| Median position PnL (net) | -78.57 USDT, of which ~52.89 USDT is the round-trip commission — the typical trade loses roughly its fees plus a small adverse move |
| Split-half check | first 37 positions: 6 wins, -2,267.14 USDT; last 38: 10 wins, -1,652.38 USDT — both halves lose, so the result is not one bad stretch |
| Position PnL quartiles (net, exclusive method) | 25th -99.25 / median -78.57 / 75th -41.30 USDT — even the 75th-percentile trade loses money after fees; the win rate, not a few outliers, is the problem |
| Winner concentration | the 3 largest winners sum to +646.57 USDT, 50.3% of all winning PnL (+1,284.65 USDT over 16 winners) — the small positive gross (+47.08 USDT) rests on a handful of trades: these three winners alone are more than thirteen times the entire gross PnL |
| Equity path (from the 5,000-point USDT `equityCurves` series in `result.json`) | maximum drawdown is terminal: equity first reached its trough/final balance (996,080.48 USDT) at 2025-01-04T10:39Z and stayed flat to the window end (no open position), i.e. there was no recovery; re-entry gaps between positions: median 34 min, 11 of 74 gaps ≤5 min |
| Break-even fee rate | 0.12 bps of executed notional (gross PnL ÷ notional) vs the 10 bps actually charged — fees would need to be ~84× lower for this signal to break even on this series |
| Fills | 218, all taker; 67 fills were participation-bounded (`barVolumeShare` 0.1), with `boundedQuantity` 21.55 BTC — 28.7% of the 75 BTC total filled quantity was participation-limited |
| Orders | 151, all filled, no open position at the end |

Reading: this is a fee-frequency problem — ~53 USDT of fees per
~19-minute round trip needs a per-trade gross move the signal does not
show at 1-minute bars (median gross PnL -26.28 USDT; win rate 21.3%,
average winner ≈ average loser). The neighbourhood repeats it in every
cell: gross PnL ranges from -295.56 to +341.73 USDT across the nine
(negative in four cells), fees overwhelming it in all nine; the
least-bad cell (11/30) also trades least (65 positions, 3,440.96 USDT
fees) with the highest gross, so this
single series cannot attribute its advantage to either alone — and the
classic defaults are not that cell.

Fee sensitivity (arithmetic on the same 75 trades, not a rerun — fills
would change with a different fee schedule): at 5 bps the same trades net
about -1,936.22 USDT, at 2 bps about -746.24 USDT, at 1 bp about
-349.58 USDT, and only below the 0.12 bp break-even rate would the
+47.08 USDT gross total survive arithmetically — which, given the
negative median gross PnL, should not be read as an edge waiting for
cheaper fees. Even a 10x cheaper venue would not rescue this signal at
1-minute frequency; the fix would have to be fewer, larger moves.

### Limitations and what is not claimed

- Synthetic seeded data only; no real market data and no live-trading
  claim. Out-of-sample check on the same generator extended to 20,000
  bars (the first 5,000 are the submitted window; bars 5,001–20,000 are
  unseen by the centre run): 595 orders (297 buys, 298 sells — one exit
  split into two sell orders under the participation limit), 297 closed
  positions, 58
  winners (19.5%), ending balance 981,929.28 USDT, net -18,070.72 USDT
  (-1.81%), commissions 20,452.11 USDT, gross +2,381.39 USDT,
  break-even fee rate 1.16 bps vs 10 bps charged — the fee-frequency
  conclusion holds out of sample on this generator.
- No intra-bar stop, no volatility sizing, fixed 0.5 BTC, long only;
  drawdown on real data could be far worse than the 0.41% seen here.
- Warmup: the cloud over the current bar cannot exist until spanB + base
  bars have been seen (78 bars at the defaults), so the first ~1.3 hours
  of the window are indicator warmup, not tradable signal time; the first
  position in `result.json` opened at 2025-01-01T02:54:00Z.
- Signal auditability: `result.json` records orders, fills and positions
  but no per-bar indicator values (cloud top, conversion/base, chikou
  reference), so the four entry conditions cannot be audited from the
  result file alone; checking them requires rerunning against the seeded
  catalog or inspecting the generated bars with the graph above.
- Exit attribution: `result.json` records `exitReason: "close"` for all 75
  positions, so which of the two exit rules (cloud break vs TK cross)
  fired cannot be audited from the result file alone.
- Sharpe/Sortino in `result.json` (-26.49 / -14.09) are engine-reported
  with no annualisation basis recorded in the file; at this 3.5-day,
  1-minute horizon they are not meaningful and are not endorsed here.
- Obvious next experiments (hypotheses, not results): a slower timeframe,
  a fee-aware minimum-move filter on the reclaim, or maker-only entries.
  None is implemented or claimed in this entry.
- What would change the conclusion, stated before any such run: on data
  not used to choose the parameters (a different seed declared in advance,
  or real market data), the reclaim signal would need median gross PnL
  above zero *and* a break-even fee rate at or above the fee actually
  charged *and* profit factor above 1 after fees, with the parameter cell
  fixed in advance rather than picked from a neighbourhood afterwards. A
  positive gross total with a negative median gross PnL — the pattern
  here — would leave the conclusion unchanged, however cheap the venue.

## Reviewer checklist (against `examples/community/README.md`)

| Official requirement | Where it is satisfied here |
| --- | --- |
| README: idea, market, timeframe, entry/exit, sizing and risk rules | Idea / Market and timeframe / Entry / Exit above; fixed 0.5 BTC, long only, `onlyWhenFlat`, no intra-bar stop stated explicitly |
| README: exact commands to reproduce the figures | Reproduce above (catalog → validate → backtest, from repository root) |
| `strategy.json` in v2 document format | 12 nodes / 21 edges, mapped condition-by-condition above |
| `backtest.json`: data, window, balances, fee/fill assumptions, overrides, seed | In the file: catalog path/series, 1,000,000 USDT + 10 BTC start, overrides 9/26/52 + size 0.5. Not in the file (documented in Reproduce instead): the seed (7; it lives in the catalog-generation command/code, and `backtest.json` has no seed or window fields — the 5,000-bar 2025-01-01→2025-01-04 UTC window comes from the generated catalog), and the fee/fill assumptions (maker/taker 0.1% and participation 0.1 are the sample instrument/venue defaults) |
| `result.json`: engine output; README points to checkable figures with currency/units | Unedited engine output; fills 218, ending 996,080.48240935 USDT, max drawdown 4,051.72091065 USDT in Results |
| Engine commit + dataset provenance recorded | Commit `9a6856b`, generator command and seed in Reproduce; no redistributed data |

## AI disclosure

This strategy document and README were drafted with AI assistance. The
validation and backtest commands above were run at engine commit
`9a6856b` (two fresh-catalog reruns, field-identical; see Reproduce) and the reported figures
were checked against the engine's own `result.json`.

## Licence

Contributed under the repository's Apache-2.0 licence.
