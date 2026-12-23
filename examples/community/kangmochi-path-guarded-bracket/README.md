# Path-Guarded Compression Bracket (`Intrabar Path-Fragility Certificate`)

A compiled C# community strategy and **207-scenario triple-asset intrabar path-fragility certificate** for **BYTEX Engine `1.0.1`** (`0cc833d`), evaluated with identical frozen parameters across **500 closed trades on `SOLUSDT` (primary)**, **527 closed trades on `ETHUSDT` (reused cross-asset)**, and **531 closed trades on `BTCUSDT` (truly blind cross-asset validation)** — **`1,558` total closed round trips** across 5 years of 1h Binance Vision spot data (`~39–42%` active time-in-market).

## 1. Research Question & Engine-Specific Hypothesis

Bar-based backtests of resting breakout brackets routinely hide three simulator assumptions:

1. **Intrabar path ambiguity & entry-bar whipsaw bias:** A candle reports `(Open, High, Low, Close)` without stating which extreme happened first. For a long `StopLimit` breakout bracket, `HighFirst` (`Open → High → Low → Close`) fills the entry at `High` and immediately stops out at `Low` on the same bar, whereas `LowFirst` hits `Low` before entry and keeps the position alive—creating `5%–12%` equity swings solely from unstated intrabar ordering.
2. **Adaptive geometry vs naive trade-starvation:** A naive range filter that merely *skips* setups after wide candles reduces dispersion partly by starving sample size. Instead, we test an **Adaptive Causal Range-Floor Guard** that widens the stop/target bracket strictly outside recent single-bar volatility shocks (`RecentShockWindow = 8` closed bars + `24`-bar median) while scaling position quantity down via price-risk sizing (`limitCap - stopLoss`) so planned price risk per trade remains constant—preserving **500+ trades per asset** and **higher active market exposure (`~37–43%` vs `~28–33%`)** than the unguarded Control.
3. **Single-bar volume contention, partial-fill OTO lifecycle & isolated FillModel channels:** Under BYTEX's `BarVolumeShare`, one bar shares a single liquidity budget, and `SimulatedExchange` only activates OTO child exits once the parent entry is fully filled or canceled after partial fill. We also isolate BYTEX's native `FillModel` channels (`probFillOnStop`, `probSlippage`, `probFillOnLimit`) separately from symmetric fee-only stress.

**Framing & falsifiable claim:**
This submission is an **engine-robustness & risk-architecture study**, not a high-Sharpe alpha claim. Across **`SOLUSDT`**, **`ETHUSDT`**, and **blind `BTCUSDT`**, we measure:
- how much of a 500-trade bracket strategy's performance depends on intrabar ordering (`OhlcPath`, `CloseOnly`, `TickSizePath`, `HighFirst`, `LowFirst`),
- whether the Adaptive Causal Range-Floor Guard reduces per-trade dispersion (`|HF - LF| / avgTrades`) and same-bar exits across all three assets (including a truly unseen 3rd asset, `BTCUSDT`) **without** starving trade count or market exposure, and
- how the strategy degrades across capacity (`BarVolumeShare`), symmetric fee-only stress (`5–30 bps`), isolated vs combined `FillModel` slippage/strict-touch channels, and execution latency (`500–2000 ms`).

---

## 2. Dataset Provenance, Split & Protocol Disclosure

| Field | Value |
| :--- | :--- |
| **BYTEX Engine** | `v1.0.1` (commit `0cc833d`) |
| **Primary Market** | `bx-market:v2/BINANCE/SOLUSDT` (Spot, `PriceIncrement = 0.01`, `SizeIncrement = 0.001`, `MinQuantity = 0.001`) |
| **Reused Cross-Asset** | `bx-market:v2/BINANCE/ETHUSDT` (Spot, `PriceIncrement = 0.01`, `SizeIncrement = 0.0001`, `MinQuantity = 0.0001`) |
| **Blind Cross-Asset** | `bx-market:v2/BINANCE/BTCUSDT` (Spot, `PriceIncrement = 0.01`, `SizeIncrement = 0.00001`, `MinQuantity = 0.00001`) — added *after* parameters were frozen in commit `5c1f5a5`, run once with zero re-tuning |
| **Candle Series** | `1h` real bars (`bx-candle:v2/BINANCE/<SYMBOL>/hour/1/last/provider`) |
| **Source** | Official public Binance Vision monthly spot archives (`https://data.binance.vision/data/spot/monthly/klines/<SYMBOL>/1h/`), 59 months per asset (`2022-01` → `2026-11`), **43,079 verified hourly bars per asset** (`2022-01-01T01:00:00Z` → `2026-12-01T00:00:00Z`; note 1 historical exchange downtime hour in the raw archive). |
| **Cryptographic Anchor** | All **177** raw ZIP SHA-256 digests (`59 SOLUSDT + 59 ETHUSDT + 59 BTCUSDT`) are pinned in [`manifest.sha256`](./manifest.sha256). `backtest.json` intentionally omits `catalogRevision` because BYTEX `ArchiveJournal` assigns per-build GUID segment keys (`docs/migration-v2.md`), ensuring clean-machine rebuilds succeed without manual edits. |
| **Exact Chronological Split** | **Development:** `2022-01-01T00:00:00Z` → `2024-12-31T23:59:59Z` (`26,302` bars). **Holdout:** `2025-01-01T00:00:00Z` → `2026-12-01T00:00:00Z` (`16,777` bars; bars are stamped at candle close). Partition invariant `26,302 + 16,777 == 43,079` is enforced in code. |
| **Starting Balances** | `100,000.00 USDT`, `0` base asset (`Cash`, `Netting`). |
| **Baseline Fee / Fill Model** | `0.10%` (`0.001`) symmetric per fill (`PercentFeeModel`), `FillSizing = AvailableSize`, `BarVolumeShare = 0.10`, `BarExecution = TickSizePath`, `MaxBarWalkSteps = 10,000`, `FillModel(1, 1, 0, seed=42)`. |

**Honest protocol & leakage disclosure:**
- **Reused validation (`SOLUSDT Holdout` & `ETHUSDT`):** Both `SOLUSDT Holdout (2025–2026)` and `ETHUSDT` were previously run and inspected on an earlier v1 skip-gate prototype in this branch's git history (`ff9a94b`, which produced only `44` SOL trades). Although v2's Adaptive Range-Floor defaults were calibrated strictly on `SOLUSDT Development (2022–2024)` without re-tuning on Holdout or `ETHUSDT`, `SOL Holdout` and `ETHUSDT` are **reused validation splits, not blind tests**.
- **Truly unseen blind validation (`BTCUSDT`):** `BTCUSDT 1h` was never downloaded or inspected prior to freezing all strategy parameters in commit `5c1f5a5`; `PathGuardedBracketConfig.cs`, `PathGuardedBracketStrategy.cs`, `backtest.json`, and `result.json` were left completely untouched when adding `BTCUSDT` and running the 207-scenario certificate.
- **Cold-restart holdout & walk-bound spectrum:** Holdout splits are standalone cold restarts (`Full PnL != Dev + Holdout`). Across the three assets at `MaxBarWalkSteps = 10,000`, BYTEX illustrates all three tick-walk regimes: `SOLUSDT` walks 100% of bars (`BarsNotWalked = 0`), `ETHUSDT` bounds `1,686` bars (`3.9%`), and `BTCUSDT` bounds `40,573` bars (`94.2%`). All **207** scenarios are reported in full in [`certificate.csv`](./certificate.csv).

---

## 3. Strategy Rules & Risk Architecture (100% Causal, Exact `decimal`)

Implemented in [`PathGuardedBracketStrategy.cs`](./PathGuardedBracketStrategy.cs) with zero `double`/`float` arithmetic on prices, quantities, or balances, `CultureInfo.InvariantCulture` formatting, and `bar.IsRevision` filtering:

1. **Trend & Non-Blowoff Regime Filter (closed bars only):**
   - Macro uptrend: `Close > EMA(200)`.
   - Non-blowoff volatility regime: `ATR(14) / ATR(50) <= 1.35`.
2. **Venue-Native OTO/OCO `StopLimit` Bracket (`OrderFactory.BracketOrder`):**
   - `EntryTrigger = CeilToTick(max(HighestHigh(12), Close + 2 ticks))`
   - `EntryLimitCap = CeilToTick(EntryTrigger + 0.35 * ATR(14))`
   - Baseline distances: `stopDist = 1.80 * ATR(14)`, `targetDist = 5.00 * ATR(14)` (`2.78:1` planned R:R).
3. **Two Independently Toggleable Causal Guards (for 2×2 Ablation):**
   - **Guard 1 (`EnableRangeFragilityGate` — Adaptive Causal Range-Floor):** Computes `recentShockRange = max(High - Low)` over the last `8` closed bars (`RecentShockWindow`) and `recentMedianRange = median(High - Low)` over the last `24` closed bars (`ContextWindow`). Enforces `stopDist >= max(1.25 * recentShockRange, 2.00 * recentMedianRange)`. When widened beyond baseline ATR, `targetDist` scales proportionally (`5.00 / 1.80`), while price-risk sizing automatically scales quantity down. Extreme crash bars where `guardedStopDist > 15%` of trigger (`MaxGuardedStopFraction = 0.15`) are skipped (`17/1,104` setups on SOL Full; `0` on ETH Full and BTC Full).
   - **Guard 2 (`EnableVolumeBudgetCap`):** Caps order quantity at `0.04 * medianVolume(24)` (< half of BYTEX's default `0.10` `BarVolumeShare`) and skips setups if `medianVolume(24) <= 0`.
4. **Price-Risk Sizing & Partial-Fill Protection Invariant:**
   - Sizes position risk against the **price-risk bound** (`limitCap - stopLoss`, excluding commissions, gaps, and stop slippage) at `0.50%` of equity, capped at `35%` spot notional and free USDT (with fee buffer).
   - **Partial-fill OTO invariant (`OnOrderFilled` + `OnBar`):** If a resting OTO entry is partially filled (e.g., under tight `BarVolumeShare`), the strategy immediately calls `CancelOrder` on the unfilled remainder so `SimulatedExchange.HandleContingencyOnClose` activates and resizes the linked OCO Stop-Loss and Take-Profit legs to the exact filled quantity—guaranteeing **zero unprotected positions under zero-latency backtests** (under non-zero cancel latency, cancel delivery is asynchronous and untested in combination with partial fills).
   - **Entry Expiry (`6` bars)**, **Hard Time-Stop (`96` bars / 4 days)**, and **Drawdown Circuit Breaker (`25%`)** (halts new entries once triggered; does not cancel an already-resting unfilled bracket).

Custom `IPerformanceStatistic` figures ([`PathFragilityStatistics.cs`](./PathFragilityStatistics.cs)) — `CommissionDragPct`, `SameBarExitPct`, `WorstTradeReturnPct`, `NetToFeeRatio`, and `TurnoverMultiple` — attach natively via `BacktestEngineConfig.Statistics`.

---

## 4. Official CLI Baseline Results (`result.json`, `SOLUSDT` Full 2022–2026)

From the unedited [`result.json`](./result.json) produced by `bytex --plugins ... backtest --config ...`:

| Metric | Value (USDT / Units) |
| :--- | ---: |
| **Period** | `2022-01-01T01:00:00Z` → `2026-12-01T00:00:00Z` (`43,079` bars) |
| **Starting / Ending Account Value** | `100,000.00 USDT` → **`100,865.39997704 USDT`**, `0.000 SOL` |
| **Net Realized PnL** | **`+865.39997704 USDT` (`+0.87%`)** *(gross before fees: `+$17,759.19`)* |
| **Total Commissions Paid** | `16,893.79336296 USDT` (`16.89%` of starting equity) |
| **Maximum Drawdown** | `15,939.77611617 USDT` (**`13.89%`**) |
| **Orders / Fills / Closed Positions** | `3,325` orders / `1,000` fills / **`500` closed positions** (`0` open) |
| **Win Rate / Profit Factor / Expectancy** | `31.80%` (`159` W / `341` L) / `1.01` / `+1.73 USDT` |
| **Sharpe / Sortino / Time-in-Market** | `0.05` / `0.08` / **`39.73%` exposure** (`1d 10h 13m` avg hold) |
| **Trade Statistical Inference** | `t = 0.05`, 1,000-resample Bootstrap 95% CI: **`[-$65, +$66]`** per trade (not statistically distinguishable from zero) |
| **Determinism SHA-256 (`fresh1 = fresh2 = Reset`)** | `30be312dc17eb962d9933b43223d682f161bd2deaa19d136cbc2e7534a040862` |

---

## 5. Triple-Asset Path-Fragility Certificate (`207` Scenarios)

Full machine-readable output is in [`certificate.csv`](./certificate.csv). `Readme_tables_match_certificate_csv_and_result_json` in [`Tests/PathGuardedBracketTests.cs`](./Tests/PathGuardedBracketTests.cs) parses Markdown table cells by column index to verify `result.json` against CSV baseline and every reported cell across Tables 5A–5D (as well as Pareto knee semantics and halted-status classification).

### A. Primary (`SOLUSDT`), Reused Cross-Asset (`ETHUSDT`) & Blind Cross-Asset (`BTCUSDT`) 5-Mode Matrix

| Asset & Split | Buy & Hold (MaxDD) | Variant | `Ohlc` | `Tick` (`10k`) | `HighFirst` | `LowFirst` | `CloseOnly` | **Worst (All 5)** | Worst (HF/LF/Tick) | Dispersion `\|HF-LF\|` (`Disp/Tr`) | Trades / Exp% | `t`-stat (Boot 95% CI) |
| :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | :---: | :---: |
| **SOL Dev** (`22–24`) | `+10.88%` (`95.38%`) | Control | `+0.38%` | `-0.12%` | `-7.23%` | `+1.63%` | `-21.43%` | `-21.43%` | `-7.23%` | `8.86%` (`$20.15`) | `435` / `31.61%` | `-0.01` (`[-$64,+$67]`) |
| **SOL Dev** (`22–24`) | `+10.88%` (`95.38%`) | **Guarded** | `+4.71%` | **`+4.71%`** | `+4.71%` | `+4.71%` | `-15.16%` | `-15.16%` | **`+4.71%`** | **`0.00%` (`$0.00`)** | `305` / `40.19%` | `+0.37` (`[-$70,+$97]`) |
| **SOL Holdout** (`25–26`) | `-61.67%` (`78.73%`) | Control | `-16.86%` | `-17.06%` | `-21.83%` | `-16.86%` | `-10.02%` | `-21.83%` | `-21.83%` | `4.97%` (`$17.14`) | `285` / `28.92%` | `-1.62` (`[-$131,+$12]`) |
| **SOL Holdout** (`25–26`) | `-61.67%` (`78.73%`) | **Guarded** | `-4.91%` | **`-4.91%`** | `-3.32%` | `-4.46%` | `-10.16%` | **`-10.16%`** | **`-4.91%`** | **`1.14%` (`$5.91`)** | `194` / `38.08%` | `-0.53` (`[-$114,+$71]`) |
| **SOL Full** (`22–26`) | `-57.90%` (`95.38%`) | Control | `-15.04%` | `-15.67%` | `-21.89%`* | `-13.98%` | `-24.17%`* | `-24.17%` | `-21.89%` | `7.91%`* (`$11.90`) | `726` / `30.76%` | `-0.85` (`[-$71,+$31]`) |
| **SOL Full** (`22–26`) | `-57.90%` (`95.38%`) | **Guarded** | `+0.87%` | **`+0.87%`** | `+2.56%` | `+1.35%` | `-23.72%`* | `-23.72%` | **`+0.87%`** | **`1.21%` (`$2.43`)** | `500` / `39.73%` | `+0.05` (`[-$65,+$66]`) |
| **ETH Dev** (`22–24`) | `-10.29%` (`76.67%`) | Control | `-18.66%` | `-18.83%` | `-23.49%` | `-17.90%` | `-22.63%` | `-23.49%` | `-23.49%` | `5.59%` (`$12.33`) | `448` / `30.76%` | `-1.49` (`[-$99,+$14]`) |
| **ETH Dev** (`22–24`) | `-10.29%` (`76.67%`) | **Guarded** | `-9.96%` | **`-9.96%`** | `-10.17%` | `-9.98%` | `-8.04%` | **`-10.17%`** | **`-10.17%`** | **`0.19%` (`$0.57`)** | `329` / `39.54%` | `-0.82` (`[-$97,+$47]`) |
| **ETH Holdout** (`25–26`) | `-50.10%` (`69.15%`) | Control | `-14.25%` | `-14.25%` | `-21.76%` | `-13.02%` | `-24.41%`* | `-24.41%` | `-21.76%` | `8.74%` (`$30.61`) | `281` / `27.79%` | `-1.35` (`[-$120,+$21]`) |
| **ETH Holdout** (`25–26`) | `-50.10%` (`69.15%`) | **Guarded** | `-9.50%` | **`-9.50%`** | `-10.17%` | `-9.07%` | `-11.57%` | **`-11.57%`** | **`-10.17%`** | **`1.10%` (`$5.64`)** | `196` / `37.28%` | `-1.10` (`[-$135,+$35]`) |
| **ETH Full** (`22–26`) | `-55.27%` (`76.67%`) | Control | `-24.05%`* | `-23.89%`* | `-24.54%`* | `-24.11%`* | `-24.78%`* | `-24.78%` | `-24.54%` | `0.44%`* (`$0.77`) | `593` / `24.51%` | `-1.67` (`[-$86,+$8]`) |
| **ETH Full** (`22–26`) | `-55.27%` (`76.67%`) | **Guarded** | `-17.96%` | **`-17.96%`** | `-18.76%` | `-17.60%` | `-18.45%` | **`-18.76%`** | **`-18.76%`** | **`1.17%` (`$2.21`)** | `527` / `38.96%` | `-1.24` (`[-$89,+$25]`) |
| **BTC Dev** (`22–24`, blind) | `+100.38%` (`67.38%`) | Control | `-8.46%` | `-8.46%` | `-21.03%` | `-9.52%` | `-24.18%` | `-24.18%` | `-21.03%` | `11.51%` (`$24.44`) | `459` / `33.13%` | `-0.70` (`[-$67,+$35]`) |
| **BTC Dev** (`22–24`, blind) | `+100.38%` (`67.38%`) | **Guarded** | `+1.35%` | **`+1.35%`** | `-0.71%` | `+1.86%` | `-19.18%` | **`-19.18%`** | **`-0.71%`** | **`2.57%` (`$8.01`)** | `320` / `42.67%` | `+0.12` (`[-$65,+$69]`) |
| **BTC Holdout** (`25–26`, blind) | `-36.29%` (`55.72%`) | Control | `-14.69%` | `-14.69%` | `-17.87%` | `-13.33%` | `-24.75%`* | `-24.75%` | `-17.87%` | `4.54%` (`$15.67`) | `286` / `30.39%` | `-1.71` (`[-$109,+$3]`) |
| **BTC Holdout** (`25–26`, blind) | `-36.29%` (`55.72%`) | **Guarded** | `-18.33%` | **`-18.33%`** | `-17.99%` | `-16.99%` | `-23.92%`* | **`-23.92%`** | `-18.33%` | **`1.01%` (`$4.86`)** | `207` / `40.23%` | `-2.45` (`[-$161,-$20]`) |
| **BTC Full** (`22–26`, blind) | `+27.77%` (`67.38%`) | Control | `-21.56%` | `-21.56%` | `-23.86%`* | `-21.23%` | `-24.14%`* | `-24.14%` | `-23.86%` | `2.64%`* (`$4.15`) | `750` / `32.36%` | `-1.48` (`[-$64,+$12]`) |
| **BTC Full** (`22–26`, blind) | `+27.77%` (`67.38%`) | **Guarded** | `-14.97%` | **`-14.97%`** | `-16.35%` | `-13.13%` | `-25.29%`* | `-25.29%` | **`-16.35%`** | **`3.22%` (`$6.05`)** | `531` / `41.93%` | `-1.10` (`[-$77,+$19]`) |

*\*Indicates runs that tripped the `25%` drawdown circuit breaker and halted early (`SOL Full Control-HF: ddHaltedBars=8045`, `ETH Full Control: all 5 modes halted`, `BTC Full Control-HF: ddHaltedBars=14572`). Restricting strictly to the **6 active, non-halted `HF/LF` pairs** (`SOL Dev`, `SOL Holdout`, `ETH Dev`, `ETH Holdout`, **blind `BTC Dev`**, and **blind `BTC Holdout`**), the Adaptive Range-Floor Guard cut per-trade dispersion `Disp/Tr` in **6 out of 6 pairs**: **`-100%` (SOL Dev)**, **`-66%` (SOL Holdout)**, **`-95%` (ETH Dev)**, **`-82%` (ETH Holdout)**, **`-67%` (blind BTC Dev)**, and **`-69%` (blind BTC Holdout)**—while **increasing** time-in-market (`~37–43%` vs `~28–33%`) in every single split.*

**Key cross-asset & engine findings:**
1. **Truly blind `BTCUSDT` confirms the path-fragility mechanism—and honestly disproves universal alpha:** On blind `BTC Dev`, Guarded cuts `Disp/Tr` from `$24.44` → `$8.01` (`-67%`) and `HighFirst SameBar` from `11.98%` → `4.32%` (`-64%`), lifting `Tick` from `-8.46%` → `+1.35%`. On double-blind `BTC Holdout`, Guarded still cuts `Disp/Tr` by **`-69%`** (`$15.67` → `$4.86`) and `HighFirst SameBar` by **`-72%`** (`11.90%` → `3.38%`), even though `BTC Holdout` `Tick` return is worse than Control (`-18.33%` vs `-14.69%`)—proving the guard's generalizable effect is **path-dispersion reduction**, not guaranteed return outperformance.
2. **All three `MaxBarWalkSteps` regimes:** At default `10,000` steps, `SOLUSDT` walks 100% of bars (`BarsNotWalked = 0`), `ETHUSDT` bounds `1,686` bars (`3.9%`), and `BTCUSDT` bounds `40,573` bars (`94.2%`, `Applied = [barWalkBounded;tickSizePath]`).

### B. Gate-Threshold Sensitivity & Empirical Knee (`SOLUSDT`, `TickSizePath` & `HF/LF`)

Sweeping `MinStopToRecentShockRange` from `Off` → `0.75` → `1.00` → **`1.25` (Frozen)** → `1.50` shows that per-trade dispersion decreases monotonically from `Off` through `1.25` (the empirical knee), then rebounds slightly at `1.50`:

| Floor Multiple | SOL Dev Trades / Exp% | SOL Dev `TickRet` / `Disp/Tr` | SOL Holdout Trades / Exp% | SOL Holdout `TickRet` / `Disp/Tr` | SOL Full Trades / Exp% | SOL Full `TickRet` / `Disp/Tr` |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| `Off` (`Control`) | `435` / `31.61%` | `-0.12%` / `$20.15` | `285` / `28.92%` | `-17.06%` / `$17.14` | `726` / `30.76%` | `-15.67%` / `$11.90` |
| `0.75` (`Pareto-Floor-0.75`) | `417` / `33.54%` | `-2.85%` / `$15.93` | `273` / `30.92%` | `-17.56%` / `$10.89` | `660` / `31.40%` | `-18.07%` / `$8.44` |
| `1.00` (`Pareto-Floor-1.00`) | `371` / `36.28%` | `-0.97%` / `$11.27` | `232` / `35.34%` | `-14.24%` / `$8.51` | `606` / `36.21%` | `-14.00%` / `$8.42` |
| **`1.25` (`Frozen Knee`)** | **`305` / `40.19%`** | **`+4.71%` / `$0.00`** | **`194` / `38.08%`** | **`-4.91%` / `$5.91`** | **`500` / `39.73%`** | **`+0.87%` / `$2.43`** |
| `1.50` (`Pareto-Floor-1.50`) | `287` / `42.90%` | `+2.91%` / `$1.61` | `180` / `40.47%` | `-12.80%` / `$7.83` | `468` / `42.32%` | `-9.39%` / `$4.02` |

### C. Clean 2×2 Ablation (`TickSizePath`, `BarVolumeShare = 0.10`)

| Range Guard | Volume Cap | SOL Dev | SOL Holdout | SOL Full | ETH Full | BTC Full | Attribution |
| :---: | :---: | ---: | ---: | ---: | ---: | ---: | :--- |
| Off | Off (`Control`) | `-0.12%` | `-17.06%` | `-15.67%` | `-23.89%` | `-21.56%` | Baseline (high path fragility & DD) |
| **On** | Off (`RangeOnly`) | **`+4.96%`** | **`-4.91%`** | **`+1.10%`** | **`-17.96%`** | **`-14.97%`** | Drives >99% of dispersion & drawdown reduction |
| Off | **On** (`VolCapOnly`) | `-0.15%` | `-17.06%` | `-15.69%` | `-23.89%` | `-21.56%` | Only clips `7` thin-bar SOL entries; no path-fragility benefit alone |
| **On** | **On** (`Guarded`) | **`+4.71%`** | **`-4.91%`** | **`+0.87%`** | **`-17.96%`** | **`-14.97%`** | Full treatment (adaptive range floor + volume headroom) |

### D. Capacity (`BarVolumeShare`), Symmetric Fee-Only, Isolated & Combined `FillModel` Slippage & Latency Stress (`SOLUSDT`, `TickSizePath`)

Symmetric fee sensitivity (**zero slippage**) is explicitly separated from BYTEX's native `FillModel` channels—first **isolated one parameter at a time**, then **combined**:

| Stress Dimension | Scenario (`pLim/pStop/pSlip`) | SOL Dev | SOL Holdout | SOL Full | Notes |
| :--- | :--- | ---: | ---: | ---: | :--- |
| **Capacity** | `WholeFills` / `VolShare 0.10` | `+4.71%` (`0` bnd) | `-4.91%` (`0` bnd) | `+0.87%` (`0` bnd) | Unbounded at `$100k` scale; `0` open |
| **Capacity** | `VolShare 0.02` | `+4.89%` (`4` bnd) | `-4.84%` (`1` bnd) | `+1.13%` (`5` bnd) | Minor partial fills; `0` open |
| **Capacity** | `VolShare 0.005` | `+5.28%` (`60` bnd) | `-4.15%` (`12` bnd) | `+2.28%` (`74` bnd) | Partial entries immediately protected by OCO; `0` open |
| **Capacity** | `VolShare 0.001` | `+3.20%` (`219` bnd) | `-2.54%` (`119` bnd) | `+1.81%` (`347` bnd) | `0` open across all splits (Control `0.001`: `-8.37%` Full, `574` bnd, `0` open) |
| **Fee-Only (0 slip)** | `5 bps` symmetric (`0.0005`) | `+9.32%` | `-1.25%` | **`+9.38%`** (DD `10.26%`) | Lower symmetric flat fee (`PercentFeeModel` maker=taker) |
| **Fee-Only (0 slip)** | `10 bps` baseline (`0.0010`) | `+4.71%` | `-4.91%` | `+0.87%` (DD `13.89%`) | Standard retail spot flat fee (`16.89%` fee drag) |
| **Fee-Only (0 slip)** | `20 bps` symmetric (`0.0020`) | `-3.94%` | `-11.84%` | `-14.24%` (DD `22.07%`) | Fee drag (`31.20%`) overwhelms 500-trade gross edge |
| **Fee-Only (0 slip)** | `30 bps` symmetric (`0.0030`) | `-11.88%` | `-18.26%` | `-21.53%` (DD `25.06%`) | Trips 25% DD circuit breaker at `415` trades |
| **FillModel (Isolated)** | `StopSlipOnly` (`1/0/0`) | `+4.03%` | `-5.12%` | **`-0.01%`** | Pure 1-tick adverse `StopMarket` slip (`-0.88%` vs baseline Full) |
| **FillModel (Isolated)** | `MarketSlipOnly` (`1/1/1`) | `+6.17%` | `-4.19%` | `+3.05%` | Pure `probSlippage=1`; exposes engine half-wick bypass* |
| **FillModel (Isolated)** | `StrictTouchOnly` (`0/1/0`) | `+1.09%` | `-4.91%` | **`-2.63%`** | Pure strictly-through limit fill requirement (`-3.50%` vs baseline Full; largest drag) |
| **FillModel (Combined)** | `StopSlip-1Tick` (`1/0/1`) | `+5.48%` | `-4.40%` | `+2.15%` | Combined `StopSlipOnly` (`-0.88%`) + `MarketSlipOnly` half-wick bypass* |
| **FillModel (Combined)** | `StrictTouch-StopSlip` (`0/0/1`) | `+1.81%` | `-4.40%` | **`-1.40%`** | Combined strict-touch + stop/market slip (`-2.27%` vs baseline Full) |
| **FillModel (Stochastic)** | `ProbStopSlip-Seed42` (`0.5/0.5/0.5`) | `+1.39%` | `-4.78%` | **`-2.19%`** | Stochastic FillModel sensitivity (seed `42`) |
| **FillModel (Stochastic)** | `ProbStopSlip-Seed101` (`0.5/0.5/0.5`) | `+4.11%` | `-4.63%` | `+0.30%` | `2.49%` Monte Carlo seed dispersion (`Seed42` vs `Seed101`) |
| **Latency** | `500 ms` / `2000 ms` | `+4.74%` (`1` open†) | `-4.79%` (`1` open†) | `+1.00%` (`1` open†) | Resting brackets insensitive mid-run; see engine shutdown finding† |

*\*Engine finding (`src/Bytex.Backtest/OrderMatchingEngine.cs:1263-1313`): isolating the three `FillModel` parameters proves that `StopSlipOnly (1,0,0)` (`-0.88%` Full) and `StrictTouchOnly (0,1,0)` (`-3.50%` Full) are strictly adverse, whereas `MarketSlipOnly (1,1,1)` (`+3.05%` Full) **improves** return because `FillMarket()` subtracts `1` tick from `bar.Close` before calling `Take()`, which causes the guard `touchPrice == bar.Close.Value` (line 1307) to evaluate `false` and **bypass BYTEX's half-wick adverse fill penalty** (`close + (low - close) / 2`) on time-stopped market exits whenever `(close - low) / 2 > 1 tick`. This behavior is verified directly in unit test `FillModel_market_slippage_exposes_bar_close_half_wick_bypass_in_engine_v1_0_1`.*
*†Engine finding (`src/Bytex.Backtest/BacktestEngine.cs:392-399`): `BacktestEngine.End()` calls `_tradingRuntime.Stop()` without draining the inflight venue latency queue afterward, so a `500 ms` or `2000 ms` `OnStop()` market close order scheduled past the final bar's timestamp never executes when a position is open on the last bar. On rows with `open_positions = 1`, reported `TotalPnl` includes mark-to-market unrealized PnL while `ExposurePct` sums only closed position durations.*

---

## 6. Independent Accounting, Provenance & Lifecycle Verification

[`scripts/verify_replay.mjs`](./scripts/verify_replay.mjs) (zero BYTEX code, zero npm dependencies, fixed-point `BigInt` 1e-8 arithmetic) independently verifies **all 177 pinned ZIP SHA-256 digests** (`59 SOL + 59 ETH + 59 BTC`) in `manifest.sha256` and audits every fill, order linkage, closed position count, per-position realized PnL sum, commission, and ending balance of `SOLUSDT` [`result.json`](./result.json) (it does not re-simulate `ETHUSDT`/`BTCUSDT` or `certificate.csv`), plus a `--self-test` mutation suite confirming 6/6 tampered artifacts are rejected:

```text
Manifest SHA-256 ZIPs:  177 / 177 verified (59 SOL + 59 ETH + 59 BTC; 43079 SOL hourly bars)
Fills audited:          1000 / 1000 (100% inside raw [Low, High], linked to orders)
Closed positions:       500 (matches trades.closedPositions=500)
Independent Ending USDT:100865.39997704 | BYTEX: 100865.39997704 | diff=0.00000000
Independent Total PnL:  865.39997704 | BYTEX: 865.39997704 | diff=0.00000000
Position PnL sum diff:  0.00000000
Independent Fees:       16893.79336296 | BYTEX: 16893.79336296 | diff=0.00000000
Independent Ending SOL: 0.00000000 (flat)
Violations:             0
Mutation self-test:     6 / 6 tampered artifacts rejected.
```

---

## 7. Honest Limitations

1. **No universal alpha edge under 20 bps round-trip fees:** `SOL Full` (`+0.87%`, `500` trades, `t = 0.05`, Bootstrap 95% CI `[-$65, +$66]`) is statistically indistinguishable from zero after `16.89%` commission drag (`+9.38%` at 5 bps, `-14.24%` at 20 bps), `ETH Full` (`-17.96%`, `527` trades) and blind `BTC Full` (`-14.97%`, `531` trades) are negative, and on double-blind `BTC Holdout` Guarded loses more than Control (`-18.33%` vs `-14.69%`). The generalizable engineering contribution is the **Adaptive Causal Range-Floor Path-Fragility Guard** (which cuts `Disp/Tr` by `66%–100%` across all 6 active non-halted asset/split pairs).
2. **Discrete 1-tick FillModel vs true L2 order-book impact:** BYTEX's native `FillModel` models discrete 1-tick stop/market slippage (`$0.01` on SOL) and touch-fill probability (`probFillOnLimit`), not multi-level L2 book sweeps or gap slippage during liquidation cascades; higher bps friction is only proxied via the symmetric Fee-Only table. Note also that JSON `BacktestRunConfig` (`BacktestNode.cs:160`) hardcodes `probFillOnStop = 1m`, so programmatic `SimulatedVenueConfig` is required to exercise `probFillOnStop = 0m`.
3. **Zero-latency partial-fill guarantee & long-only spot exposure:** The OTO partial-fill cancellation invariant is proven under zero-latency backtests; asynchronous cancel latency combined with partial fills is not tested. Long-only spot exposure has no short-side hedge during sustained bear markets.

---

## 8. Exact Clean-Clone Reproduction Steps (Cross-Platform)

All commands run from the repository root (`0cc833d`) with `.NET 10 SDK` (`10.0.100+`). No manual config edits are required.

```sh
# 1. Build the strategy plugin (Release) into repo-root gitignored /data/ (keeps examples/ clean for ShippedExampleTests)
dotnet build -c Release -o ./data/kangmochi-path-guarded-bracket/plugins \
  examples/community/kangmochi-path-guarded-bracket/Kangmochi.PathGuardedBracket.csproj

# 2. Download & verify all 177 official Binance Vision ZIP archives (SOLUSDT + ETHUSDT + BTCUSDT 1h, 2022-01..2026-11)
#    and build the local BYTEX V2 Parquet snapshot under ./data/kangmochi-path-guarded-bracket/catalog-snapshot
dotnet run -c Release --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  download examples/community/kangmochi-path-guarded-bracket
dotnet run -c Release --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  build-catalog examples/community/kangmochi-path-guarded-bracket

# 3. Run the official BYTEX CLI backtest (reproduces result.json)
dotnet run --project src/Bytex.Cli -- \
  --plugins ./data/kangmochi-path-guarded-bracket/plugins \
  backtest --config examples/community/kangmochi-path-guarded-bracket/backtest.json \
  --output ./data/kangmochi-path-guarded-bracket/reports

# 4. Run the full 207-scenario Triple-Asset Path-Fragility Certificate + Sensitivity Knee + 2x2 Ablation + Determinism Proof
dotnet run -c Release --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  certificate examples/community/kangmochi-path-guarded-bracket

# 5. Run all 22 strategy xUnit tests (including cell-parsed README-vs-CSV/JSON drift guard) and BYTEX's 14 ShippedExampleTests
dotnet test examples/community/kangmochi-path-guarded-bracket/Tests/PathGuardedBracket.Tests.csproj
dotnet test tests/Bytex.Cli.Tests --filter "FullyQualifiedName~ShippedExampleTests"

# 6. Run the independent accounting, 177-ZIP manifest & lifecycle verifier + mutation self-test (Node.js 18+)
node examples/community/kangmochi-path-guarded-bracket/scripts/verify_replay.mjs --self-test \
  examples/community/kangmochi-path-guarded-bracket
```

---

## AI Disclosure

AI tooling assisted in design, implementation, adversarial audit, and verification scripting. Every build, unit test (`22/22`), `ShippedExampleTests` (`14/14`), `207`-scenario triple-asset certificate run, official CLI execution (`500` SOL positions, `1,000` fills), and independent accounting/177-ZIP manifest/mutation verification was executed and verified directly on `.NET 10.0.405` (Windows 11 x64) against BYTEX Engine `v1.0.1` (`0cc833d`).
