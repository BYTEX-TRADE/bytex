# Chop-Bounded Session Grid with Hard Kill Switch (BTCUSDT 15m)

A long-only `act.grid` that only arms in a dual-confirmed chop, works the prior
24-hour range level by level, flattens every UTC day at the session close, and
has a distance-based hard kill switch. It is run here over **real Binance
BTCUSDT 15m bars, 2023-01-01 to 2025-12-31 (105,211 bars)**, engine commit
`3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET `10.0.100`.

**Headline result (honest): it loses money** — 100,000 → **96,361.19 USDT**
(−3.64%) after 2,453.73 USDT of fees, profit factor 0.51. It loses slightly
even before fees (−1,185.08 USDT, −1.19%). This entry is submitted for its
reproducibility, risk structure and measured ablations, not as a profitable
strategy, and the README says plainly where each part helps, costs, or never
binds. The regime gate is the one component that clearly pays for itself
(removing it more than doubles the loss); the kill switch costs 112 USDT on
this sample while capping the largest single loss; the daily-loss and exposure
gates never bind at the chosen sizes.

## 1. Idea and fee rationale

Grids fail in two well-documented ways in this repository's other grid entries:
a per-level profit target smaller than the round-trip fee, and buying through
a range break that has already become a trend. The design answers both:

- **Fee hurdle first.** At the tested 0.1% per fill, a completed level round
  trip pays 0.2%. The profit target is **1.2% per grid** — six times the
  round-trip fee — so a level that takes profit keeps ≈1.0% gross of entry
  notional after fees (worked arithmetic in §8). Earlier grids at 0.1%
  (#388) and 0.6% (#527, #2739) per level were at or under this line.
- **Only grid when it is actually chop.** Arming requires *both* ADX(14) < 20
  *and* 96-bar linear-regression R² < 0.35, held for 4 consecutive bars.
  ADX alone is lagging and noisy at the boundary; R² measures whether the
  last day's closes actually fit a line. No other grid entry here gates on R².
- **Hard distance kill, not a regime opinion.** A close beyond
  `range.high + 1×ATR(14)` or below `range.low − 1×ATR(14)` cancels and closes
  in the same bar, then latches off until fresh calm bars. The exit does not
  wait for ADX to confirm the trend (ADX thresholds are the stand-down rules
  in #388/#2739).
- **No overnight inventory.** The UTC session close (`cond.time.session`,
  phase `close`, last 1 bar) cancels and closes daily. A grid position never
  crosses midnight in this run (verified in §11), so the worst case per day
  is bounded by construction rather than by a stop that a gapping bar can jump.

## 2. Rules, node by node (matching `strategy.json`)

Evaluation is the default `barClose`. Nodes evaluate in topological order with
document order as tie-break; `act.grid` is deliberately listed **before**
`act.cancel`/`act.close` so that on a kill/session bar the grid disarms (its
orders cancel) before the market close is submitted.

| # | Node(s) | Rule |
| --- | --- | --- |
| 1 | `bars` (`data.bars`, series `main`) | BTCUSDT 15m `last` provider bars. |
| 2 | `adx` (`ind.adx`, period `$adxPeriod`=14), `adxOk` (`cond.compare` lt `$adxMax`=20) | ADX chop leg. |
| 3 | `linreg` (`ind.linreg`, period `$rangeLookback`=96), `r2Ok` (`cond.compare` lt `$r2Max`=0.35) | Trend-fit chop leg; parameter is `period`, output `rSquared`. |
| 4 | `chop` (`cond.all` of 2,3), `calmHeld` (`cond.holdFor`, `$calmHoldBars`=4) | Both legs true for 4 consecutive bars before anything arms. Unconnected `cond.all` inputs are `true`; missing indicator values fail closed. |
| 5 | `range` (`level.range`, lookback 96, `excludeCurrent`=true) | Bounds for the grid and the kill. Current bar excluded, so a breaking close is measured against the *prior* range. |
| 6 | `atrKill` (`ind.math` atr×`$killAtrMult`=1), `killHigh`/`killLow` (`ind.math` add/subtract), `closeAboveKill`/`closeBelowKill` (`cond.compare` vs `bars:close`), `killAny` (`cond.any`) | Hard kill: close > high + 1×ATR(14) or close < low − 1×ATR(14), on the rolling range. |
| 7 | `sessionEnd` (`cond.time.session` 00:00–23:59 UTC, phase `close`, `$sessionCloseBars`=1) | True on the last bar of the UTC session (verified semantics in §6). |
| 8 | `riskDaily` (`risk.dailyLoss`, limit `$dailyLossPct`=2, unit `percentOfBalance`), `riskExposure` (`risk.exposure`, `$maxExposureNotional`=25,000), `riskCooldown` (`risk.cooldown`, `$cooldownBars`=8, after losing closes only) | Inert predicates; their `ok` outputs are wired into `riskOk`/`riskBreach` below. Risk nodes publish `ok` only — unwired they do nothing. |
| 9 | `riskMaxPos` (`risk.maxPositions`, max 1, this instrument) | **Observation only.** Its `ok` feeds `cond.not` → `act.note` (724 notes = 724 positions). It deliberately does *not* gate the grid: one filled grid level is already the strategy's one net position, so gating `enable` on it would disarm the grid (cancelling its take-profit exits) the moment a level fills. |
| 10 | `dailyBreach`/`exposureBreach` (`cond.not`), `riskBreach` (`cond.any`) | A daily-loss or exposure breach counts as a kill trigger (row 12), so a stranded position is closed market rather than left without exits. |
| 11 | `gridLatch` (`flow.latch`, set=`calmHeld`, reset=`latchReset`) | Arms the *permission* to grid after 4 calm bars and holds it through brief gate flickers until a reset. An always-on `enable = chop` would be wrong here: `act.grid` with `enable=false` cancels entry **and** take-profit orders but does not close filled positions, so a one-bar ADX flicker would strand inventory without exits. Reset wins ties in `flow.latch`; `latchReset` includes the kill itself, so a kill bar cannot be reset by a simultaneous calm signal. |
| 12 | `latchReset` (`cond.any` of `killAny`, `sessionEnd`, `riskBreach`), also the trigger of `killCancel` (`act.cancel`, scope `all`) and `killClose` (`act.close`) | On any kill/session/risk-breach bar: grid disarms first (document order), then all remaining orders cancel, then the position closes at market. Rising-edge triggered, so a multi-bar breakout does not re-fire the close. |
| 13 | `enableAll` (`cond.all` of `gridLatch`, `notSessionEnd`, `riskOk`) → `grid:enable` | The grid stands only while latched-on, not on the session-close bar, and all risk predicates are ok. |
| 14 | `grid` (`act.grid`, levels `$gridLevels`=8, `profitPerGrid` `$profitPerGrid`=1.2 **percent**, `sizePerLevel` `$sizePerLevel`=0.01 BTC fixed, buy, GTC, post-only; `from=range:low`, `to=range:high`) | 8 equally spaced post-only buy limits across the range snapshot **at arm time** (never repriced while armed; `check.py` proves all 795 arm bounds equal the prior-96 range). Each fill places a reduce-only sell at entry×1.012; a completed round trip re-arms that level. There is no sizing port on `act.grid`, hence the fixed size plus the exposure gate. |

## 3. Parameters (document defaults; all overridable)

| Parameter | Type | Default | Meaning |
| --- | --- | --- | --- |
| `rangeLookback` | int | 96 | Range and regression window (96×15m = 24h) |
| `adxPeriod` / `adxMax` | int / decimal | 14 / 20 | ADX period and chop ceiling |
| `r2Max` | decimal | 0.35 | Linreg R² ceiling for chop |
| `atrPeriod` / `killAtrMult` | int / decimal | 14 / 1 | Kill distance = range edge ± 1×ATR(14) |
| `calmHoldBars` | int | 4 | Consecutive chop bars required to latch on |
| `gridLevels` | int | 8 | Levels across the range |
| `profitPerGrid` | decimal | 1.2 | Percent above entry per level (1.2 = 1.2%) |
| `sizePerLevel` | decimal | 0.01 | BTC per level (fixed; see sizing note) |
| `dailyLossPct` | decimal | 2 | Daily realised-loss limit, % of free balance |
| `maxExposureNotional` | decimal | 25000 | Net exposure cap, USDT notional |
| `cooldownBars` | int | 8 | Bars blocked after a losing flat close |
| `sessionCloseBars` | int | 1 | Last N bars of the UTC session that flatten |

Sizing note: the fetched BTCUSDT contract (Binance spot, read from the catalog
at fetch time) has lot step/min quantity 0.00001 BTC, min notional 5 USDT,
tick 0.01. `sizePerLevel` 0.01 BTC is 1,000× the lot step and ≥164.99 USDT
notional even at the window's lowest low (16,499.01), so every level clears
MinQuantity and MinNotional by orders of magnitude. Maximum possible grid
quantity is 8×0.01 = 0.08 BTC (observed peak 0.07); at the window's highest
high (126,199.63) that is ≈10,096 USDT notional, below the 25,000 cap.

## 4. Differentiation from the existing grid PRs

| | This entry | #388 quiet-market grid | #527 regime-gated vol range grid | #2739 range grid regime gate | #2134 neutral grid |
| --- | --- | --- | --- | --- | --- |
| Data | Real BTCUSDT 15m, 2023–2025, 105,211 bars | Synthetic sample catalog, 1m seed 7 | Real AVAXUSDT 1h 2025, 8,760 bars | Synthetic sample, 20,000 bars | Real OKX HYPE perp 1h, 400 bars |
| Bounds | Prior-96-bar range low→high, snapshotted at arm | Close−3×ATR to close−0.5×ATR (below price only) | `level.channel` linreg ±2σ | Prior-120-bar range low→high | Geometric neutral grid ±16% |
| Chop gate | ADX(14)<20 **and** linreg R²<0.35, held 4 bars, latched | ADX<20 for 10 bars | ADX + EMA(200) regime | ADX(14)<25, close inside range | None (always-on with stops) |
| Hard exit | Close beyond rolling range ±1×ATR → cancel-all + market close + latch-off; plus UTC session-end flatten | Stand down at ADX>25 or daily loss, sell at market | Defensive `cond.not → act.close` on regime breakdown | Stand down at ADX≥30: cancel + close | ±16% total-return stop |
| Profit/level | 1.2% | 0.1% | 0.6% | 0.6% | n/a |
| Post-only | Yes | Yes | No | Yes | — |
| Reported net | −3,638.81 USDT (−3.64%), gross −1,185.08 | −186.22 on sample (10 stretches: gross +2,091.11, fees 4,865.41, net −2,774.30) | −838.72 USDT, gross +309.80 | +154.05 USDT on synthetic sample | +16.09% on 400 bars |

The genuinely new pieces are the **R² chop leg** (#527 uses a regression
*channel* for bounds, not R² as a gate), the **ATR-distance kill** measured
from the rolling range edge instead of an ADX stand-down threshold, and the
**UTC session-end close phase** flattening daily (`cond.time.session` close
— used by none of the four). The 1.2% hurdle is sized against the documented
0.1%/0.6% fee failures above; §9 shows it still does not rescue the gross edge
on real 15m data, which is itself a finding the synthetic-sample entries
cannot make.

## 5. Reproduce

Engine commit `3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET SDK 10.0.100,
Python 3.12 (stdlib only). From the repository root:

```sh
python examples/community/athmabhiram1-chop-grid-killswitch/fetch_data.py \
  examples/community/athmabhiram1-chop-grid-killswitch/btcusdt-15m.csv

dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog \
  --venue BINANCE --quote USDT --base-url https://data-api.binance.vision

dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file examples/community/athmabhiram1-chop-grid-killswitch/btcusdt-15m.csv \
  --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider \
  --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/athmabhiram1-chop-grid-killswitch/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/athmabhiram1-chop-grid-killswitch/strategy.json --catalog ./catalog

dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/athmabhiram1-chop-grid-killswitch/backtest.json \
  --output ./reports --document-diagnostics

python examples/community/athmabhiram1-chop-grid-killswitch/check.py
```

Notes: `--base-url https://data-api.binance.vision` was needed on the author's
network on 2027-01-01 (the default `api.binance.com` exchangeInfo request timed
out with retries; `data-api.binance.vision` is Binance's public market-data
host and serves the same `exchangeInfo`). If the default host works for you,
omit it. `backtest.json` uses the BINANCE venue as a simulated cash account
(the backtester simulates the venue locally) so document, catalog, series and
config ids are BINANCE throughout, with explicit custom fees (§8) and
`barExecution: ohlcPath`. The committed `result.json` is the unedited
`reports/chop-grid-btc15m-2023-2025-main/result.json` from this exact config.
Ablations (§9) are `ablations/*.json`, each differing from `backtest.json`
only in `runId` and the one named change; run them with the same backtest
command. The 2025 holdout config additionally needs a 2025-only catalog:
filter the CSV to `timestamp >= 1735689600000`, `fetch-instruments` into
`./catalog-holdout2025`, import with the same flags, then run
`ablations/holdout-2025.json`.

## 6. Data provenance

- Source: Binance public REST `GET https://data-api.binance.vision/api/v3/klines`,
  `symbol=BTCUSDT&interval=15m`, `limit=1000`, paged by `startTime`/`endTime`
  in ms (`fetch_data.py`). No key or account; data may be redistributed by
  fetch, and is **not** committed here (9.2 MB CSV; regenerate it above).
- Window: open times 2023-01-01T00:00:00Z (`1672531200000`) to
  2025-12-31T23:45:00Z (`1767224700000`). **105,211 bars** — one gap where
  Binance published no bars: 2023-03-24 12:30 → 14:00 UTC (5 missing 15m bars).
- CSV columns `timestamp,open,high,low,close,volume`; `timestamp` is the
  kline **open** time in unix ms (Binance convention), imported with
  `--timestamp-format unix_ms`.
- SHA-256 of the generated CSV (author's fetch, 2027-01-01):
  `d8b517ed2b6b8e734dda60599e311d7e4564c520328fe3cf9ea81521167a31bd`
  (105,212 lines including header). Binance can revise history rarely; if
  your regenerated hash differs, the bar count/timestamps above pin what was run.
- Window extremes: highest high 126,199.63; lowest low 16,499.01.
- Timestamp-convention verification: engine bar frames are stamped with the
  bar's open time and evaluated at its close. Evidence: every one of the 795
  `grid armed` decisions has `from`/`to` exactly equal to the prior 96 bars'
  low/high excluding the decision bar (`check.py` §5, 0 mismatches), and
  session-end closes stamp at 23:45 — the final bar *opening* at 23:45 whose
  close is midnight — with no position ever crossing a UTC midnight.

## 7. Results (mapped to `result.json` / `summary.txt`)

Run `chop-grid-btc15m-2023-2025-main`, 105,211 iterations,
2023-01-01T00:00:00Z → 2025-12-31T23:45:00Z, `closePositionsAtEnd: true`.

| Figure | Value | `result.json` field |
| --- | --- | --- |
| Ending balance (USDT) | **96,361.1936055** | `currencies[USDT].endingBalance` |
| Total PnL | −3,638.8063945 (−3.6388%) | `currencies[USDT].totalPnl` / `returnPercent` |
| Realized PnL | −3,638.8063945 | `currencies[USDT].realizedPnl` |
| Commissions | 2,453.7254945 | `currencies[USDT].totalCommissions` |
| Max drawdown | 3,751.353201 (3.7501%) | `currencies[USDT].maxDrawdown` / `maxDrawdownPercent` |
| Sharpe / Sortino | −2.3843 / −2.5394 | `currencies[USDT].sharpeRatio` / `sortinoRatio` |
| Profit factor | 0.5057 | `currencies[USDT].profitFactor` |
| Expectancy | −5.0260 USDT/trade | `currencies[USDT].expectancy` |
| Orders | 9,098 | `totalOrders` (Filled 2,896, Canceled 3,119, Rejected 3,083 in `orders`) |
| Positions | 724 closed, 0 open (403 winners / 321 losers, win rate 55.66%) | `trades.totalPositions/closedPositions/winners/losers/winRate` |
| Avg winner / loser | +9.2382 / −22.9339 USDT | `trades.averageWinner` / `averageLoser` |
| Largest winner / loser | +56.2230 / −190.9044 USDT | `trades.largestWinner` / `largestLoser` |
| Avg duration | 32,422 s ≈ 9.0 h | `trades.averageDurationSeconds` |
| Faulted strategies | none | `faultedStrategies: []` |

Three numbers checkable in a minute: `summary.txt` ending balance 96,361.19;
`fills.csv` has 2,896 rows whose cash replay reproduces the ending balance to
7 decimals (`check.py` §2); `positions.csv` `RealizedPnl` sums to −3,638.8063945.

Behaviour counts (from the `--document-diagnostics` decisions of the same run):
795 grid arms; 492 `act.close` market closes (349 stamped on the 23:45
session-end bar, 143 intraday kill/risk closes); 550 maker sell fills
(take-profits) vs 492 taker sell fills (kill/session closes); only 232 of 724
positions ended by a grid limit take-profit (`positions.csv` ExitReason
`limit`), the other 492 by `close`. Worst realised day −190.90 USDT
(2025-10-10); 639 trading days, 301 of them down.

## 8. Fee arithmetic and break-even

Fees are explicit in `backtest.json`: custom maker = taker = 0.001 (0.1%),
matching the fetched instrument's Binance spot rates. Every one of the 2,896
fills satisfies `fee = 0.001 × qty × px` exactly (`check.py` §2); implied
executed notional = 2,453.7254945 / 0.001 ≈ **2,453,725 USDT**.

Per level at 0.01 BTC and price P:

- entry notional 0.01P, entry fee 0.001·0.01P;
- take-profit at 1.012P: gross +0.012·0.01P, exit fee 0.001·0.012124P… i.e.
  net at target = 0.01P × (0.012 − 0.001 − 0.001012) = 0.01P × 0.009988.
- At P = 60,000: gross +7.20, fees 0.60 + 0.6072 = 1.2072, **net +5.9928 USDT**
  per completed level round trip.
- Break-even fee per side for a target exit: 0.012 = f(1 + 1.012) →
  **f\* ≈ 0.596%** — the 1.2% hurdle clears 0.1% fees six times over *for
  levels that reach their target*.

But levels usually do not reach target before the session/kill close, and the
realised mix (avg winner +9.24 vs avg loser −22.93) dominates. Adding fees
back: gross PnL = −3,638.81 + 2,453.73 = **−1,185.08 USDT (−1.19%)**, so the
sample break-even fee is **negative (≈ −0.048% per fill)**: no non-negative
fee makes this sample profitable. Halving fees to 0.05% still loses −2.43%
(§9). Fees amplify the loss roughly 3×; they are not its cause.

## 9. Ablations (one change at a time from `backtest.json`)

All on the same 105,211 bars unless stated. Configs in `ablations/`.

| Run | Change | Ending (USDT) | PnL | Fees | Max DD | PF | Orders | Positions |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Main | — | 96,361.19 | −3,638.81 | 2,453.73 | 3.75% | 0.506 | 9,098 | 724 |
| No regime gate | `adxMax=100, r2Max=1` | 91,958.88 | −8,041.12 | 5,514.04 | 8.13% | 0.537 | 20,696 | 1,666 |
| No kill switch | `killAtrMult=20` (≈never) | 96,473.64 | −3,526.36 | 2,584.75 | 3.76% | 0.551 | 9,168 | 745 |
| Neighbour profit | `profitPerGrid=2` | 96,380.00 | −3,620.00 | 2,275.02 | 3.82% | 0.525 | 8,748 | 675 |
| Fees half | maker=taker=0.0005 | 97,574.30 | −2,425.70 | 1,229.70 | 2.76% | 0.639 | 9,106 | 727 |
| Fees double | maker=taker=0.002 | 93,887.78 | −6,112.22 | 4,874.49 | 6.13% | 0.307 | 9,092 | 723 |
| Intrabar highFirst | `barExecution=highFirst` | 96,361.19 | −3,638.81 | 2,453.73 | 3.75% | 0.506 | 9,098 | 726 |
| Intrabar lowFirst | `barExecution=lowFirst` | 96,361.19 | −3,638.81 | 2,453.73 | 3.75% | 0.506 | 9,098 | 724 |

Readings:

- **Regime gate pays.** Removing it trades 2.3× more, loses 2.2× more, and
  doubles max drawdown (largest loser −447.84 vs −190.90). It is the only
  component with a clear positive contribution on this sample.
- **Kill switch is net-negative here, and is tail insurance, not alpha.**
  With the kill effectively disabled it *keeps* 112.44 USDT more, yet its
  largest single loss grows from −190.90 to −322.08 and its worst features
  are otherwise similar. The 1×ATR distance closes some positions that would
  have recovered by the session end. It is retained because its job is
  bounding the intraday tail (a close beyond the whole prior range plus ATR
  is exactly the bar shape the grid must not hold through), and the measured
  cost of that bound on this sample is 0.11% over three years. A reviewer
  who prefers the no-kill variant should note it still relies on the session
  close for its bound.
- **Profit neighbour is flat.** 2% vs 1.2% per grid changes the result by
  +18.81 USDT (0.02%). The default was fixed by the fee rationale in §1 before
  these runs and was **not** re-tuned to the neighbour; the flatness itself
  is evidence the outcome is not a knife-edge parameter artefact.
- **Fees scale the loss, they do not create it** (§8). At half fees the
  gross is still ≈ −1,196 USDT.
- **Intrabar path does not matter.** `highFirst`/`lowFirst` reproduce the
  main ending balance, fees and drawdown exactly (position counts differ by
  at most 2 through netting splits); the result does not rest on the
  unknown high/low ordering inside bars.

## 10. Holdout

Parameters were fixed by design rationale (§1) before the full-period runs;
no parameter was changed after seeing any slice. For the record, with the
unchanged defaults:

- Fresh-start 2025-only run (`ablations/holdout-2025.json`, 35,040 bars,
  100,000 USDT): ending **98,098.19**, PnL **−1,901.81 (−1.90%)**, fees
  1,285.32, max DD 2.03%, PF 0.499, 3,043 orders, 242 positions
  (126 W / 116 L), largest loser −190.90 (the same 2025-10-10 position).
- Continuous main run by year (equity curve): 2023: 100,000 → 99,882.79
  (−117.21); 2024: → 98,244.39 (−1,638.40 in-year); 2025: → 96,361.19
  (−1,883.20 in-year, vs −1,901.81 fresh-start; difference is warm-up/start).

The holdout agrees with the design period: the strategy loses in 2024 and
2025 alike, mildly in 2023. Nothing was re-tuned on 2025.

## 11. Independent check (`check.py`)

`python .../check.py` replays the report from the raw CSV alone (stdlib
only) and passed every check on the committed run:

- CSV: 105,211 bars, first `1672531200000`, last `1767224700000`, exactly the
  one documented 2023-03-24 gap.
- Accounting from `fills.csv` alone: recomputed ending cash 96,361.1936055 and
  fees 2,453.7254945 — exact matches to `result.json`; 0 per-fill fee
  mismatches; final BTC quantity 0.
- Every fill price lies inside its raw bar's [low, high] (0 / 2,896 outside).
- `positions.csv` realised sum −3,638.8063945 matches; max peak quantity
  0.07 ≤ 0.08; **0 positions cross a UTC midnight**.
- Arm bounds: all 795 arms' `from`/`to` equal the prior-96-bar range
  (0 mismatches). 12 of 795 arms (1.5%) have incl-current R² ≥ 0.35 — the
  latch holding through a brief flicker as designed in §2 row 11, reported
  rather than hidden.

## 12. Determinism

The main config was run twice (second run to `./reports-det`). Headline
figures are identical; `--compare` in `check.py` confirms it mechanically:
normalized `result.json` SHA-256 (with `runStarted`/`runFinished`/
`elapsedSeconds` removed) `46e7da65d2eabd3a…` in both runs, and `fills.csv`
byte-identical (`ec1ca6d8b62ab6cb…`).

## 13. Honest negatives and rejected orders

- **It loses money**, net (−3.64%) and gross (−1.19%), PF 0.51, in the design
  period and in the untouched 2025 holdout. Avg loser (−22.93) is 2.5× avg
  winner (+9.24): dipped buys closed by session/kill at market lose more than
  target exits make. Only 232/724 positions exit by grid take-profit.
- **Rejected orders: 3,083 of 9,098 submitted (33.9%)**, all
  `post-only order would have crossed the book` — levels at/above the market
  when the snapshot arms are refused and drop out of that arm (the grid never
  reprices). A further 3,119 orders are cancelled on disarm/session/kill.
  There are no other rejection reasons and no faulted strategies.
- **The kill switch costs money on this sample** (§9): −112.44 USDT versus
  no-kill, in exchange for capping the largest loss at −190.90 instead of
  −322.08. Session-end market closes (349) likewise override the grid thesis
  daily by design.
- **Daily-loss and exposure gates never bind** at these sizes: worst realised
  day −190.90 vs a ≈2,000 limit (2% of free balance); maximum possible grid
  notional ≈10,096 vs the 25,000 cap (§3). They are wired catastrophe
  backstops for parameter overrides, and are reported here as non-binding
  rather than as demonstrated protection. The cooldown (8 bars after a losing
  flat close) is likewise dominated in practice by the latch + calm-hold.
- **Latch persistence:** the chop gate is enforced when the latch sets
  (4 consecutive calm bars) and at resets, not re-checked bar-by-bar while
  armed — deliberately, because disarming mid-trade would cancel take-profit
  exits (§2 row 11). 12/795 arms therefore occur with current R² ≥ 0.35.

## 14. Validator and tests

```
$ documents validate --document .../strategy.json
INFO CONTEXT_SKIPPED: Instrument and data checks were skipped: no catalog or cache was supplied.
Chop-Bounded Session Grid with Hard Kill Switch: valid (0 warnings)

$ documents validate --document .../strategy.json --catalog ./catalog --json
{ "name": "Chop-Bounded Session Grid with Hard Kill Switch", "valid": true,
  "stoppedAt": "context", "findings": [] }
```

`dotnet test tests/Bytex.Cli.Tests --filter "FullyQualifiedName~ShippedArtifactsTests|FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests"`
→ **47 passed, 0 failed** with this folder in place (the shipped-example
tests load `strategy.json`, every `ablations/*.json` config, and validate the
saved `result.json` shape).

## 15. Limitations

- Bar backtest with `ohlcPath` matching: maker limits fill at their price when
  the bar path reaches it; no book depth, queue position, spread or slippage
  is modelled for the market closes. The highFirst/lowFirst runs (§9) bound
  the intrabar-ordering assumption only.
- Fixed `sizePerLevel` in base units: USDT notional per level grows with the
  BTC price (≈165 USDT at the window low, ≈1,262 at the window high), so
  percentage returns are roughly size-invariant but USDT-denominated risk
  gates are not; the exposure cap is the binding-in-principle guard.
- The kill distance uses the *rolling* prior-96 range, while grid bounds are
  the snapshot at arm; after a long arm the two can differ. This is the
  documented node semantics, not a frozen-range kill.
- One exchange gap in the data (2023-03-24, §6) and Binance's usual
  possibility of revised history (§6 hash) bound exact reproducibility to
  the pinned hash.
- Spot, long-only, single instrument. Shorting, multi-instrument netting and
  live execution realities (the document is backtest-validated only) are out
  of scope; `modes.live.allowAiAnnotationConditions` is false and no live
  rules are claimed.

## 16. AI disclosure

Yes — AI assistance was used to draft the strategy document, scripts and this
README. Everything reported was actually run: the Binance fetch, catalog
build, both validations, the main backtest twice, all seven ablation runs,
the 2025 holdout run, `check.py`, and the test suite above were executed
locally at the pinned engine commit, and every number in this README is taken
from those engine outputs.
