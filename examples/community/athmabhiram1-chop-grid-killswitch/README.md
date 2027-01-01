# Chop-Bounded Session Grid with Hard Kill Switch (BTCUSDT 15m)

A long-only `act.grid` that only arms in a dual-confirmed chop, works the prior
24-hour range level by level, flattens every UTC day at the session close, and
has a distance-based hard kill switch. It is run here over **real Binance
BTCUSDT 15m bars, 2023-01-01 to 2025-12-31 opens (105,211 bars, close-stamped
2023-01-01T00:15Z → 2026-01-01T00:00Z, §6)**, engine commit
`3019939dab7045b6fc9102ba1a93f1e6407f760e`, .NET `10.0.100`.

**Headline result (honest): it loses money** — 100,000 → **96,246.10 USDT**
(−3.75%) after 2,445.55 USDT of fees, profit factor 0.49. It loses before fees
too (−1,308.35 USDT, −1.31% gross). This entry is submitted for its
reproducibility, risk structure and measured ablations, not as a profitable
strategy, and the README says plainly where each part helps, costs, or never
binds. The dual regime gate cuts the aggregate loss and drawdown versus any
loosening of it (§9), but per position it is slightly *worse* than the loosened
variants — it trades less, it does not pick better trades. The kill switch
costs 63 USDT on this sample while capping the largest single loss; the
cooldown binds occasionally and helps slightly; the daily-loss and exposure
gates never bind at the chosen sizes.

## 1. Idea and fee rationale

Grids fail in two well-documented ways in this repository's other grid entries:
a per-level profit target smaller than the round-trip fee, and buying through
a range break that has already become a trend. The design answers both:

- **Fee hurdle first.** At the tested 0.1% per fill, a completed level round
  trip pays 0.2%. The profit target is **1.2% per grid** — six times the
  round-trip fee — so a level that takes profit keeps ≈1.0% gross of entry
  notional after fees (worked arithmetic in §8). Earlier grids at 0.1%
  (#388) per level were *below* this round-trip fee line, and at 0.6%
  (#527, #2739) were 3× the 0.2% round-trip fee — above the fee line, but
  still only half this entry's hurdle.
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
  phase `close`, last 1 bar) cancels and closes daily. With close-stamped
  bars (§6) this fires on the bar stamped 23:45 (the 23:30–23:45 bar, whose
  time-to-session-end is under one bar). A grid position never crosses a UTC
  midnight in this run (verified in §11), so the worst case per day is
  bounded by construction rather than by a stop that a gapping bar can jump.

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
| 7 | `sessionEnd` (`cond.time.session` 00:00–23:59 UTC, phase `close`, `$sessionCloseBars`=1) | True on the bar stamped 23:45 (verified semantics in §6). |
| 8 | `riskDaily` (`risk.dailyLoss`, limit `$dailyLossPct`=2, unit `percentOfBalance`), `riskExposure` (`risk.exposure`, `$maxExposureNotional`=25,000), `riskCooldown` (`risk.cooldown`, `$cooldownBars`=8, after losing closes only) | Inert predicates; their `ok` outputs are wired into `riskOk`/`riskBreach` below. Risk nodes publish `ok` only — unwired they do nothing. |
| 9 | `riskMaxPos` (`risk.maxPositions`, max 1, this instrument) | **Observation only.** Its `ok` feeds `cond.not` → `act.note` (one note per position). It deliberately does *not* gate the grid: one filled grid level is already the strategy's one net position, so gating `enable` on it would disarm the grid (cancelling its take-profit exits) the moment a level fills. |
| 10 | `dailyBreach`/`exposureBreach` (`cond.not`), `riskBreach` (`cond.any`) | A daily-loss or exposure breach counts as a kill trigger (row 12), so a stranded position is closed market rather than left without exits. |
| 11 | `gridLatch` (`flow.latch`, set=`calmHeld`, reset=`latchReset`) | Arms the *permission* to grid after 4 calm bars and holds it through brief gate flickers until a reset. An always-on `enable = chop` would be wrong here: `act.grid` with `enable=false` cancels entry **and** take-profit orders but does not close filled positions, so a one-bar ADX flicker would strand inventory without exits. Reset wins ties in `flow.latch`; `latchReset` includes the kill itself, so a kill bar cannot be reset by a simultaneous calm signal. |
| 12 | `latchReset` (`cond.any` of `killAny`, `sessionEnd`, `riskBreach`), also the trigger of `killCancel` (`act.cancel`, scope `all`) and `killClose` (`act.close`) | On any kill/session/risk-breach bar: grid disarms first (document order), then all remaining orders cancel, then the position closes at market. Rising-edge triggered, so a multi-bar breakout does not re-fire the close. |
| 13 | `enableAll` (`cond.all` of `gridLatch`, `notSessionEnd`, `riskOk`) → `grid:enable` | The grid stands only while latched-on, not on the session-close bar, and all risk predicates are ok. |
| 14 | `grid` (`act.grid`, levels `$gridLevels`=8, `profitPerGrid` `$profitPerGrid`=1.2 **percent**, `sizePerLevel` `$sizePerLevel`=0.01 BTC fixed, buy, GTC, post-only; `from=range:low`, `to=range:high`) | 8 equally spaced post-only buy limits across the range snapshot **at arm time** (never repriced while armed; `check.py` proves all 790 arm bounds equal the prior-96 range). Each fill places a reduce-only sell at entry×1.012; a completed round trip re-arms that level. There is no sizing port on `act.grid`, hence the fixed size plus the exposure gate. |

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

| | This entry | #388 quiet-market grid | #527 regime-gated vol range grid | #2739 range grid regime gate | #2134 long-only grid |
| --- | --- | --- | --- | --- | --- |
| Data | Real BTCUSDT 15m, 2023–2025, 105,211 bars | Synthetic sample catalog, 1m seed 7 | Real AVAXUSDT 1h 2025, 8,760 bars | Synthetic sample, 20,000 bars | Real OKX HYPE-USDT-SWAP 1h, 400 bars |
| Bounds | Prior-96-bar range low→high, snapshotted at arm | Close−3×ATR to close−0.5×ATR (below price only) | `level.channel` linreg ±2σ | Prior-120-bar range low→high | Fixed 57.32–72.95 range, 20 levels |
| Chop gate | ADX(14)<20 **and** linreg R²<0.35, held 4 bars, latched | ADX<20 for 10 bars | ADX + EMA(200) regime | ADX(14)<25, close inside range | None (long-only; grid enabled while price ≥ range low) |
| Hard exit | Close beyond rolling range ±1×ATR → cancel-all + market close + latch-off; plus UTC session-end flatten | Stand down at ADX>25 or daily loss, sell at market | Defensive `cond.not → act.close` on regime breakdown | Stand down at ADX≥30: cancel + close | Close below 54.454 (5% under range low) → market close; grid off below range low |
| Profit/level | 1.2% | 0.1% | 0.6% | 0.6% | 1.2% |
| Post-only | Yes | Yes | No | Yes | — |
| Reported net | −3,753.90 USDT (−3.75%), gross −1,308.35 | −186.22 on sample (10 stretches: gross +2,091.11, fees 4,865.41, net −2,774.30) | −838.72 USDT, gross +309.80 | +154.05 USDT on synthetic sample | Realised +33.80 USDT; total +46.51 (+4.65%) incl. unrealised, position still open at window end |

(#2134 row as of its current revision on the fork branch:
`ericttffhh:community-grid-mean-reversion` — a long-only fixed-range grid with
a 1.2% `profitPerGrid`, no chop gate, and a −5%-from-range-low hard stop.)

The genuinely new pieces are the **R² chop leg** (#527 uses a regression
*channel* for bounds, not R² as a gate), the **ATR-distance kill** measured
from the rolling range edge instead of an ADX stand-down threshold, and the
**UTC session-end close phase** flattening daily (`cond.time.session` close
— used by none of the four). The 1.2% hurdle matches #2134's current target
and is sized against the documented 0.1%/0.6% fee failures of #388/#527/#2739;
§9 shows it still does not rescue the gross edge on real 15m data, which is
itself a finding the synthetic-sample entries cannot make.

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

# Determinism: run the same config a second time to ./reports-det, then compare
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/athmabhiram1-chop-grid-killswitch/backtest.json \
  --output ./reports-det --document-diagnostics
python examples/community/athmabhiram1-chop-grid-killswitch/check.py \
  --compare reports-det/chop-grid-btc15m-2023-2025-main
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
only in `runId` and the one named change (parameter override, or — for
`ablation-no-session-flatten` / `ablation-no-cooldown`, where a 0 override is
below the parameters' declared minima and is validator-rejected — a variant
document in `ablations/variant-*.json` with the one node removed); run them
with the same backtest command. The 2025 slice config (§10) additionally
needs a 2025-only catalog: filter the CSV to close stamps
`>= 1735690500000` (2025-01-01T00:15Z), `fetch-instruments` into
`./catalog-slice2025`, import with the same flags, then run
`ablations/slice-2025.json`.

## 6. Data provenance

- Source: Binance public REST `GET https://data-api.binance.vision/api/v3/klines`,
  `symbol=BTCUSDT&interval=15m`, `limit=1000`, paged by `startTime`/`endTime`
  in ms (`fetch_data.py`). No key or account; data may be redistributed by
  fetch, and is **not** committed here (9.2 MB CSV; regenerate it above).
- Window by kline **open** time: 2023-01-01T00:00:00Z (`1672531200000`) to
  2025-12-31T23:45:00Z (`1767224700000`). **105,211 bars** — one gap where
  Binance published no bars: opens 2023-03-24 12:30 → 14:00 UTC (5 missing
  15m bars).
- CSV columns `timestamp,open,high,low,close,volume`; `timestamp` is the
  kline **close** time in unix ms (open + 15m), i.e. first stamp
  `1672532100000` (2023-01-01T00:15Z), last stamp `1767225600000`
  (2026-01-01T00:00Z), imported with `--timestamp-format unix_ms`.
  This matches the engine's Binance adapter, which stamps bars at close
  (`BinanceHistory`: closeTime element + 1 ms == open + 15m;
  `TimeBarAggregator` defaults to timestamp-on-close). One irregular bar:
  the 2023-03-24 12:30 bar's Binance closeTime is 12:39:41.646 (exchange
  halt); it is stamped at the regular 12:45 close to keep the 15m grid
  aligned (bar-indexed indicators see the same bar sequence either way).
- SHA-256 of the generated (close-stamped) CSV (author's fetch, 2027-01-01):
  `6390f64894417cb4e39f27885a5606709d50b380f16f0c86958190d84c7ca25f`
  (105,212 lines including header). Content check: shifting every stamp back
  by 15m reproduces the earlier open-stamped CSV byte-for-byte, SHA-256
  `d8b517ed2b6b8e734dda60599e311d7e4564c520328fe3cf9ea81521167a31bd` — the
  bar contents are unchanged, only the stamps moved. Binance can revise
  history rarely; if your regenerated hash differs, the bar count/timestamps
  above pin what was run.
- Window extremes: highest high 126,199.63; lowest low 16,499.01.
- Timestamp-convention verification: with close stamps, every one of the 790
  `grid armed` decisions has `from`/`to` exactly equal to the prior 96 bars'
  low/high excluding the decision bar (`check.py` §5, 0 mismatches), and
  session-end closes stamp at 23:45 — the bar covering 23:30–23:45, whose
  time-to-session-end (14m) is under one 15m bar so `cond.time.session`
  phase `close` fires on it — with no position ever crossing a UTC midnight.

## 7. Results (mapped to `result.json` / `summary.txt`)

Run `chop-grid-btc15m-2023-2025-main`, 105,211 iterations,
close stamps 2023-01-01T00:15:00Z → 2026-01-01T00:00:00Z,
`closePositionsAtEnd: true`.

| Figure | Value | `result.json` field |
| --- | --- | --- |
| Ending balance (USDT) | **96,246.0978709** | `currencies[USDT].endingBalance` |
| Total PnL | −3,753.9021291 (−3.7539%) | `currencies[USDT].totalPnl` / `returnPercent` |
| Realized PnL | −3,753.9021291 | `currencies[USDT].realizedPnl` |
| Commissions | 2,445.5530291 | `currencies[USDT].totalCommissions` |
| Max drawdown | 3,855.5391628 (3.8542%) | `currencies[USDT].maxDrawdown` / `maxDrawdownPercent` |
| Sharpe / Sortino | −2.4804 / −2.6355 | `currencies[USDT].sharpeRatio` / `sortinoRatio` |
| Profit factor | 0.4913 | `currencies[USDT].profitFactor` |
| Expectancy | −5.1921 USDT/trade | `currencies[USDT].expectancy` |
| Orders | 9,050 | `totalOrders` (Filled 2,885, Canceled 3,137, Rejected 3,028 in `orders`) |
| Positions | 723 closed, 0 open (398 winners / 325 losers, win rate 55.05%) | `trades.totalPositions/closedPositions/winners/losers/winRate` |
| Avg winner / loser | +9.1095 / −22.7061 USDT | `trades.averageWinner` / `averageLoser` |
| Largest winner / loser | +63.9686 / −190.9044 USDT | `trades.largestWinner` / `largestLoser` |
| Avg duration | 32,236 s ≈ 9.0 h | `trades.averageDurationSeconds` |
| Faulted strategies | none | `faultedStrategies: []` |

Three numbers checkable in a minute: `summary.txt` ending balance 96,246.10;
`fills.csv` has 2,885 rows whose cash replay reproduces the ending balance to
7 decimals (`check.py` §2); `positions.csv` `RealizedPnl` sums to −3,753.9021291.

Behaviour counts (from the `--document-diagnostics` decisions of the same run):
790 grid arms; 491 `act.close` market closes (348 stamped on the 23:45
session-end bar, 143 intraday kill closes); 543 maker sell fills
(take-profits) vs 491 taker sell fills (kill/session closes); only 232 of 723
positions ended by a grid limit take-profit (`positions.csv` ExitReason
`limit`), the other 491 by `close`. Worst realised day −190.90 USDT
(2025-10-10); 640 trading days, 302 of them down.

Per-exit-type P&L (derived from `result.json` `positions` by `exitReason`;
`close` positions split by close-bar stamp — 23:45 = session flatten, any
other stamp = intraday kill close; daily-loss/exposure breaches never fired,
§13, so no other market-close trigger is present in this run):

| Exit type | Positions | Realized PnL (USDT) | Avg / position | W / L | Largest loss |
| --- | ---: | ---: | ---: | --- | ---: |
| Limit take-profit (`exitReason=limit`) | 232 | +2,528.03 | +10.90 | 232 / 0 | +2.06 (smallest winner) |
| Session close (close bar stamped 23:45) | 348 | −2,461.97 | −7.07 | 130 / 218 | −184.52 |
| Intraday kill close (other `close` stamps) | 143 | −3,819.96 | −26.71 | 36 / 107 | −190.90 |
| **Total** | **723** | **−3,753.90** | **−5.19** | **398 / 325** | **−190.90** |

Buy-and-hold benchmark on the same window, derived from the CSV (not an engine
run): 100,000 USDT buys BTC at the first bar's open (16,541.77) paying 0.1%,
sold at the last bar's close (87,648.22) paying 0.1% → **528,800.79 USDT
(+428.80%)**. The strategy is long-biased intraday inventory in a strongly
rising market; it captures almost none of the drift, which is the honest
context for the −3.75% above.

## 8. Fee arithmetic and break-even

Fees are explicit in `backtest.json`: custom maker = taker = 0.001 (0.1%),
matching the fetched instrument's Binance spot rates. Every one of the 2,885
fills satisfies `fee = 0.001 × qty × px` exactly (`check.py` §2); implied
executed notional = 2,445.5530291 / 0.001 ≈ **2,445,553 USDT**.

Per level at 0.01 BTC and price P:

- entry notional 0.01P, entry fee 0.001·0.01P;
- take-profit at 1.012P: gross +0.012·0.01P, exit fee 0.001·0.01012P (exit
  notional 0.01·1.012P = 0.01012P), i.e. net at target =
  0.01P × (0.012 − 0.001 − 0.001012) = 0.01P × 0.009988.
- At P = 60,000: gross +7.20, fees 0.60 + 0.6072 = 1.2072, **net +5.9928 USDT**
  per completed level round trip.
- Break-even fee per side for a target exit: 0.012 = f(1 + 1.012) →
  **f\* ≈ 0.596%** — the 1.2% hurdle clears 0.1% fees six times over *for
  levels that reach their target*.

But levels usually do not reach target before the session/kill close, and the
realised mix (avg winner +9.11 vs avg loser −22.71) dominates. Adding fees
back: gross PnL = −3,753.90 + 2,445.55 = **−1,308.35 USDT (−1.31%)**, so the
sample break-even fee is **negative (≈ −0.053% per fill)**: no non-negative
fee makes this sample profitable. Halving fees to 0.05% still loses −2.57%
(§9). Fees amplify a losing gross roughly 3× in total-loss terms; they are
not its cause. Market-close slippage is separately modelled and costs
**648.25 USDT** on this run (§15) — inside the gross figure above, not
additional to it.

## 9. Ablations (one change at a time from `backtest.json`)

All on the same 105,211 bars unless stated. Configs in `ablations/`.

| Run | Change | Ending (USDT) | PnL | Fees | Max DD | PF | Orders | Positions |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Main | — | 96,246.10 | −3,753.90 | 2,445.55 | 3.85% | 0.491 | 9,050 | 723 |
| No regime gate | `adxMax=100, r2Max=1` | 91,408.08 | −8,591.92 | 5,550.54 | 8.66% | 0.516 | 20,718 | 1,677 |
| ADX only (no R² gate) | `r2Max=1` | 94,822.14 | −5,177.86 | 3,496.65 | 5.28% | 0.520 | 13,029 | 1,045 |
| R² only (no ADX gate) | `adxMax=100` | 93,741.39 | −6,258.61 | 4,194.35 | 6.30% | 0.509 | 15,449 | 1,272 |
| No kill switch | `killAtrMult=20` (≈never) | 96,309.05 | −3,690.95 | 2,594.37 | 3.92% | 0.534 | 9,136 | 744 |
| Neighbour profit | `profitPerGrid=2` | 96,266.07 | −3,733.93 | 2,271.66 | 3.92% | 0.513 | 8,711 | 677 |
| No session flatten | variant document (session nodes removed) | 95,650.54 | −4,349.46 | 1,809.77 | 4.60% | 0.483 | 5,212 | 480 |
| No cooldown | variant document (`riskCooldown` removed) | 96,165.65 | −3,834.35 | 2,476.03 | 3.94% | 0.486 | 9,116 | 732 |
| Fees half | maker=taker=0.0005 | 97,431.25 | −2,568.75 | 1,231.89 | 2.88% | 0.619 | 9,061 | 725 |
| Fees double | maker=taker=0.002 | 93,824.14 | −6,175.86 | 4,828.25 | 6.19% | 0.298 | 9,024 | 721 |
| Intrabar highFirst | `barExecution=highFirst` | 96,246.10 | −3,753.90 | 2,445.55 | 3.85% | 0.491 | 9,050 | 725 |
| Intrabar lowFirst | `barExecution=lowFirst` | 96,246.10 | −3,753.90 | 2,445.55 | 3.85% | 0.491 | 9,050 | 723 |

Readings:

- **Regime gate: both legs matter for exposure; neither leg improves
  per-trade selection.** Loosening either leg alone loses more in aggregate
  (ADX-only −5,177.86; R²-only −6,258.61) and removing both is worst
  (−8,591.92, max DD 8.66%, largest loser −447.84). But per position the dual
  gate is slightly *worse*: expectancy −5.19 USDT/trade vs −5.12 (no gate),
  −4.95 (ADX-only), −4.92 (R²-only), and PF 0.491 vs 0.509–0.520. The gate's
  measured benefit is trading less (723 vs 1,045–1,677 positions) and thereby
  cutting aggregate loss and drawdown — not picking better trades.
- **Kill switch is net-negative here, and is tail insurance, not alpha.**
  With the kill effectively disabled it *keeps* 62.95 USDT more, yet its
  largest single loss grows from −190.90 to −266.95. The 1×ATR distance
  closes some positions that would have recovered by the session end. It is
  retained because its job is bounding the intraday tail (a close beyond the
  whole prior range plus ATR is exactly the bar shape the grid must not hold
  through), and the measured cost of that bound on this sample is 0.06% over
  three years. A reviewer who prefers the no-kill variant should note it
  still relies on the session close for its bound.
- **Session flatten pays on this sample.** Removing it loses an extra
  595.56 USDT despite 635.79 USDT lower fees, holds positions across
  midnights, and its largest loser grows to −617.82 (§7 per-exit table: the
  348 session closes it replaces are net −2,461.97, while the positions it
  would have flattened instead ride to the kill/limit exits and net worse).
- **Cooldown binds, modestly.** Removing `riskCooldown` changes the result
  (732 vs 723 positions, 9,116 vs 9,050 orders) and loses 80.45 USDT more —
  so the 8-bar post-losing-close cooldown does fire and block re-arms on this
  sample, though its effect is usually dominated by the latch + calm-hold.
- **Profit neighbour is flat.** 2% vs 1.2% per grid changes the result by
  +19.97 USDT (0.02%). The default was fixed by the fee rationale in §1 before
  these runs and was **not** re-tuned to the neighbour; the flatness itself
  is evidence the outcome is not a knife-edge parameter artefact.
- **Fees scale the loss, they do not create it** (§8). At half fees the
  gross is still ≈ −1,337 USDT.
- **Intrabar path does not matter.** `highFirst`/`lowFirst` reproduce the
  main ending balance, fees and drawdown exactly (position counts differ by
  at most 2 through netting splits); the result does not rest on the
  unknown high/low ordering inside bars.

## 10. 2025 slice (not a holdout)

2025 is **not** a holdout for this entry: the main 2023–2025 run and every
§9 ablation include 2025 bars, and no parameter was selected on a
2023–2024-only sample. (A genuine out-of-sample test on 2026 data is reported
in §16.) For the record, a fresh-start 2025-only slice with the unchanged
defaults (`ablations/slice-2025.json`, 35,040 bars, 100,000 USDT) gives:
ending **97,950.99**, PnL **−2,049.01 (−2.05%)**, fees 1,289.05,
max DD 2.16%, PF 0.473, expectancy −8.61, 3,004 orders, 238 positions
(123 W / 115 L), largest loser −190.90 (the same 2025-10-10 position).

Continuous main run by year (equity curve): 2023: 100,000 → 99,873.30
(−126.70); 2024: → 98,276.50 (−1,596.80 in-year); 2025: → 96,246.10
(−2,030.40 in-year, vs −2,049.01 fresh-start slice; difference is
warm-up/start). The slice agrees with the design period: the strategy loses
in 2024 and 2025 alike, mildly in 2023.

## 11. Independent check (`check.py`)

`python .../check.py` replays the report from the raw CSV alone (stdlib
only) and passed every check on the committed run:

- CSV: SHA-256 `6390f648…25f` asserted; 105,211 bars, first close stamp
  `1672532100000`, last `1767225600000`, exactly the one documented
  2023-03-24 gap (close stamps 12:45 → 14:15).
- Accounting from `fills.csv` alone: recomputed ending cash 96,246.0978709 and
  fees 2,445.5530291 — exact matches to `result.json`; 0 per-fill fee
  mismatches; final BTC quantity 0.
- Every fill price lies inside its raw bar's [low, high] (0 / 2,885 outside).
- `positions.csv` realised sum −3,753.9021291 matches; max peak quantity
  0.07 ≤ 0.08; **0 positions cross a UTC midnight**.
- Arm bounds: all 790 arms' `from`/`to` equal the prior-96-bar range
  (0 mismatches). 9 of 790 arms (1.1%) have incl-current R² ≥ 0.35 — the
  latch holding through a brief flicker as designed in §2 row 11, reported
  rather than hidden.

## 12. Determinism

The main config was run twice (second run to `./reports-det`). Headline
figures are identical; `--compare` in `check.py` confirms it mechanically
(exact commands in §5):
normalized `result.json` SHA-256 (with `runStarted`/`runFinished`/
`elapsedSeconds` removed)
`4812b26271c78b8185822a61840c74f8a419d6095fb3938341d3af2c966fb9df` in both
runs, and `fills.csv` byte-identical
(`5e04d2e7a23ea66b9cdf87a2763e702ede968b2a4d91c541bc355f97e63bcaef`).

## 13. Honest negatives and rejected orders

- **It loses money**, net (−3.75%) and gross (−1.31%), PF 0.49, in the design
  period and in the 2025 slice (§10 — not a holdout). Avg loser (−22.71) is
  2.5× avg winner (+9.11): dipped buys closed by session/kill at market lose
  more than target exits make (§7 per-exit table). Only 232/723 positions
  exit by grid take-profit.
- **Rejected orders: 3,028 of 9,050 submitted (33.5%)** — 3,020 post-only buy
  limits (`post-only order would have crossed the book`: levels at/above the
  market when the snapshot arms are refused and drop out of that arm; the
  grid never reprices) **plus 8 post-only take-profit sells**. In all 8
  cases the sell price was already below the placing bar's close at
  placement (verified against the raw CSV), so the post-only sell would have
  crossed and was refused, leaving that level's position without a
  take-profit exit until the session/kill close. A further 3,137 orders are
  cancelled on disarm/session/kill. There are no other rejection reasons and
  no faulted strategies.
- **The kill switch costs money on this sample** (§9): −62.95 USDT versus
  no-kill, in exchange for capping the largest loss at −190.90 instead of
  −266.95. Session-end market closes (348) likewise override the grid thesis
  daily by design.
- **Daily-loss and exposure gates never bind** at these sizes: worst realised
  day −190.90 vs a ≈2,000 limit (2% of free balance); maximum possible grid
  notional ≈10,096 vs the 25,000 cap (§3). They are wired catastrophe
  backstops for parameter overrides, and are reported here as non-binding
  rather than as demonstrated protection.
- **The cooldown does bind** (§9): removing it changes the trade set
  (732 vs 723 positions) and costs 80.45 USDT on this sample. Its effect is
  small because the latch + 4-bar calm-hold usually dominates the re-arm
  timing, but it is not inert.
- **Latch persistence:** the chop gate is enforced when the latch sets
  (4 consecutive calm bars) and at resets, not re-checked bar-by-bar while
  armed — deliberately, because disarming mid-trade would cancel take-profit
  exits (§2 row 11). 9/790 arms therefore occur with current R² ≥ 0.35.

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
→ **55 passed, 0 failed** with this folder in place (47 before this
correction pass; +4 ablation configs, +2 variant documents, +2026 config and
+2026 saved result. The shipped-example tests load `strategy.json`, every
`ablations/*.json` config and variant, and validate the saved `result.json`
shapes).

## 15. Limitations

- Bar backtest with `ohlcPath` matching: maker limits fill at their price when
  the bar path reaches it; no book depth, queue position or spread is
  modelled. **Market closes are not filled at the bar close**: a plain market
  order priced from the candle close executes at a tick-rounded estimate
  halfway from the close toward the bar low (for sells) or high (for buys) —
  adverse slippage by construction (`docs/concepts/backtesting.md`, "How a
  bar is read"). On this run that modelled slippage costs **648.25 USDT**
  (quantity-weighted sum of per-unit slippage over the 491 market sells,
  478 of them non-zero; per-order `slippage` in `result.json` is per unit).
  The highFirst/lowFirst runs (§9) bound the intrabar-ordering assumption
  only.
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

## 16. 2026 out-of-sample test (locked before fetch)

Protocol: the strategy document, parameters and all §9 ablations were first
locked in commit `66aedf97334eba6011df01973740e6f84448533a` (pushed to the PR
branch). Only after that commit existed was 2026 data fetched — once — and the
locked, unchanged document run on it once. No parameter was changed after
seeing 2026, and parameters are not changed after this section either.

Data provenance (2026):

- Endpoint/window: same `fetch_data.py`, kline opens
  2026-01-01T00:00:00Z (`1767225600000`) ≤ open < 2027-01-01T00:00:00Z
  (`1798761600000`), close-stamped as in §6. Fetch command:
  `python .../fetch_data.py btcusdt-15m-2026.csv --start-ms 1767225600000 --end-ms 1798761600000`
  (endpoint `https://data-api.binance.vision/api/v3/klines`, `BTCUSDT&interval=15m`).
- **35,040 bars, no gaps, no irregular closeTimes**; first close stamp
  `1767226500000`, last `1798761600000`; window high 97,924.49, low 40,832.87.
- SHA-256 of the generated CSV: `05abf1ff1ceec5fe341cd27b97ef1f78ecbdf1235d96b9feaff96e56b52a9ebb`.
  The raw CSV is not committed (regenerate with the command above); the
  catalog is built with `fetch-instruments` into `./catalog-2026` and the
  same `import-csv` flags as §5, and the run config is
  `ablations/outofsample-2026.json` (unchanged defaults, `parameterOverrides: {}`).
  The unedited engine output is committed at `out-of-sample-2026/result.json`.
- `check.py` passes on this window too (all checks, incl. CSV hash/endpoints
  via overrides): `--csv-sha256 05abf1ff…a9ebb --expected-bars 35040
  --first-ts 1767226500000 --last-ts 1798761600000 --expected-gaps ' '`
  with `--report-dir`/`--result` pointed at the 2026 run (281 arms audited,
  0 bound mismatches, 0 latch-persistence arms).

Result (run `chop-grid-btc15m-2026-oos`, 35,040 iterations, single run):

| Figure | 2026 OOS | Design period (§7, for comparison) |
| --- | --- | --- |
| Ending balance (USDT) | 98,660.57 | 96,246.10 (3 years) |
| Total PnL | −1,339.43 (−1.34%) | −3,753.90 (−3.75%) |
| Gross PnL (PnL + fees) | −432.60 | −1,308.35 |
| Commissions | 906.83 | 2,445.55 |
| Max drawdown | 1,428.31 (1.43%) | 3,855.54 (3.85%) |
| Profit factor | 0.511 | 0.491 |
| Expectancy | −5.23 USDT/trade | −5.19 USDT/trade |
| Orders / positions | 3,216 / 256 (139 W / 117 L) | 9,050 / 723 (398 W / 325 L) |
| Largest winner / loser | +41.49 / −267.00 | +63.97 / −190.90 |
| Market-close slippage (qty-weighted) | 292.78 USDT (173/180 non-zero) | 648.25 USDT (478/491) |
| Rejected orders | 1,100 (1,097 buy limits + 3 TP sells) | 3,028 (3,020 + 8) |

Per-exit-type split for 2026, same derivation as §7: limit take-profit
76 positions **+875.68**; session close 121 positions **−494.56**; intraday
kill close 59 positions **−1,720.55** (largest loss −267.00).

Buy-and-hold on the same 2026 window (same derivation as §7): 100,000 USDT at
the first open (87,648.21) with 0.1% fees each side, sold at the last close
(49,382.95) → **56,229.59 USDT (−43.77%)**.

Honest reading: out of sample, the locked strategy loses again, at a similar
per-trade rate (expectancy −5.23 vs −5.19) and profit factor (0.51 vs 0.49).
There is no sign of a design-period edge that failed to generalise — there was
no design-period edge. The one relative bright spot is defensive: in a
−43.77% buy-and-hold year it lost −1.34%, because it holds no overnight
inventory; that is capital preservation relative to holding spot, not
profitability, and it is reported as exactly that.

## 17. AI disclosure

Yes — AI assistance was used to draft the strategy document, scripts and this
README, and to prepare this correction pass (close-stamp migration, text
corrections, new ablations, 2026 out-of-sample run). Everything reported was
actually run: the Binance fetches, catalog builds, both validations, the main
backtest twice, all ablation and sensitivity runs, the 2025 slice run, the
single locked 2026 out-of-sample run (§16, after commit `66aedf9`), `check.py`,
and the test suite above were executed locally at the pinned engine commit,
and every number in this README is taken from those engine outputs.
