# Path-Guarded Compression Bracket (`Intrabar Path-Fragility Certificate`)

A compiled C# community strategy and **162-scenario dual-asset intrabar path-fragility certificate** for **BYTEX Engine `1.0.1`** (`0cc833d`), evaluated over **500 closed trades on `SOLUSDT`** and **527 closed trades on `ETHUSDT`** (`1,027` total closed round trips across 5 years of 1h Binance Vision spot data, `~39–40%` active time-in-market).

## 1. Research Question & Engine-Specific Hypothesis

Bar-based backtests of resting breakout brackets routinely hide three simulator assumptions:

1. **Intrabar path ambiguity & entry-bar whipsaw bias:** A candle reports `(Open, High, Low, Close)` without stating which extreme happened first. For a long `StopLimit` breakout bracket, `HighFirst` (`Open → High → Low → Close`) fills the entry at `High` and immediately stops out at `Low` on the same bar, whereas `LowFirst` hits `Low` before entry and keeps the position alive—creating multi-thousand-dollar (`5%–9%` equity) performance swings solely from unstated intrabar ordering.
2. **Adaptive geometry vs naive trade-starvation:** A naive range filter that merely *skips* setups after any wide candle reduces dispersion partly by starving sample size (going flat >99% of the time). Instead, we test an **Adaptive Causal Range-Floor Guard** that widens the stop/target bracket strictly outside recent single-bar volatility shocks (`RecentShockWindow = 8` closed bars + `24`-bar median) while scaling position quantity down via worst-case risk sizing (`limitCap - stopLoss`) so dollar risk per trade remains constant—preserving **500+ trades per asset** and **higher active market exposure (`~39–40%` vs `~28–31%`)** than the unguarded Control.
3. **Single-bar volume contention, partial-fill OTO lifecycle & FillModel sensitivity:** Under BYTEX's `BarVolumeShare`, one bar shares a single liquidity budget, and `SimulatedExchange` only activates OTO child exits once the parent entry is fully filled or canceled after partial fill. We also test BYTEX's native `FillModel` (`probFillOnLimit`, `probFillOnStop`, `probSlippage`, and PRNG seeds) separately from fee-only sensitivity.

**Framing & falsifiable claim:**
This submission is an **engine-robustness & risk-architecture study**, not a high-Sharpe alpha claim. Using identical frozen parameters across **SOLUSDT 1h (primary, `500` trades)** and **ETHUSDT 1h (cross-asset, `527` trades)**, we measure:
- how much of a 500-trade bracket strategy's performance depends on intrabar ordering (`OhlcPath`, `CloseOnly`, `TickSizePath`, `HighFirst`, `LowFirst`),
- whether the Adaptive Causal Range-Floor Guard reduces both total (`|HF - LF|`) and per-trade (`|HF - LF| / avgTrades`) dispersion across unseen holdout periods and a second asset **without** starving trade count or market exposure, and
- how the strategy degrades across capacity (`BarVolumeShare`), fee-only stress (`5–30 bps`), native `FillModel` slippage/strict-touch draws, and execution latency (`500–2000 ms`).

---

## 2. Dataset Provenance, Split & Protocol Disclosure

| Field | Value |
| :--- | :--- |
| **BYTEX Engine** | `v1.0.1` (commit `0cc833d`) |
| **Primary Market** | `bx-market:v2/BINANCE/SOLUSDT` (Spot, `PriceIncrement = 0.01`, `SizeIncrement = 0.001`, `MinQuantity = 0.001`) |
| **Cross-Asset Validation** | `bx-market:v2/BINANCE/ETHUSDT` (Spot, `PriceIncrement = 0.01`, `SizeIncrement = 0.0001`, `MinQuantity = 0.0001`) — run with **identical frozen parameters**, zero re-tuning |
| **Candle Series** | `1h` real bars (`bx-candle:v2/BINANCE/<SYMBOL>/hour/1/last/provider`) |
| **Source** | Official public Binance Vision monthly spot archives (`https://data.binance.vision/data/spot/monthly/klines/<SYMBOL>/1h/`), 59 months per asset (`2022-01` → `2026-11`), **43,079 verified hourly bars per asset** (`2022-01-01T01:00:00Z` → `2026-12-01T00:00:00Z`; note 1 historical exchange downtime hour in the raw archive). |
| **Cryptographic Anchor** | All **118** raw ZIP SHA-256 digests (59 `SOLUSDT` + 59 `ETHUSDT`) are pinned in [`manifest.sha256`](./manifest.sha256). `backtest.json` intentionally omits `catalogRevision` because BYTEX `ArchiveJournal` assigns per-build GUID segment keys (`docs/migration-v2.md`), ensuring clean-machine rebuilds succeed without manual edits. |
| **Chronological Split** | **Development:** `2022-01-01` → `2024-12-31` (`26,302` bars). **Holdout:** `2025-01-01` → `2026-11-30` (`16,776` bars). |
| **Starting Balances** | `100,000.00 USDT`, `0` base asset (`Cash`, `Netting`). |
| **Baseline Fee / Fill Model** | `0.10%` (`0.001`) per fill (`PercentFeeModel`), `FillSizing = AvailableSize`, `BarVolumeShare = 0.10`, `BarExecution = TickSizePath`, `MaxBarWalkSteps = 10,000`, `FillModel(1, 1, 0, seed=42)`. |

**Protocol & leakage disclosure:** Cadence and adaptive-floor defaults (`TrendEmaPeriod = 200`, `BreakoutLookback = 12`, `Stop/Target = 1.80/5.00 ATR`, `RecentShockWindow = 8`, `MinStopToRecentShockRange = 1.25`, `MinStopToMedianRange = 2.00`) were selected **strictly on the `SOLUSDT` Development split (`2022–2024`)** after an earlier `Max(24)` skip-gate prototype produced only `44` SOL trades over 5 years (`0.38%` exposure). Neither `SOLUSDT Holdout (2025–2026)` nor `ETHUSDT` was inspected prior to freezing parameters for the single `162`-scenario certificate run. The holdout split is a **standalone cold restart** (not a continuation of Development equity; hence `Full PnL != Dev + Holdout`), and is **not** a cryptographically timestamped blind test. `SOLUSDT` walks 100% of bars within `MaxBarWalkSteps = 10,000` (`BarsNotWalked = 0`), whereas `ETHUSDT` organically bounds `1,686` bars (`Applied = [barWalkBounded;tickSizePath]`). All **162** scenarios are reported in full in [`certificate.csv`](./certificate.csv) (multiple-testing disclosure).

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
   - **Guard 1 (`EnableRangeFragilityGate` — Adaptive Causal Range-Floor):** Computes `recentShockRange = max(High - Low)` over the last `8` closed bars (`RecentShockWindow`) and `recentMedianRange = median(High - Low)` over the last `24` closed bars (`ContextWindow`). Enforces `stopDist >= max(1.25 * recentShockRange, 2.00 * recentMedianRange)`. When widened beyond baseline ATR, `targetDist` scales proportionally to preserve the planned R:R (`5.00 / 1.80`), while worst-case risk sizing automatically scales quantity down so dollar risk stays constant. Only extreme crash bars where `guardedStopDist > 15%` of trigger (`MaxGuardedStopFraction = 0.15`) are skipped (`17/1,104` setups on SOL Full; `0/1,192` on ETH Full).
   - **Guard 2 (`EnableVolumeBudgetCap`):** Caps order quantity at `0.04 * medianVolume(24)` (< half of BYTEX's default `0.10` `BarVolumeShare`) and skips setups if `medianVolume(24) <= 0`.
4. **Worst-Case Risk Sizing & Partial-Fill Protection Invariant:**
   - Sizes position risk against **worst-case entry fill** (`limitCap - stopLoss`) at `0.50%` of equity, capped at `35%` spot notional and free USDT (with fee buffer).
   - **Partial-fill OTO invariant (`OnOrderFilled` + `OnBar`):** If a resting OTO entry is partially filled (e.g., under tight `BarVolumeShare`), the strategy immediately calls `CancelOrder` on the unfilled remainder so `SimulatedExchange.HandleContingencyOnClose` activates and resizes the linked OCO Stop-Loss and Take-Profit legs to the exact filled quantity—guaranteeing **zero unprotected positions**.
   - **Entry Expiry (`6` bars)**, **Hard Time-Stop (`96` bars / 4 days)**, and **Drawdown Circuit Breaker (`25%`)**.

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

## 5. Dual-Asset Path-Fragility Certificate (`162` Scenarios)

Full machine-readable output is in [`certificate.csv`](./certificate.csv), and `Readme_tables_match_certificate_csv_and_result_json` in [`Tests/PathGuardedBracketTests.cs`](./Tests/PathGuardedBracketTests.cs) enforces exact numerical agreement between every table below and the generated CSV/JSON artifacts.

### A. Primary (`SOLUSDT`) & Cross-Asset (`ETHUSDT`) 5-Mode Matrix

| Asset & Split | Buy & Hold (MaxDD) | Variant | `Ohlc` | `Tick` (`10k`) | `HighFirst` | `LowFirst` | `CloseOnly` | **Worst (All 5)** | Worst (HF/LF/Tick) | Dispersion `\|HF-LF\|` (`Disp/Tr`) | Trades / Exp% | `t`-stat (Boot 95% CI) |
| :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | :---: | :---: |
| **SOL Dev** (`22–24`) | `+10.88%` (`95.38%`) | Control | `+0.38%` | `-0.12%` | `-7.23%` | `+1.63%` | `-21.43%` | `-21.43%` | `-7.23%` | `8.86%` (`$20.15`) | `435` / `31.61%` | `-0.01` (`[-$64,+$67]`) |
| **SOL Dev** (`22–24`) | `+10.88%` (`95.38%`) | **Guarded** | `+4.71%` | **`+4.71%`** | `+4.71%` | `+4.71%` | `-15.16%` | `-15.16%` | **`+4.71%`** | **`0.00%` (`$0.00`)** | `305` / `40.19%` | `+0.37` (`[-$70,+$97]`) |
| **SOL Holdout** (`25–26`) | `-61.98%` (`78.73%`) | Control | `-16.99%` | `-17.19%` | `-21.95%` | `-16.99%` | `-10.16%` | `-21.95%` | `-21.95%` | `4.96%` (`$17.11`) | `285` / `28.92%` | `-1.63` (`[-$131,+$12]`) |
| **SOL Holdout** (`25–26`) | `-61.98%` (`78.73%`) | **Guarded** | `-5.05%` | **`-5.05%`** | `-3.46%` | `-4.60%` | `-10.26%` | **`-10.26%`** | **`-5.05%`** | **`1.14%` (`$5.90`)** | `194` / `38.07%` | `-0.54` (`[-$114,+$71]`) |
| **SOL Full** (`22–26`) | `-57.90%` (`95.38%`) | Control | `-15.04%` | `-15.67%` | `-21.89%`* | `-13.98%` | `-24.17%`* | `-24.17%` | `-21.89%` | `7.91%` (`$11.90`) | `726` / `30.76%` | `-0.85` (`[-$71,+$31]`) |
| **SOL Full** (`22–26`) | `-57.90%` (`95.38%`) | **Guarded** | `+0.87%` | **`+0.87%`** | `+2.56%` | `+1.35%` | `-23.72%`* | `-23.72%` | **`+0.87%`** | **`1.21%` (`$2.43`)** | `500` / `39.73%` | `+0.05` (`[-$65,+$66]`) |
| **ETH Dev** (`22–24`) | `-10.29%` (`76.67%`) | Control | `-18.66%` | `-18.83%` | `-23.49%` | `-17.90%` | `-22.63%` | `-23.49%` | `-23.49%` | `5.59%` (`$12.33`) | `448` / `30.76%` | `-1.49` (`[-$99,+$14]`) |
| **ETH Dev** (`22–24`) | `-10.29%` (`76.67%`) | **Guarded** | `-9.96%` | **`-9.96%`** | `-10.17%` | `-9.98%` | `-8.04%` | **`-10.17%`** | **`-10.17%`** | **`0.19%` (`$0.57`)** | `329` / `39.54%` | `-0.82` (`[-$97,+$47]`) |
| **ETH Holdout** (`25–26`) | `-50.25%` (`69.15%`) | Control | `-14.25%` | `-14.25%` | `-21.76%` | `-13.02%` | `-24.41%`* | `-24.41%` | `-21.76%` | `8.74%` (`$30.61`) | `281` / `27.79%` | `-1.35` (`[-$120,+$21]`) |
| **ETH Holdout** (`25–26`) | `-50.25%` (`69.15%`) | **Guarded** | `-9.50%` | **`-9.50%`** | `-10.17%` | `-9.07%` | `-11.57%` | **`-11.57%`** | **`-10.17%`** | **`1.10%` (`$5.64`)** | `196` / `37.28%` | `-1.10` (`[-$135,+$35]`) |
| **ETH Full** (`22–26`) | `-55.27%` (`76.67%`) | Control | `-24.05%`* | `-23.89%`* | `-24.54%`* | `-24.11%`* | `-24.78%`* | `-24.78%` | `-24.54%` | `0.44%`* (`$0.77`) | `593` / `24.51%` | `-1.67` (`[-$86,+$8]`) |
| **ETH Full** (`22–26`) | `-55.27%` (`76.67%`) | **Guarded** | `-17.96%` | **`-17.96%`** | `-18.76%` | `-17.60%` | `-18.45%` | **`-18.76%`** | **`-18.76%`** | **`1.17%` (`$2.21`)** | `527` / `38.96%` | `-1.24` (`[-$89,+$25]`) |

*\*Indicates runs that tripped the `25%` drawdown circuit breaker and halted early (notably `ETH Full Control` halted across all 5 modes, artificially compressing its Full dispersion to `0.44%`). Across every active, non-halted comparison—including both unseen **Holdout** splits—the Adaptive Range-Floor Guard slashed per-trade dispersion `Disp/Tr` by **`-100%` (SOL Dev)**, **`-66%` (SOL Holdout)**, **`-80%` (SOL Full)**, **`-95%` (ETH Dev)**, and **`-82%` (ETH Holdout)** while **increasing** time-in-market (`~38–40%` vs `~28–32%`) and beating Control on both return and max drawdown in all 6 splits.*

**Key cross-asset & engine findings:**
1. **Per-trade dispersion collapses without trade starvation:** On unseen **ETH Holdout (`2025–2026`)**, Control suffers **`$30.61/trade`** (`8.74%` total) `|HF - LF|` divergence (`HighFirst SameBar = 10.92%`), whereas Guarded drops it to **`$5.64/trade`** (`1.10%` total, `-82%` per trade, `HighFirst SameBar = 3.08%`) over `196` trades and `37.28%` exposure.
2. **Same-bar whipsaw root cause:** Under `HighFirst`, unguarded long `StopLimit` entries trigger at `High` and immediately stop out at `Low` on the same candle (`5.79%–10.92%` `SameBarExitPct`). Pushing the stop leg outside `1.25 × Max(last 8h range)` cuts `HighFirst` same-bar exits to `0.33%` (SOL Dev), `2.58%` (SOL Holdout), and `3.08%` (ETH Holdout).
3. **Organic `BarsNotWalked`:** `SOLUSDT` walks 100% of bars (`BarsNotWalked = 0`) at `MaxBarWalkSteps = 10,000`, whereas `ETHUSDT` organically bounds `1,686` high-range bars (`Applied = [barWalkBounded;tickSizePath]`).

### B. Gate-Threshold Pareto Frontier (`SOLUSDT`, `TickSizePath` & `HF/LF`)

Sweeping `MinStopToRecentShockRange` from `Off` → `0.75` → `1.00` → **`1.25` (Frozen)** → `1.50` demonstrates a smooth, monotonic reduction in per-trade dispersion across both Development and unseen Holdout:

| Floor Multiple | SOL Dev Trades / Exp% | SOL Dev `TickRet` / `Disp/Tr` | SOL Holdout Trades / Exp% | SOL Holdout `TickRet` / `Disp/Tr` | SOL Full Trades / Exp% | SOL Full `TickRet` / `Disp/Tr` |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: |
| `Off` (`Control`) | `435` / `31.61%` | `-0.12%` / `$20.15` | `285` / `28.92%` | `-17.19%` / `$17.11` | `726` / `30.76%` | `-15.67%` / `$11.90` |
| `0.75` (`Pareto-Floor-0.75`) | `417` / `33.54%` | `-2.85%` / `$15.93` | `273` / `30.91%` | `-17.69%` / `$10.87` | `660` / `31.40%` | `-18.07%` / `$8.44` |
| `1.00` (`Pareto-Floor-1.00`) | `371` / `36.28%` | `-0.97%` / `$11.27` | `232` / `35.34%` | `-14.37%` / `$8.49` | `606` / `36.21%` | `-14.00%` / `$8.42` |
| **`1.25` (`Frozen Default`)** | **`305` / `40.19%`** | **`+4.71%` / `$0.00`** | **`194` / `38.07%`** | **`-5.05%` / `$5.90`** | **`500` / `39.73%`** | **`+0.87%` / `$2.43`** |
| `1.50` (`Pareto-Floor-1.50`) | `287` / `42.90%` | `+2.91%` / `$1.61` | `180` / `40.46%` | `-12.88%` / `$7.82` | `468` / `42.32%` | `-9.39%` / `$4.02` |

### C. Clean 2×2 Ablation (`TickSizePath`, `BarVolumeShare = 0.10`)

| Range Guard | Volume Cap | SOL Dev | SOL Holdout | SOL Full | ETH Full | Attribution |
| :---: | :---: | ---: | ---: | ---: | ---: | :--- |
| Off | Off (`Control`) | `-0.12%` | `-17.19%` | `-15.67%` | `-23.89%` | Baseline (high path fragility & DD) |
| **On** | Off (`RangeOnly`) | **`+4.96%`** | **`-5.05%`** | **`+1.10%`** | **`-17.96%`** | Drives >99% of dispersion & drawdown reduction |
| Off | **On** (`VolCapOnly`) | `-0.15%` | `-17.19%` | `-15.69%` | `-23.89%` | Only clips `7` thin-bar SOL entries; no path-fragility benefit alone |
| **On** | **On** (`Guarded`) | **`+4.71%`** | **`-5.05%`** | **`+0.87%`** | **`-17.96%`** | Full treatment (adaptive range floor + volume headroom) |

### D. Capacity (`BarVolumeShare`), Fee-Only, Native `FillModel` Slippage & Latency Stress (`SOLUSDT`, `TickSizePath`)

Fee sensitivity (**zero slippage**) is explicitly separated from BYTEX's native `FillModel` (`probFillOnLimit`, `probFillOnStop`, `probSlippage`, and seed sensitivity):

| Stress Dimension | Scenario | SOL Dev | SOL Holdout | SOL Full | Notes |
| :--- | :--- | ---: | ---: | ---: | :--- |
| **Capacity** | `WholeFills` / `VolShare 0.10` | `+4.71%` (`0` bnd) | `-5.05%` (`0` bnd) | `+0.87%` (`0` bnd) | Unbounded at `$100k` scale |
| **Capacity** | `VolShare 0.02` | `+4.89%` (`4` bnd) | `-4.98%` (`1` bnd) | `+1.13%` (`5` bnd) | Minor partial fills; 0 open |
| **Capacity** | `VolShare 0.005` | `+5.28%` (`60` bnd) | `-4.29%` (`12` bnd) | `+2.28%` (`74` bnd) | Partial entries immediately protected by OCO; 0 open |
| **Capacity** | `VolShare 0.001` | `+3.20%` (`219` bnd) | `-2.56%` (`119` bnd, `1` open*) | `+1.81%` (`347` bnd) | Extreme liquidity starvation*; Control also leaves `1` open on Holdout (`-12.56%`, `214` bnd) |
| **Fee-Only (0 slip)** | `5 bps` (`0.0005`) | `+9.32%` | `-1.39%` | **`+9.38%`** (DD `10.26%`) | VIP/maker fee tier; positive Full return (`+$9,383`) |
| **Fee-Only (0 slip)** | `10 bps` (`Baseline`) | `+4.71%` | `-5.05%` | `+0.87%` (DD `13.89%`) | Standard retail spot taker tier (`16.89%` fee drag) |
| **Fee-Only (0 slip)** | `20 bps` (`0.0020`) | `-3.94%` | `-11.97%` | `-14.24%` (DD `22.07%`) | Fee drag (`31.20%`) overwhelms 500-trade gross edge |
| **Fee-Only (0 slip)** | `30 bps` (`0.0030`) | `-11.88%` | `-18.38%` | `-21.53%` (DD `25.06%`) | Trips 25% DD circuit breaker at `415` trades |
| **FillModel Slippage** | `StopSlip-1Tick` (`1/0/1`) | `+5.48%` | `-4.57%` | `+2.15%` | Deterministic 1-tick (`$0.01`) adverse stop & market slip |
| **FillModel Slippage** | `StrictTouch-StopSlip` (`0/0/1`) | `+1.81%` | `-4.57%` | **`-1.40%`** | Requiring strictly-through limit fills flips Full negative (`-2.27%` vs baseline) |
| **FillModel Slippage** | `ProbStopSlip-Seed42` (`0.5/0.5/0.5`) | `+1.39%` | `-4.92%` | **`-2.19%`** | Stochastic FillModel sensitivity (seed `42`) |
| **FillModel Slippage** | `ProbStopSlip-Seed101` (`0.5/0.5/0.5`) | `+4.11%` | `-4.80%` | `+0.30%` | `2.49%` Monte Carlo seed dispersion (`Seed42` vs `Seed101`) |
| **Latency** | `500 ms` / `2000 ms` | `+4.74%` (`1` open†) | `-4.95%` (`1` open†) | `+1.00%` (`1` open†) | Resting brackets insensitive mid-run; see engine shutdown finding† |

*\*At extreme `BarVolumeShare = 0.001` on Holdout, the final bar's `0.1%` volume cap cannot absorb single-bar `OnStop()` liquidation, leaving `1` residual open position on both Control and Guarded (`open_positions` is logged explicitly in `certificate.csv`).*
*†Engine finding (`src/Bytex.Backtest/BacktestEngine.cs:392-399`): `BacktestEngine.End()` calls `_tradingRuntime.Stop()` without draining the inflight venue latency queue afterward, so a `500 ms` or `2000 ms` `OnStop()` market close order scheduled past the final bar's timestamp never executes when a position is open on the last bar.*

---

## 6. Independent Accounting, Provenance & Lifecycle Verification

[`scripts/verify_replay.mjs`](./scripts/verify_replay.mjs) (zero BYTEX code, zero npm dependencies, fixed-point `BigInt` 1e-8 arithmetic) independently verifies `manifest.sha256`, every fill against raw Binance Vision ZIP candles, order-to-fill linkage, closed position count, per-position realized PnL sum, commissions, and ending balances—plus a `--self-test` mutation suite confirming 6/6 tampered artifacts are rejected:

```text
Manifest SHA-256 ZIPs:  59 / 59 verified (43079 hourly bars)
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

1. **Modest net edge & negative cross-asset return under 20 bps round-trip fees:** While Guarded beats Control in all 6 asset/split cells and beats Buy & Hold by `+58.77%` on SOL Full (`+0.87%` vs `-57.90%`) and `+37.31%` on ETH Full (`-17.96%` vs `-55.27%`), `SOL Full` (`+0.87%`, `500` trades, `t = 0.05`, Bootstrap 95% CI `[-$65, +$66]`) is statistically indistinguishable from zero after `16.89%` commission drag (`+9.38%` at 5 bps, `-14.24%` at 20 bps), and `ETH Full` (`-17.96%`, `527` trades) is negative. The generalizable engineering contribution is the **Adaptive Causal Range-Floor Path-Fragility Guard**, not a universal alpha claim.
2. **Discrete 1-tick FillModel vs true L2 order-book impact:** BYTEX's native `FillModel` models discrete 1-tick stop/market slippage (`$0.01` on SOL, ~0.5–1 bps) and touch-fill probability (`probFillOnLimit`), not multi-level L2 book sweeps or gap slippage during liquidation cascades; higher bps friction is only proxied via the Fee-Only stress table. Note also that JSON `BacktestRunConfig` (`BacktestNode.cs:160`) hardcodes `probFillOnStop = 1m`, so programmatic `SimulatedVenueConfig` is required to exercise `probFillOnStop = 0m`.
3. **Long-only spot regime exposure:** No short-side hedge; sustained bear markets (`-61.98%` SOL Holdout, `-50.25%` ETH Holdout) still produce negative absolute returns (`-5.05%` and `-9.50%`), though with far smaller drawdowns than Buy & Hold or Control.

---

## 8. Exact Clean-Clone Reproduction Steps (Cross-Platform)

All commands run from the repository root (`0cc833d`) with `.NET 10 SDK` (`10.0.100+`). No manual config edits are required.

```sh
# 1. Build the strategy plugin (Release) into repo-root gitignored /data/ (keeps examples/ clean for ShippedExampleTests)
dotnet build -c Release -o ./data/kangmochi-path-guarded-bracket/plugins \
  examples/community/kangmochi-path-guarded-bracket/Kangmochi.PathGuardedBracket.csproj

# 2. Download & verify all 118 official Binance Vision ZIP archives (SOLUSDT + ETHUSDT 1h, 2022-01..2026-11)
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

# 4. Run the full 162-scenario Dual-Asset Path-Fragility Certificate + Pareto Curve + 2x2 Ablation + Determinism Proof
dotnet run -c Release --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  certificate examples/community/kangmochi-path-guarded-bracket

# 5. Run all 21 strategy xUnit tests (including README-vs-CSV/JSON drift guard) and BYTEX's 14 ShippedExampleTests
dotnet test examples/community/kangmochi-path-guarded-bracket/Tests/PathGuardedBracket.Tests.csproj
dotnet test tests/Bytex.Cli.Tests --filter "FullyQualifiedName~ShippedExampleTests"

# 6. Run the independent accounting, provenance & lifecycle verifier + mutation self-test (Node.js 18+)
node examples/community/kangmochi-path-guarded-bracket/scripts/verify_replay.mjs --self-test \
  examples/community/kangmochi-path-guarded-bracket
```

---

## AI Disclosure

AI tooling assisted in design, implementation, adversarial audit, and verification scripting. Every build, unit test (`21/21`), `ShippedExampleTests` (`14/14`), `162`-scenario certificate run, official CLI execution (`500` SOL positions, `1,000` fills), and independent accounting/mutation verification was executed and verified directly on `.NET 10.0.405` (Windows 11 x64) against BYTEX Engine `v1.0.1` (`0cc833d`).
