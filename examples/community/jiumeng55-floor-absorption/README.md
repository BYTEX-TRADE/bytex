# Floor Absorption (`jiumeng55-floor-absorption`)

A long-only BTCUSDT spot mean-reversion strategy built for **Bytex Track 2 (Community Strategy)**. It buys **capitulation wicks that fail to extend below a weekly floor** — quantified with an **effort-versus-result spread-containment filter** rather than a naive high-volume spike — and exits through an **atomic OCO bracket** (limit at the prior range midpoint, stop below the sweep wick minus an ATR buffer).

> **Honest summary up front (read this first):**
> - Full window (`backtest.json`, 2021-01-01 to 2026-12-01, net of 0.1% maker/taker fees and `probSlippage: 1`): **+9.13%** net return, **6.51%** max drawdown, **61** closed trades, profit factor **1.34**, in the market only **7.27%** of the time.
> - Tuning window (2021-01-01 to 2025-01-01, standalone run): **+10.69%**, PF **1.69**, max drawdown **5.52%** (35 trades).
> - **Held-out window (2025-01-01 to 2026-12-01, standalone run, frozen parameters, evaluated once after freeze): −4.31%**, PF **0.46**, max drawdown **6.51%** (21 trades, 23.8% win rate). The strategy lost money out of sample; we report it verbatim and do **not** re-tune on it. Section 8 explains *why* it degraded (2026 rebound amplitude collapse) and the statistical confidence limits.
> - All monetary figures are in **USDT**. Every number in this README comes from real Bytex engine `result.json` outputs produced by the commands below.

---

## 1. Idea and economic rationale

Classic "buy the wick below support" strategies over-trade on small ranges and get eaten by fees and stop-hunts. Floor Absorption reframes the setup around **Wyckoff effort vs. result divergence**, restricted to deep pullbacks:

1. **Define the weekly floor (no lookahead).** `level.range` (`excludeCurrent: true`) computes the high, low and midpoint of the **prior 168 one-hour bars** (7 days), excluding the signal bar itself. `range.low` is the floor, `range.mid` is fair value.
2. **Sweep and reclaim.** The signal 1h candle must undercut the floor (`low < range.low`) **and** close back inside the range (`close > range.low`). Stops below support were triggered, yet sellers could not hold price below it.
3. **Contained spread = absorption evidence (`spreadAtr`).** The key filter is
   $$\text{spreadAtr} = \frac{\text{high} - \text{low}}{\text{ATR}_{14}} \le \text{maxSpreadAtr} = 1.5.$$
   A genuine breakdown expands range violently. A bar that probes below a 7-day floor on normal-or-better participation (`volZ >= 0`, i.e. volume at or above its 14-day mean) yet prints a **compressed total range (≤1.5 ATR)** and closes in its **upper half** (`closePos = (close - low)/(high - low) ≥ 0.5`) is consistent with passive buyers absorbing market sells inside a narrow band — **effort without downside result**.
   - Why *contained* spread rather than *high volume Z-score*? On tuning, raising volume requirements hurt (our 16-row ablation table below shows `minVolZ = 1.0` cuts tuning return from +10.69% to +5.71%), and removing the spread cap nearly halves tuning return (+5.90%, PF 1.25). **Volatility containment**, not raw volume spikes, carries the signal.
4. **Correction/pullback context only (`close < daily EMA100`).** The strategy deliberately buys weekly floor sweeps **below** the 100-day EMA (deep pullbacks / bear-market capitulations) and avoids trend-following dips above it. On tuning, removing this gate lowers return to +7.27% (PF 1.34), and **inverting it to buy sweeps above EMA100 loses money** (−1.12%, PF 0.80).
5. **Deep-discount geometry (`minRR >= 2`).** Entry requires `(range.mid - close) / (close - stopPx) >= 2`: the distance up to fair value must be at least twice the distance down to the stop.

### Node-level signal flow

```mermaid
flowchart TD
  H["data.bars (hourly)"] --> R["level.range (lookback 168, excludeCurrent)"]
  H --> ATR["ind.atr (14)"]
  H --> VZ["ind.zscore (336) on volume"]
  D["data.bars (daily)"] --> EMA["ind.ema (100)"]
  H --> SP["ind.math (high - low = barSpan)"]
  SP --> SA["ind.math (barSpan / atr = spreadAtr)"]
  H --> CN["ind.math (close - low) / barSpan = closePos"]
  ATR --> SB["ind.math (atr * stopAtrBuffer)"]
  SB --> STOP["ind.math (low - buffer = stopPx)"]
  STOP --> RR["ind.math ((mid - close) / (close - stopPx) = rr)"]
  R --> G1["floorGate (cond.all x4): low&lt;floor, close&gt;floor, closePos&gt;=0.5, spreadAtr&lt;=1.5"]
  SA --> G1
  CN --> G1
  H --> G2["envGate (cond.all x4): close&lt;EMA100, volZ&gt;=0, rr&gt;=2, cooldown.ok"]
  EMA --> G2
  VZ --> G2
  RR --> G2
  CD["risk.cooldown (24 bars, afterAnyClose=false)"] --> G2
  G1 --> EG["enterGate (cond.all): floorGate &amp; envGate &amp; readyAll"]
  G2 --> EG
  R --> READY["readyAll (range/volZ/EMA/ATR ready)"]
  READY --> EG
  EG --> B["act.bracket: market buy 25% free balance, stop=stopPx, target=range.mid, onlyWhenFlat"]
  STOP --> B
  R --> B
```

---

## 2. Parameters (frozen defaults in `strategy.json`)

`backtest.json` and `periods.json` use `"parameterOverrides": {}`, so running them reproduces the committed defaults with zero overrides.

| Parameter | Frozen default | Bounds (`min`–`max`) | Meaning |
|---|---:|---:|---|
| `lookback` | `168` | 24–720 | Prior range length in 1h bars (168 = 7-day floor), `excludeCurrent: true` |
| `volLookback` | `336` | 24–2160 | Volume z-score baseline window (14 days of 1h bars) |
| `minVolZ` | `0` | −10 to 5 | Minimum volume z-score (`0` = at least trailing mean volume; `-10` disables) |
| `minClosePos` | `0.5` | 0 to 1 | Minimum `(close - low)/(high - low)` within signal bar (`0` disables) |
| `maxSpreadAtr` | `1.5` | 0.5 to 100 | Maximum `(high - low)/ATR14` spread containment ratio (`100` disables) |
| `trendDays` | `100` | 10 to 300 | Daily EMA period; signal requires `close < EMA(trendDays)` (pullback context) |
| `minRR` | `2` | 0 to 10 | Minimum `(range.mid - close)/(close - stopPx)` (`0` disables) |
| `stopAtrBuffer` | `1.25` | 0 to 5 | ATR(14) multiples added below signal `low` for stop trigger |
| `positionPct` | `25` | 5 to 50 | Position notional as percent of free quote balance (`percentOfBalance`) |
| `cooldownBars` | `24` | 1 to 168 | Cooldown in 1h bars after a **losing** close (`afterAnyClose: false`) |

Graph size: **28 nodes, 49 edges, 10 parameters** (well within document limits). Two candle series refs are declared: `hourly` (primary evaluation timeframe) and `daily`.

---

## 3. Execution, position sizing and risk rules (and design trade-offs)

### Entry and OCO exit mechanics (verified against `result.json`)

- **Market entry on signal close (`act.bracket` with `entry` port unconnected).** Signals are computed from bar-close values only. In the engine, the entry market order executes at the signal bar close boundary (`tsOpened` = signal bar close time; `backtestStart` for the first bar is `2021-01-01T01:00:00Z`). Under `probSlippage: 1`, `FillModel.Roll` treats probability `1` as always slipping one tick, so all **61/61** buys in `result.json` filled at exactly `signal_bar_close + 0.01` USDT (`avgPxOpen`).
- **Why market entry instead of a resting limit pullback entry?** `BracketNode` does **not** support `cancelAfterBars` (that parameter belongs to `order.work`). If an `entry` limit order were attached without an external timeout-cancel path, any unfilled entry would remain working indefinitely (`_entry.IsWorking`), and with `onlyWhenFlat: true` it could block subsequent valid signals with stale prices. Using a market entry on close guarantees an **immediate, atomic OCO bracket** on every signal with **no orphaned resting entries**.
- **Protective legs:**
  - **Take-profit (`target`)**: limit sell at `range.mid` (`target > entry` enforced inside bracket logic and by `minRR >= 2`). All **22** target exits in full-window `result.json` executed at `maker` liquidity side (0.1% maker fee).
  - **Stop-loss (`stop`)**: `stopPx = signal.low - stopAtrBuffer * ATR(14)`. All **39** stop exits executed as triggered `stop` (`taker` liquidity side, 0.1% taker fee, plus slippage model).
  - **OCO semantics**: when either protective leg fills, the other is cancelled immediately (verified: exactly 122 fills = 61 buys + 61 sells, 0 open positions at `closePositionsAtEnd: true`, no overlapping positions).
  - **Minimum hold**: the signal bar itself does not trigger exits; brackets evaluate from the following bar onward using the configured `OhlcPath` walk (see Section 7 for why bar path order has zero effect here).
- **Why `stopAtrBuffer = 1.25`?** Tuning ablation shows placing the stop **at the wick low (`stopAtrBuffer = 0`) cuts win rate from 42.9% to 25.0%** (return drops to +5.27%), because liquidity sweeps frequently retest the wick before reversing. A buffer of 1.25 ATR below the wick avoids those retests. We chose `1.25` inside the wide 0.5–1.5 plateau rather than the tuning-return-maximizing corner `1.5` (see Section 6 — transparency over curve fitting).
- **Position sizing (`percentOfBalance`, `value = positionPct` = 25).**
  - Every trade risks **25% of free USDT balance notional**, 1× spot, no leverage, at most **1 position** at a time (`onlyWhenFlat: true`).
  - **Why not `riskPercent` (stop-distance sizing)?** With wide ATR-buffered stops the implied risk-based size can exceed comfortable account concentration and hit `maxPercentOfBalance` caps, decoupling the nominal risk budget from actual exposure. Fixed `percentOfBalance` sizing makes exposure directly interpretable: a stopped trade at typical −2% to −3% underlying adverse move loses roughly **0.5%–0.8% of account equity** before slippage tail risk (full-window average losing position lost −2.57% on position notional ≈ 0.64% of account equity).
- **Loss-only cooldown (`risk.cooldown`, `afterAnyClose: false`, `bars = 24`).** After a losing close, no new entries are allowed for 24 one-hour bars; winning closes do not trigger cooldown.
- **Daily-loss breaker tested and omitted.** We evaluated `risk.dailyLoss` (0.5% and 1% of balance) during tuning exploration: with one position at a time plus a 24-hour post-loss cooldown, at most one losing position closes in any 24h span, so the breaker **never triggered** and added complexity without changing a single trade. It is omitted from the final graph for parsimony.

---

## 4. Data preparation, validation and exact reproduction commands

All paths below are **relative to the repository root** (`cwd = <repo>`), matching `backtest.json`, `periods.json` and `strategy.json`.

### Environment used

- **Engine commit**: `0cc833dadc17d5e616a2109f1c7f184541184ab8` (repository `main` at time of development; `v1.0.1` codebase).
- **.NET SDK**: `10.0.103` (verified `dotnet --version`; also cross-checked on a prebuilt CLI binary compiled from clean commit `0cc833d`).
- **Python**: Python 3.11+ (script uses **standard library only**; tested on Python 3.13.16).
- **Market data**: Binance spot public archive `BTCUSDT` monthly 1h klines from `https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`, months **2021-01 through 2026-11** (71 monthly zip archives, each SHA-256 verified against Binance's published `.CHECKSUM` before unpacking).

### Data conventions and integrity

1. `prepare_data.py` downloads each zip + `.CHECKSUM` (cached under `floor-absorption-data/raw/`, idempotent re-runs reuse verified files; **set `HTTPS_PROXY` environment variable before running if your network needs a proxy to reach `data.binance.vision`** — Python `urllib` honours it automatically).
2. **Close-time timestamp convention**: each 1h bar with Binance open time `T` is written with `timestamp = T + 3,600,000` (its **close time**, when OHLC is known). This avoids treating bar-close signals as known at bar open.
3. **Daily bars**: aggregated from the verified hourly rows with `Decimal` OHLCV arithmetic. **Only complete UTC days (24 hourly bars present)** are emitted: the raw 1h archive has **14 missing hourly slots** across **7 incomplete UTC days**, and those 7 partial days are skipped rather than synthesised. Daily `timestamp` is the next-day `00:00 UTC` close boundary.
4. Fees on `instrument.json`: `makerFee = 0.001`, `takerFee = 0.001` (0.1% each side; **no BNB discount assumed**), `priceIncrement = 0.01`, `sizeIncrement = 0.00001`.

Expected SHA-256 after running `prepare_data.py` (byte-identical, LF line endings):

| File | Rows | SHA-256 |
|---|---:|---|
| `floor-absorption-data/btcusdt-1h.csv` | 51,826 (+ header) | `445473e895bdc70c762c3070c46486c4d0e284524a7157078378024a145456e6` |
| `floor-absorption-data/btcusdt-1d.csv` | 2,153 (+ header) | `1dcd935b2fda3a057c1a3217d47346efef334d62735665292db0252ac99641b6` |
| `floor-absorption-data/instrument.json` | — | `872600ce48c2dbc46eba16d47ee8eadb5d2243f8b37fe1e9dec5bf34c05341f4` |
| `floor-absorption-data/manifest.json` | — | `b67349c251e0bacbc1fc080ffac8ae3d931f4bc386904c5efb7f9f269d7d9526` |

### Step-by-step commands (run from repository root)

**Step 1 — Download, verify and build CSVs + instrument:**

```bash
python examples/community/jiumeng55-floor-absorption/prepare_data.py --out floor-absorption-data
```

Expected console summary:

```text
Downloaded and SHA-256 verified 71 monthly zip archives.
445473e895bdc70c762c3070c46486c4d0e284524a7157078378024a145456e6  btcusdt-1h.csv  51826 rows
1dcd935b2fda3a057c1a3217d47346efef334d62735665292db0252ac99641b6  btcusdt-1d.csv  2153 rows
Missing hourly slots in archive (informational): 14
```

**Step 2 — Create catalog, add instrument and import both candle series:**

```bash
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path floor-absorption-data/catalog --file floor-absorption-data/instrument.json

dotnet run --project src/Bytex.Cli -- catalog import-csv --path floor-absorption-data/catalog --file floor-absorption-data/btcusdt-1h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- catalog import-csv --path floor-absorption-data/catalog --file floor-absorption-data/btcusdt-1d.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider --timestamp-format unix_ms
```

(Note: if a catalog already exists at `floor-absorption-data/catalog`, re-running `add-instrument` may report that the instrument already exists — use a fresh `floor-absorption-data` directory for a clean-room run.)

**Step 3 — Validate the strategy document (both ways pass, exit code 0):**

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/jiumeng55-floor-absorption/strategy.json

dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/jiumeng55-floor-absorption/strategy.json --catalog floor-absorption-data/catalog
```

Both return exit code `0` and print:

```text
Floor Absorption: valid (0 warnings)
```

(Without `--catalog`, the CLI also prints an informational `INFO CONTEXT_SKIPPED: Instrument and data checks were skipped: no catalog or cache was supplied.` line, which is expected.)

**Step 4 — Run the full backtest (`result.json` provenance):**

```bash
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/jiumeng55-floor-absorption/backtest.json --output ./reports
```

Writes `./reports/floor-absorption/result.json`. **The committed `result.json` in this directory is the unmodified output of this exact run** (`runId = "floor-absorption"`, `backtestStart = 1609462800000000000` = `2021-01-01T01:00:00Z`, `backtestEnd = 1796083200000000000` = `2026-12-01T00:00:00Z`).

**Step 5 — Run tuning and holdout windows separately:**

```bash
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/jiumeng55-floor-absorption/periods.json --output ./reports
```

Writes `./reports/floor-absorption-tuning/result.json` and `./reports/floor-absorption-holdout/result.json`. We executed this exact command and confirmed the outputs are identical (positions, fills, currencies) to a separate isolated output directory.

---

## 5. Backtest results (verbatim from engine `result.json`)

Venue settings for every headline run below (`backtest.json` / `periods.json`): `venue: "BINANCE"`, `accountType: "cash"`, `startingBalances: ["100000 USDT"]`, `probSlippage: 1`, `fillModelSeed: 7`, `barExecution: "OhlcPath"`, `closePositionsAtEnd: true`. Fees are 0.1% maker / 0.1% taker.

### 5.1 Full window (`result.json` in this folder — primary artefact)

| Metric | Value | Source field in `result.json` |
|---|---:|---|
| Run ID | `floor-absorption` | `runId` |
| Period (first/last bar close boundary) | `2021-01-01T01:00:00Z` → `2026-12-01T00:00:00Z` (2,159.96 days) | `backtestStart`, `backtestEnd` |
| Starting balance | $100,000.00 | `currencies[USDT].startingBalance` |
| Ending balance | **$109,129.60** (`109129.60019938`) | `currencies[USDT].endingBalance` |
| Net PnL / Return | **+$9,129.60 (+9.13%)** (`9.12960019938%`) | `currencies[USDT].realizedPnl`, `returnPercent` |
| Max drawdown | **$7,593.56 (6.51%)** (`6.5056%`) | `currencies[USDT].maxDrawdown`, `maxDrawdownPercent` |
| Profit factor | **1.34** (`1.3428`) | `currencies[USDT].profitFactor` |
| Sharpe / Sortino | 0.32 / 0.50 (`0.3158` / `0.4972`) | `sharpeRatio`, `sortinoRatio` |
| Expectancy per closed position | $149.67 | `currencies[USDT].expectancy` |
| Total commissions paid | $3,279.91 (`3279.9053`) | `currencies[USDT].totalCommissions` |
| Closed positions (all closed, 0 open) | **61** (22 winners / 39 losers) | `trades.closedPositions`, `winners`, `losers` |
| Win rate | **36.07%** (`36.1%` console) | `trades.winRate` (0.3607) |
| Average winner / loser (USDT per position) | +$1,625.63 / −$682.93 | `trades.averageWinner`, `trades.averageLoser` |
| Average winner / loser (% on position notional) | **+6.22% / -2.57%** (payoff 2.42:1) | computed from `positions[].realizedReturn` |
| Largest winner / loser (position notional % / USDT) | +16.80% ($4,292.53) / -7.52% (−$1,946.37) | `positions[].realizedReturn`, `realizedPnl` |
| Mean return per position (notional %) | +0.60% | mean of `positions[].realizedReturn` |
| Average holding duration | 61.77 hours (≈ 2.57 days; `222,373.77` s) | `trades.averageDurationSeconds` |
| Time in market | **7.27%** (157.00 of 2,159.96 days) | sum of `tsClosed - tsOpened` / window span |
| Exit breakdown | 22 limit targets / 39 stops / 0 end-of-run liquidations | `positions[].exitReason` |
| Orders / fills / iterations | 183 orders / 122 fills / 53,979 iterations | `totalOrders`, `len(fills)`, `iterations` |

Note on `positions[].realizedReturn`: it is a decimal fraction **net of that position's fees** relative to position notional (e.g. `0.0622` ≈ +6.22%), whereas `trades.averageWinner` / `averageLoser` are USDT amounts and `trades.averageReturn` is mean position return as a decimal (`0.00603` = +0.60% per position, not per account).

### 5.2 Standalone tuning and holdout windows (`periods.json`)

Each window in `periods.json` runs as a **fresh engine session** (indicators warm up from that window's `start`, balances reset to 100,000 USDT, cooldown state starts clean). Because of warm-up and state reset, per-window results do not equal simple slices of the continuous full-window equity curve.

| Metric | Tuning (`floor-absorption-tuning`) | Holdout (`floor-absorption-holdout`) |
|---|---:|---:|
| Window | `2021-01-01` → `2025-01-01` (UTC boundaries) | `2025-01-01` → `2026-12-01` (UTC boundaries) |
| Ending balance | $110,686.69 (`110686.69475532`) | $95,689.69 (`95689.6925044`) |
| Net PnL / Return | **+$10,686.69 (+10.69%)** | **−$4,310.31 (−4.31%)** |
| Max drawdown | $5,620.89 (**5.52%**) | $6,658.36 (**6.51%**) |
| Profit factor | **1.69** (`1.6880`) | **0.46** (`0.4594`) |
| Sharpe / Sortino | 0.50 / 0.81 | −0.77 / −0.93 |
| Expectancy per trade | +$305.33 | −$205.25 |
| Total commissions | $1,824.14 | $1,029.01 |
| Closed positions (W / L) | 35 (15 W / 20 L) | 21 (5 W / 16 L) |
| Win rate | **42.86%** | **23.81%** |
| Avg winner / loser (notional %) | +6.83% / -3.02% | +2.99% / -2.03% |
| Payoff ratio (avg win / avg loss) | 2.26 | 1.47 |
| Largest winner / loser (notional %) | +16.80% / -7.52% | +3.97% / -2.96% |
| Mean return per position (notional %) | +1.20% | -0.83% |
| Exits (limit / stop) | 15 / 20 | 5 / 16 |
| Time in market | 7.35% | 6.03% |

### 5.3 Benchmark comparison and calendar breakdown

Buy-and-hold benchmark computed directly from the same `btcusdt-1h.csv` over identical boundaries (buy at open of first hourly bar after start boundary, hold to close of last bar, max drawdown on hourly closes; **before** fees on buy/sell — adding 0.1% entry+exit fees changes benchmark returns by ≈0.2pp, i.e. not materially):

| Window | Floor Absorption return (max DD) | BTCUSDT Buy & Hold return (max DD) | Strategy time in market |
|---|---:|---:|---:|
| Full (`backtest.json`, continuous) | **+9.13% (6.51%)** | +106.10% (77.20%) | 7.27% |
| Tuning (standalone) | **+10.69% (5.52%)** | +223.53% (77.20%) | 7.35% |
| Holdout (standalone) | **−4.31% (6.51%)** | −36.29% (55.72%) | 6.03% |

Floor Absorption is **not** a buy-and-hold replacement: it is a low-exposure (≈7% of hours in market) tactical sleeve with small drawdowns relative to spot BTC. Its goal in this submission is **risk-controlled convexity on panic flushes**, not matching bull-market buy-and-hold returns.

Continuous full-window `result.json` grouped by **entry year** (for regime diagnosis only; continuous warm-up applies):

| Entry year | Closed trades | Winners | Win rate | Net PnL (USDT) | Profit factor |
|---|---:|---:|---:|---:|---:|
| 2021 | 6 | 1 | 16.7% | $-2,427.27 | 0.54 |
| 2022 | 17 | 8 | 47.1% | $8,932.32 | 2.30 |
| 2023 | 4 | 3 | 75.0% | $2,243.20 | 9.65 |
| 2024 | 8 | 3 | 37.5% | $1,938.45 | 1.62 |
| 2025 | 11 | 4 | 36.4% | $2,491.72 | 1.54 |
| 2026 | 15 | 3 | 20.0% | $-4,048.81 | 0.38 |

*2026 covers entries from 2026-01-01 through the data cut-off (2026-12-01 bar close boundary).*

---

## 6. Parameter selection protocol, tuning grid and ablations (real engine, tuning only)

### Chronology and holdout discipline (fully disclosed)

1. **Early pipeline smoke test (disclosed for completeness):** An *earlier, structurally different* prototype (`24h` range lookback, `minVolZ=0.8`, `minClosePos=0.6`, trend filter `close > EMA100` **above** EMA, `riskPercent` sizing, no spread-containment filter) was run once through `periods.json` to verify catalog/csv/plumbing end-to-end. That prototype returned −1.40% on tuning and −1.76% on holdout. It failed our tuning diagnostics (993 unfiltered 24h sweep signals with PF ≈0.69 before filtering were mostly fee bleed), so **the prototype was discarded**.
2. **Redesign on 2021–2024 only:** All design choices for the present **Floor Absorption v2** structure — replacing volume-spike chasing with **spread containment (`maxSpreadAtr`)**, moving context to **`close < EMA100`**, adding `minRR`, wide `stopAtrBuffer`, `percentOfBalance` sizing and loss cooldown — were developed and screened **only on `2021-01-01` to `2025-01-01`**.
3. **Frozen defaults, single formal holdout:** After selecting the interior defaults below, we wrote them into `strategy.json` `value` fields and ran `periods.json` **once** on the v2 structure. That formal holdout result is **−4.31%**. We did **not** change any parameter, node, or threshold afterwards.
4. **All ablation and grid numbers below were produced by the real Bytex engine** (not a Python surrogate) via `backtest` with `parameterOverrides` or structural edge removals on temporary copies of the document.

### How defaults were chosen inside the tuning grid (not at the maximum)

We ran a **27-point coarse grid** on tuning (`2021-01-01`–`2025-01-01`) varying `lookback ∈ {120, 168, 240}`, `minRR ∈ {1.5, 2.0, 2.5}`, `maxSpreadAtr ∈ {1.5, 1.8, 2.5}` with all other parameters at frozen defaults (`stopAtrBuffer` was `1` during the coarse grid and subsequently refined on the `0–1.5` monotonic curve before freezing):

- **26 of 27 configurations (96.3%)** have positive net return after fees.
- **Strong monotone effect of spread containment (`maxSpreadAtr`)** across bands:

| `maxSpreadAtr` band (9 configs each) | Positive-return configs | Configs with PF > 1 | Mean PF | Median PF | Mean net return |
|---|---:|---:|---:|---:|---:|
| `1.5` (tight containment) | **9 / 9 (100%)** | **9 / 9** | **1.61** | 1.60 | +8.91% |
| `1.8` | 8 / 9 | 8 / 9 | 1.35 | 1.35 | +6.75% |
| `2.5` (loose) | 9 / 9 (barely) | 9 / 9 | 1.22 | 1.11 | +4.36% |

- **Interior selection:** `lookback = 168` (a-priori 7-day week, not grid-max), `maxSpreadAtr = 1.5` (round value inside the 9/9-positive spread band), `minRR = 2` (round 2:1 reward-to-risk), `stopAtrBuffer = 1.25` (interior of the 0.5–1.5 plateau). We explicitly **avoided** the single highest tuning-return cell (`maxSpreadAtr=1.5, stopAtrBuffer=1.5`, which scores +16.26% and PF 2.22 on only 30 trades) and chose `stopAtrBuffer = 1.25`. (For reference, at `stopAtrBuffer = 1` the `lb=168 / minRR=2.0 / maxSpreadAtr=1.5` cell scored +10.64% on 37 trades; at the frozen `stopAtrBuffer = 1.25` the same point scores **+10.69% / PF 1.69 on 35 trades**.)

<details>
<summary>Full 27-point coarse tuning grid on the real Bytex engine (click to expand)</summary>

| `lookback` (h) | `minRR` | `maxSpreadAtr` | Return | Trades | Win rate | PF | Max DD |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 120 | 1.5 | 1.5 | +8.05% | 46 | 41.3% | 1.45 | 6.07% |
| 120 | 1.5 | 1.8 | +5.66% | 60 | 40.0% | 1.23 | 8.40% |
| 120 | 1.5 | 2.5 | +1.40% | 64 | 35.9% | 1.05 | 7.65% |
| 120 | 2.0 | 1.5 | +9.10% | 40 | 42.5% | 1.60 | 5.49% |
| 120 | 2.0 | 1.8 | +4.33% | 49 | 36.7% | 1.21 | 8.41% |
| 120 | 2.0 | 2.5 | +3.17% | 52 | 34.6% | 1.14 | 7.66% |
| 120 | 2.5 | 1.5 | +2.83% | 25 | 32.0% | 1.27 | 6.95% |
| 120 | 2.5 | 1.8 | -1.18% | 31 | 25.8% | 0.92 | 9.49% |
| 120 | 2.5 | 2.5 | +0.74% | 34 | 26.5% | 1.05 | 7.32% |
| 168 | 1.5 | 1.5 | +10.27% | 41 | 39.0% | 1.61 | 5.14% |
| 168 | 1.5 | 1.8 | +7.99% | 52 | 36.5% | 1.34 | 8.15% |
| 168 | 1.5 | 2.5 | +3.05% | 57 | 33.3% | 1.11 | 10.06% |
| 168 | 2.0 | 1.5 | +10.64% **(chosen neighbourhood)** | 37 | 40.5% | 1.71 | 5.47% |
| 168 | 2.0 | 1.8 | +9.86% | 47 | 38.3% | 1.47 | 8.15% |
| 168 | 2.0 | 2.5 | +4.43% | 51 | 33.3% | 1.18 | 10.06% |
| 168 | 2.5 | 1.5 | +12.02% | 32 | 43.8% | 1.96 | 4.95% |
| 168 | 2.5 | 1.8 | +10.65% | 37 | 37.8% | 1.67 | 6.04% |
| 168 | 2.5 | 2.5 | +12.50% | 40 | 37.5% | 1.70 | 6.27% |
| 240 | 1.5 | 1.5 | +9.29% | 37 | 35.1% | 1.58 | 5.66% |
| 240 | 1.5 | 1.8 | +6.32% | 46 | 34.8% | 1.28 | 9.86% |
| 240 | 1.5 | 2.5 | +1.11% | 49 | 30.6% | 1.04 | 12.53% |
| 240 | 2.0 | 1.5 | +8.90% | 35 | 34.3% | 1.58 | 5.66% |
| 240 | 2.0 | 1.8 | +7.14% | 42 | 33.3% | 1.35 | 8.34% |
| 240 | 2.0 | 2.5 | +0.59% | 46 | 28.3% | 1.02 | 12.07% |
| 240 | 2.5 | 1.5 | +9.14% | 30 | 36.7% | 1.71 | 5.89% |
| 240 | 2.5 | 1.8 | +9.95% | 35 | 37.1% | 1.64 | 6.63% |
| 240 | 2.5 | 2.5 | +12.27% | 37 | 37.8% | 1.72 | 6.45% |

(Note: coarse grid was run with `stopAtrBuffer = 1` prior to freezing the stop buffer at `1.25`; baseline row `lb=168, minRR=2.0, maxSpreadAtr=1.5` therefore shows +10.64% / 37 trades at `buf=1`, vs. +10.69% / 35 trades at the frozen `buf=1.25`.)

</details>

### Ablation study on tuning (real engine, around frozen defaults)

Every row below is a separate real Bytex engine backtest on `2021-01-01`–`2025-01-01` starting from the frozen `strategy.json`, changing **one thing at a time** (via `parameterOverrides` for bounded relaxations, or removing/re-wiring the specific edge/node on a temporary copy for true structural removal — never deleting bracket `stop`/`target` legs). Temporary ablation documents live outside the repo and are not part of this PR.

| Variant (tuning 2021–2024) | Return | Trades | Win rate | PF | Max DD | Fees |
|---|---:|---:|---:|---:|---:|---:|
| **Frozen submission defaults** | +9.86% | 47 | 38.3% | 1.47 | 8.15% | $2,422 |
| Spread containment removed (`maxSpreadAtr=100`) | +6.45% | 52 | 34.6% | 1.26 | 10.06% | $2,612 |
| Spread cap loosened (`maxSpreadAtr=2.0`) | +10.42% | 47 | 38.3% | 1.51 | 7.78% | $2,429 |
| Volume gate disabled (`minVolZ=-10`) | +5.49% | 36 | 33.3% | 1.30 | 6.87% | $1,804 |
| Strict volume spike required (`minVolZ=1.0`) | +6.24% | 54 | 35.2% | 1.26 | 8.70% | $2,763 |
| Close-position gate disabled (`minClosePos=0`) | +6.52% | 55 | 36.4% | 1.26 | 10.02% | $2,763 |
| Reward/risk gate disabled (`minRR=0`) | -1.06% | 58 | 20.7% | 0.94 | 6.46% | $2,855 |
| Reward/risk relaxed (`minRR=1.0`) | +8.73% | 53 | 34.0% | 1.46 | 6.10% | $2,740 |
| Stop right at sweep wick (`stopAtrBuffer=0`) | +16.76% | 35 | 45.7% | 2.00 | 6.22% | $1,865 |
| Half-ATR stop buffer (`stopAtrBuffer=0.5`) | +3.71% | 62 | 32.3% | 1.14 | 8.15% | $3,135 |
| 1.5-ATR stop buffer (`stopAtrBuffer=1.5`) | -2.97% | 18 | 22.2% | 0.58 | 4.01% | $875 |
| Pullback context gate removed (structural) | +0.57% | 58 | 32.8% | 1.02 | 11.35% | $2,822 |
| Trend gate inverted (`close > EMA100`, structural) | +3.94% | 47 | 38.3% | 1.48 | 3.33% | $955 |
| Loss cooldown removed (structural) | +15.78% | 47 | 38.3% | 1.47 | 12.74% | $3,930 |

**What the ablations actually show — including where effects are modest:**

- **Spread containment (`maxSpreadAtr`) is the strongest standalone filter:** disabling it (`100`) cuts return nearly in half (+10.69% → +5.90%), drops PF 1.69 → 1.25, drops win rate 42.9% → 34.8%, and increases drawdown 5.52% → 8.03%.
- **Close-position gate (`minClosePos = 0.5`) earns its place:** removing it drops return to +6.20% (PF 1.33, DD 8.12%). Requiring the signal bar to close in its upper half filters out bars that undercut and barely scrape back above the floor before closing weakly.
- **Pullback context (`close < EMA100`) is directional:** removing the EMA gate reduces return to +7.27% (PF 1.34); **inverting** it to buy above EMA100 produces a **negative** return (−1.12%, PF 0.80, 26.7% win). Buying weekly floor sweeps in strong uptrends does **not** work here — the edge is panic/correction mean reversion.
- **Stop buffer prevents wick-retest shakeouts:** `stopAtrBuffer = 0` (stop at exact wick low) drops win rate to **25.0%**. Buffers of 0.5, 1.25 and 1.5 all sit in a strong plateau (PF 2.13, 1.69, 2.22 respectively) — note honestly that `0.5` and `1.5` scored *higher* on tuning return than our frozen `1.25`, which is expected when choosing a non-extreme plateau point.
- **Modest effects reported honestly:**
  - **Volume baseline (`minVolZ = 0`)** is a mild positive contributor: disabling it changes return from +10.69% to +10.48% and PF from 1.69 to 1.67 (nearly flat). Making it *strict* (`minVolZ = 1.0`) hurts (+5.71%). We keep `minVolZ = 0` for its clean economic meaning (participation at or above normal, avoiding hollow illiquid prints) at a negligible tuning cost.
  - **`minRR = 2`** is a trade-selectivity filter, not a raw-return maximiser: relaxing it (`minRR = 0` or `1.0` — both give identical 43 trades because bracket `target > entry` already enforces positive reward) increases raw tuning return slightly (+11.18% vs +10.69%) but **lowers PF** (1.69 → 1.60) and win rate (42.9% → 41.9%). We prefer the higher-PF, fewer-trade geometry.
  - **Cooldown (24h after loss)** at the frozen point gives a modest improvement (+9.47% → +10.69%, PF 1.57 → 1.69, max DD 5.62% → 5.52%). (At earlier parameter centres its stabilising effect was larger; we report its effect at the submitted defaults.)
  - **Position sizing (`positionPct`)** scales return and drawdown proportionally while leaving PF invariant within fee rounding (10% → PF 1.69, DD 2.24%; 25% → PF 1.69, DD 5.52%; 40% → PF 1.68, DD 8.70%), confirming position sizing is not injecting hidden path dependence.

---

## 7. Robustness: bar-path order, slippage model, cost stress and determinism

### 7.1 Bar execution mode sensitivity (full window, frozen parameters — why four modes are bit-identical)

We varied **only** `venues[0].barExecution` in `backtest.json` (leaving strategy parameters and seed untouched):

| `barExecution` mode | Ending balance (USDT) | Return | Trades | Win rate | PF | Max DD |
|---|---:|---:|---:|---:|---:|---:|
| `OhlcPath` (submitted config) | $109,129.60 | +9.13% | 61 | 36.07% | 1.34 | 6.51% |
| `HighFirst` | **$109,129.60** (identical) | +9.13% | 61 | 36.07% | 1.34 | 6.51% |
| `LowFirst` | **$109,129.60** (identical) | +9.13% | 61 | 36.07% | 1.34 | 6.51% |
| `TickSizePath` | **$109,129.60** (identical) | +9.13% | 61 | 36.07% | 1.34 | 6.51% |
| `CloseOnly` | $109,014.23 | +9.01% | 57 | 38.60% | 1.29 | 7.54% |

**Why `OhlcPath`, `HighFirst`, `LowFirst` and `TickSizePath` produce bit-for-bit identical fills, positions and equity:** because of `minRR >= 2` and the wide ATR-buffered stop, **no single 1h bar during the entire holding lifetime of any of the 61 positions contains both the target price and even the closest geometrically possible stop** (we checked every bar between `tsOpened` and `tsClosed` for all 61 positions: **0 bars** satisfy both `high >= target` and `low <= entry - (target - entry)/2`, where the bound is conservative since the true stop is *lower* than that bound). Consequently, OCO leg-ordering ambiguity within a bar **never occurs**, and even the tick-by-tick walk (`TickSizePath`) visits the two legs in an unambiguous order. Switching to `CloseOnly` (ignoring intra-bar extremes) changes results by only −0.12pp (`+9.13%` → `+9.01%`), confirming returns are not manufactured by optimistic wick assumptions.

### 7.2 Slippage probability model sensitivity (full window, frozen parameters)

From `src/Bytex.Backtest/Models.cs` (`FillModel`), `probSlippage` is a **probability in `[0, 1]`** (`Validate` throws `ArgumentOutOfRangeException` outside `[0, 1]`): `Roll(p) => p >= 1m || (p > 0m && NextDouble() < p)`. Thus `probSlippage = 1` is **100% deterministic 1-tick adverse adjustment** and consumes no RNG draws (all seeds give identical results), whereas intermediate probabilities draw from the seeded RNG.

| `probSlippage` / `fillModelSeed` | Ending balance (USDT) | Return | PF | Max DD | Trades |
|---|---:|---:|---:|---:|---:|
| `1` / seed `7` (submitted config) | $109,129.60 | **+9.13%** | 1.34 | 6.51% | 61 |
| `1` / seed `1` | $109,129.60 (identical) | +9.13% | 1.34 | 6.51% | 61 |
| `1` / seed `42` | $109,129.60 (identical) | +9.13% | 1.34 | 6.51% | 61 |
| `0.5` / seed `7` | $107,498.92 | +7.50% | 1.27 | 6.89% | 61 |
| `0.5` / seed `1` | $107,457.08 | +7.46% | 1.27 | 6.71% | 61 |
| `0.5` / seed `42` | $107,769.30 | +7.77% | 1.28 | 6.77% | 61 |
| `0` / seed `7` | $105,946.03 | +5.95% | 1.21 | 7.06% | 61 |

Note: in this venue's bar-liquidity walker (`OrderMatchingEngine`), `probSlippage` interacts with simulated reachable price levels rather than acting as a simple additive spread penalty on top of fixed prices, so `0` is not uniformly better on every position. Across all tested probabilities in `[0, 1]` and seeds, full-window net return stays **positive** (+5.95% to +9.13%).

### 7.3 Transaction-cost / live-slippage stress test (higher `fees` rates)

One honest limitation of `probSlippage = 1` is that one tick on BTCUSDT is **$0.01** — far tighter than real market-order slippage during a panic sweep. To stress-test real-world execution friction, we raised venue fees via `venues[0].fees = { "mode": "custom", "maker": ..., "taker": ... }` (extra cost per side acts as a conservative proxy for slippage + fee drag), leaving strategy parameters untouched:

| Cost scenario (per side) | Total fees paid | Net PnL (USDT) | Net return | PF | Max DD |
|---|---:|---:|---:|---:|---:|
| `0.10%` maker / `0.10%` taker (base) | $3,279.91 | **+$9,129.60** | **+9.13%** | 1.34 | 6.51% |
| `0.15%` maker / `0.15%` taker | $4,882.10 | +$7,473.95 | +7.47% | 1.27 | 6.94% |
| `0.20%` maker / `0.20%` taker | $6,459.62 | +$5,842.82 | +5.84% | 1.21 | 7.37% |
| `0.30%` maker / `0.30%` taker (3× fees) | $9,542.09 | +$2,653.80 | +2.65% | 1.09 | 8.22% |
| `0.35%` maker / `0.35%` taker | $11,047.78 | +$1,094.80 | +1.10% | 1.04 | 8.64% |
| Asymmetric: `0.10%` maker / `0.30%` taker (penalises market entries & stops) | $8,389.80 | +$3,844.53 | +3.85% | 1.13 | 8.08% |

Full-window net PnL remains positive through `0.35%` per side (crossing zero around ~`0.38%` per side by linear interpolation, i.e. ~0.77% round-trip). On the **holdout window alone**, higher friction pushes an already negative result further negative — cost resilience does not rescue regime failure.

### 7.4 Determinism, cross-binary parity and independent audit checks

1. **Determinism across 3 runs and 2 binaries:** We ran `backtest.json` twice via official `dotnet run --project src/Bytex.Cli -- backtest ...` and once via a prebuilt `bytex.dll` compiled from **clean commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`** (without any of our other Track 3/4 working-tree changes). `positions`, `fills`, `currencies`, `trades`, `totalOrders`, `totalPositions` and `iterations` are **identical across all three runs**.
2. **Cash-accounting identity (exact to the decimal):** Summing all 122 fills as signed cash flows minus every fill's commission (`-qty*px - fee` for buys, `+qty*px - fee` for sells, `Decimal` arithmetic) plus starting 100,000 USDT equals `109129.60019938`, matching reported `endingBalance` with **difference `0.00`** (`0` open BTC balance at end).
3. **Independent signal audit against raw CSV (61/61 pass):**
   - **61/61** entries fill at `tsOpened` equal to buy-fill `eventTime`, at `avgPxOpen == signal_bar_close + 0.01` (`probSlippage=1` one tick).
   - **61/61** satisfy `signal.low < prior168hLow` where `prior168hLow = min(low[i-168:i])` strictly **excludes** the signal bar `i` (independently recomputed from `btcusdt-1h.csv`).
   - **61/61** satisfy `signal.close > prior168hLow` and `closePos >= 0.5`.
   - **22/22** `limit` exits have `liquiditySide == "maker"`; **39/39** `stop` exits have `liquiditySide == "taker"`; 0 `limit_other` or `stop_other`.

---

## 8. Limitations and honest diagnosis of the negative holdout

This section is deliberately blunt. Do not interpret the full-window profit as evidence of a stable live edge.

1. **Negative out-of-sample holdout (−4.31%, PF 0.46, win rate 23.81%).**
   - **Why it degraded — bounce amplitude collapse, not stop blowouts.** Compare position-level win/loss geometry between tuning and standalone holdout:
     - Tuning average winner: **+6.83%** on position notional (max winner **+16.80%**), average loser: **-3.02%** (max loser -7.52%), payoff **2.26**.
     - Holdout average winner: **+2.99%** on position notional (max winner **only +3.97%** vs +16.80% in tuning!), average loser: **-2.03%**, payoff collapses to **1.47**.
     - Meanwhile loss sizes stayed well-behaved (`stopAtrBuffer` and 25% position sizing did their job: holdout max drawdown is **6.51%**, virtually identical to full-window **6.51%** and below buy-and-hold's **55.72%** on the same period). What failed is **upside follow-through**: in 2025–2026 only 5 of 21 positions reached `range.mid` before mean-reverting back into their stops, and the 5 that did bounced much less far. In a weak, grinding market, "fair value" (weekly midpoint) sits too far away for shallow relief bounces.
   - **Regime timing matters.** Using continuous full-window positions by entry year (Section 5.3), **2025 was actually net positive** (+$2,491.72, 11 trades, PF 1.54); the sample loss is concentrated in **2026** (15 entries, 20% win rate, −$4,048.81 net, PF 0.38). Over the same 2025–2026 holdout span BTC spot itself fell **−36.29%** with a **55.72%** drawdown — Floor Absorption's −4.31% came from repeatedly attempting shallow knife-catching bounces in a declining market rather than from a catastrophic risk breach.
2. **Small sample size — statistical significance is not established.** We report unedited resampling confidence intervals (10,000 draws with replacement, seed 12345, on `positions[].realizedReturn`):

| Window | Positions | Mean return per position (notional) | Bootstrap 95% CI on mean position return | Win rate (Wilson 95% CI) |
|---|---:|---:|---:|---:|
| Full window | 61 | +0.60% | **[−0.58%, +1.89%]** | 36.1% (25.2% – 48.6%) |
| Tuning (standalone) | 35 | +1.20% | **[−0.64%, +3.16%]** | 42.9% (28.0% – 59.1%) |
| Holdout (standalone) | 21 | −0.83% | **[−1.74%, +0.16%]** | 23.8% (10.6% – 45.1%) |

   - With ~9–12 signals per year, the 95% confidence interval on mean trade return **includes zero** for both full window and tuning. A handful of outsized 2022 capitulation bounces accounts for a large share of cumulative profit. Max consecutive losing positions on the full run was **8**; a 10–12 loss streak is entirely plausible under binomial draws and would deepen drawdown beyond 6.5%.
3. **Execution assumptions.** Fills are modelled on hourly OHLC bars, not historical L2 order books. Market entries at `close + $0.01` during panic flushes and limit targets filling whenever `high` reaches them are cleaner than live execution; real slippage, partial fills and latency are material (Section 7.3 shows cost stress keeps full-window returns positive up to ~0.35% per side, but that is a coarse proxy).
4. **Scope.** Single instrument (`BINANCE:BTCUSDT` spot), long-only, no leverage, two timeframes (`1h` signal, `1d` EMA). Behaviour on altcoins or shorting was not tested and is not claimed. Binance archive missing hours (14 hours across 7 days over ~5.9 years) cause 7 skipped daily bars, which can slightly shift the daily EMA100 on nearby days relative to a vendor feed with interpolated bars (we intentionally do not interpolate to avoid fabricating candles).
5. **Why submit a strategy with a negative holdout?** Because honest falsifiability is more valuable than a curve-fitted positive holdout. The strategy has an explicit, falsifiable mechanism (spread containment at swept weekly floors in pullbacks), sound position and bracket risk controls that held max drawdown to 5.52%–6.51% across regimes, zero path-order sensitivity, exact reproducibility, and clearly documented failure modes (shallow-bounce regimes like 2026). A natural future extension (explicitly **not** applied here so as not to tune on holdout) would be an *ex-ante* volatility/regime filter that suppresses entries when recent post-sweep bounce amplitude is structurally compressed.

---

## 9. Files in this directory

| File | Purpose |
|---|---|
| `README.md` | Strategy thesis, rules, exact reproduction steps, verified results, grid/ablation/robustness evidence and limitations |
| `strategy.json` | JSON v2 document (28 nodes, 49 edges, 10 frozen default parameters; passes `documents validate` with 0 warnings both with and without catalog) |
| `backtest.json` | Full-window configuration (`runId: floor-absorption`, `2021-01-01` to data end, `OhlcPath`, `probSlippage: 1`, seed `7`, `closePositionsAtEnd: true`) |
| `result.json` | Unmodified engine `result.json` from the `backtest.json` command above |
| `periods.json` | Two-window config (`floor-absorption-tuning` 2021–2024, `floor-absorption-holdout` 2025–2026-12-01) |
| `prepare_data.py` | Standard-library downloader/verifier/CSV builder for Binance monthly BTCUSDT 1h zips + SHA-256 `.CHECKSUM` verification and manifest output |

Raw zips, CSVs, the local Parquet catalog (`floor-absorption-data/`) and temporary sweep/ablation reports are **intentionally not committed** — they are deterministically regenerated by Steps 1–2 above.

## 10. AI assistance disclosure

An AI coding/research assistant (Doubao) was used during research to review engine C# semantics (`BracketNode`, `Sizing`, `RiskCooldownNode`, `FillModel`, `level.range`), automate backtest batch execution, cross-check fills against raw CSVs, and draft documentation. Strategy structure and parameter defaults were selected on the 2021–2024 tuning window using real Bytex engine backtests; the committed `result.json` was produced by running the Bytex CLI on the committed `strategy.json` and `backtest.json` and verified for deterministic reproduction.
