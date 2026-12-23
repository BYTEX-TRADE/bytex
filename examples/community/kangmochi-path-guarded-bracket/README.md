# Path-Guarded Compression Bracket (`Intrabar Path-Fragility Certificate`)

A compiled C# community strategy and **123-scenario dual-asset intrabar path-fragility certificate** for **BYTEX Engine `1.0.1`** (`0cc833d`).

## 1. Research Question & Engine-Specific Hypothesis

Bar-based backtests of resting breakout brackets routinely hide two simulator assumptions:

1. **Intrabar path ambiguity & corner-jump inflation:** A candle reports `(Open, High, Low, Close)` without stating which extreme happened first, and 4-point corner jumps (`OhlcPath`) can trigger a resting `StopLimit` entry and immediately fill its newly activated OTO take-profit at the candle's outer extreme (`Taker`) rather than at the limit price (`Maker`).
2. **Single-bar volume budget contention & partial-fill OTO lifecycle:** Under BYTEX's `BarVolumeShare` (`0.10` default), one bar carries **one** shared liquidity budget across its entire path. Furthermore, `SimulatedExchange` only activates OTO child exits once the parent entry is fully filled or canceled after a partial fill—meaning a strategy that fails to cancel a partially filled OTO entry leaves the position unprotected until a later exit.

**Framing & falsifiable claim:**
This submission is an **engine-robustness & risk-study artifact**, not a high-Sharpe alpha claim. We test a compiled C# volatility-compression `StopLimit` bracket strategy across **SOLUSDT 1h (primary)** and **ETHUSDT 1h (cross-asset validation)** with two independently toggleable causal risk rules (**Range-Fragility Gate** and **Single-Bar Volume Budget Cap**) to quantify:
- how much of a bracket strategy's apparent performance rests on intrabar ordering assumptions (`HighFirst` vs `LowFirst` vs `TickSizePath` vs `OhlcPath` vs `CloseOnly`),
- whether the causal range gate reduces intrabar path dispersion across unseen periods and across a second asset, and
- where capacity (`BarVolumeShare`), execution latency, and fee/slippage stress break the strategy.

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
| **Baseline Fee / Fill Model** | `0.10%` (`0.001`) per fill (`PercentFeeModel`), `FillSizing = AvailableSize`, `BarVolumeShare = 0.10`, `BarExecution = TickSizePath`, `MaxBarWalkSteps = 10,000`, `FillModelSeed = 42`. |

**Protocol & leakage disclosure:** Chronological split with strategy parameters frozen before the holdout run. The holdout split is a **standalone cold restart** (not a continuation of Development equity; hence `Full PnL != Dev + Holdout`), and is **not** a cryptographically timestamped blind test. `SOLUSDT` (`PriceIncrement = 0.01`) was chosen because its price level allows 100% of hourly bars to walk within default `MaxBarWalkSteps = 10,000` (`BarsNotWalked = 0`), whereas `ETHUSDT` (~1,500–4,000 USDT) organically triggers `BarsNotWalked = 1,686`, illustrating both regimes. All **123** scenarios run across both assets are reported in full in [`certificate.csv`](./certificate.csv) (multiple-testing disclosure).

---

## 3. Strategy Rules & Risk Architecture (100% Causal, Exact `decimal`)

Implemented in [`PathGuardedBracketStrategy.cs`](./PathGuardedBracketStrategy.cs) with zero `double`/`float` arithmetic on prices, quantities, or balances, `CultureInfo.InvariantCulture` formatting, and `bar.IsRevision` filtering:

1. **Trend & Volatility Compression Signal (closed bars only):**
   - Macro uptrend: `Close > EMA(200)`.
   - Volatility compression: `ATR(14) / ATR(50) <= 0.90`.
2. **Venue-Native OTO/OCO `StopLimit` Bracket (`OrderFactory.BracketOrder`):**
   - `EntryTrigger = CeilToTick(max(HighestHigh(12) + 0.10 * ATR(14), Close + 2 ticks))`
   - `EntryLimitCap = CeilToTick(EntryTrigger + 0.35 * ATR(14))`
   - `StopLoss (StopMarket) = FloorToTick(EntryTrigger - 1.15 * ATR(14))`
   - `TakeProfit (Limit) = CeilToTick(EntryTrigger + 1.90 * ATR(14))`
3. **Two Independently Toggleable Causal Guards (for 2×2 Ablation):**
   - **Guard 1 (`EnableRangeFragilityGate`):** Computes `recentMaxRange = max(High - Low)` and `recentMedianRange = median(High - Low)` over the prior 24 closed bars. Skips setups where `TP - SL < 1.25 * recentMaxRange` or `min(TP - Entry, Entry - SL) < 1.50 * recentMedianRange`.
   - **Guard 2 (`EnableVolumeBudgetCap`):** Caps order quantity at `0.04 * medianVolume(24)` (< half of BYTEX's default `0.10` `BarVolumeShare`) and skips setups if `medianVolume(24) <= 0`.
4. **Worst-Case Risk Sizing & Partial-Fill Protection Invariant:**
   - Sizes position risk against **worst-case entry fill** (`limitCap - stopLoss`) at `1.0%` of equity, capped at `35%` spot notional and free USDT (with fee buffer).
   - **Partial-fill OTO invariant (`OnOrderFilled` + `OnBar`):** If a resting OTO entry is partially filled (e.g., under tight `BarVolumeShare`), the strategy immediately calls `CancelOrder` on the unfilled remainder so `SimulatedExchange.HandleContingencyOnClose` activates and resizes the linked OCO Stop-Loss and Take-Profit legs to the exact filled quantity—guaranteeing **zero unprotected positions**.
   - **Entry Expiry (`6` bars)**, **Hard Time-Stop (`48` bars)**, and **Drawdown Circuit Breaker (`15%`)**.

Custom `IPerformanceStatistic` figures ([`PathFragilityStatistics.cs`](./PathFragilityStatistics.cs)) — `CommissionDragPct`, `SameBarExitPct`, `WorstTradeReturnPct`, `NetToFeeRatio`, and `TurnoverMultiple` — attach natively via `BacktestEngineConfig.Statistics`.

---

## 4. Official CLI Baseline Results (`result.json`, `SOLUSDT` Full 2022–2026)

From the unedited [`result.json`](./result.json) produced by `bytex --plugins ... backtest --config ...`:

| Metric | Value (USDT / Units) |
| :--- | ---: |
| **Period** | `2022-01-01T01:00:00Z` → `2026-12-01T00:00:00Z` (`43,079` bars) |
| **Starting / Ending Account Value** | `100,000.00 USDT` → **`104,002.60210066 USDT`**, `0.000 SOL` |
| **Net Realized PnL** | **`+4,002.60210066 USDT` (`+4.00%`)** |
| **Total Commissions Paid** | `3,124.82297934 USDT` (`3.12%` of starting equity) |
| **Maximum Drawdown** | `3,891.48825019 USDT` (**`3.69%`**) |
| **Orders / Fills / Closed Positions** | `258` orders / `88` fills / **`44` closed positions** (`0` open) |
| **Win Rate / Profit Factor / Expectancy** | `52.27%` (`23` W / `21` L) / `1.41` / `+90.97 USDT` |
| **Sharpe / Sortino / Time-in-Market** | `0.39` / `0.78` / **`0.38%` exposure** (flat 99.62% of hours) |
| **Trade Statistical Inference** | `t = 1.03`, 1,000-resample Bootstrap 95% CI: **`[-$69, +$267]`** per trade (not statistically distinguishable from zero) |
| **Determinism SHA-256 (`fresh1 = fresh2 = Reset`)** | `05d45f4ae8cd74fbdcf253c6bbf5f70da1cdbd880ae7207ebf7bf7d86f92585a` |

---

## 5. Dual-Asset 5-Mode Path-Fragility Certificate (`123` Scenarios)

Full machine-readable output is in [`certificate.csv`](./certificate.csv).

### A. Primary (`SOLUSDT`) & Cross-Asset (`ETHUSDT`) 5-Mode Matrix

| Asset & Split | Buy & Hold (MaxDD) | Variant | `Ohlc` | `Tick` (`10k`) | `HighFirst` | `LowFirst` | `CloseOnly` | **Worst (All 5)** | Worst (HF/LF/Tick) | Dispersion (`\|HF-LF\|`) | Trades / Exp% | `t`-stat (Boot 95% CI) |
| :--- | :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | :---: | :---: |
| **SOL Dev** (`22–24`) | `+10.9%` (`95.4%`) | Control | `-14.63%` | `-14.85%` | `-15.28%` | `-14.58%` | `-15.11%` | `-15.28%` | `-15.28%` | `0.70%`* | `210` / `3.19%` | `-1.74` (`[-$149,+$10]`) |
| **SOL Dev** (`22–24`) | `+10.9%` (`95.4%`) | **Guarded** | `+4.77%` | **`+3.14%`** | `+1.71%` | `+4.26%` | `+1.10%` | **`+1.10%`** | `+1.71%` | `2.55%` | `25` / `0.26%` | `+0.97` (`[-$141,+$368]`) |
| **SOL Holdout** (`25–26`) | `-62.0%` (`78.7%`) | Control | `-6.97%` | `-9.37%` | `-11.22%` | `-7.03%` | `-12.80%` | `-12.80%` | `-11.22%` | **`4.19%`** | `137` / `3.71%` | `-1.80` (`[-$143,+$12]`) |
| **SOL Holdout** (`25–26`) | `-62.0%` (`78.7%`) | **Guarded** | `+1.20%` | **`+0.83%`** | `+0.54%` | `+1.20%` | **`-0.79%`** | **`-0.79%`** | `+0.54%` | **`0.66%` (-84%)** | `19` / `0.58%` | `+0.40` (`[-$176,+$250]`) |
| **SOL Full** (`22–26`) | `-57.8%` (`95.4%`) | **Guarded** | `+6.04%` | **`+4.00%`** | `+2.25%` | `+5.51%` | `+0.31%` | **`+0.31%`** | `+2.25%` | `3.26%` | `44` / `0.38%` | `+1.03` (`[-$69,+$267]`) |
| **ETH Holdout** (`25–26`) | *(cross-asset)* | Control | **`+1.29%`** | `-0.11%` | **`-9.90%`** | `+1.27%` | `-10.90%` | `-10.90%` | `-9.90%` | **`11.17%`** | `145` / `3.94%` | `-0.02` (`[-$61,+$68]`) |
| **ETH Holdout** (`25–26`) | *(cross-asset)* | **Guarded** | `-1.83%` | **`-2.19%`** | `-2.26%` | `-1.83%` | `-2.16%` | **`-2.26%`** | `-2.26%` | **`0.43%` (-96%)** | `36` / `0.86%` | `-1.35` (`[-$145,+$25]`) |
| **ETH Full** (`22–26`) | *(cross-asset)* | **Guarded** | `-4.47%` | **`-4.92%`** | `-8.11%` | `-4.47%` | `-5.22%` | **`-8.11%`** | `-8.11%` | `3.64%` | `66` / `0.66%` | `-1.92` (`[-$145,+$14]`) |

*\*On `SOL Dev`, `SOL Full`, and `ETH Dev`, Control hit the 15% drawdown breaker across all modes, artificially compressing Control's dispersion. On both **Holdout** splits (where Control did not hit the breaker), the causal gate cut `|HF-LF|` dispersion by **84% on SOL (`4.19% → 0.66%`)** and **96% on ETH (`11.17% → 0.43%`)**.*

**Key cross-asset & engine findings:**
1. **`ETHUSDT` Holdout is the sharpest warning against `OhlcPath`:** Control appears profitable (`+1.29%`) under default `OhlcPath` and `LowFirst` (`+1.27%`), yet loses **`-9.90%`** under `HighFirst`—an **`11.17%` (`$11,166`) swing** solely from unstated intrabar extreme ordering.
2. **Honest negative cross-asset return:** On `ETHUSDT`, Guarded loses **`-2.19%`** (Holdout) and **`-4.92%`** (Full), confirming that the underlying breakout signal is **not** a universal alpha edge; the generalizable contribution is the path-fragility measurement and dispersion reduction.
3. **Organic `BarsNotWalked`:** `SOLUSDT` walks 100% of bars (`BarsNotWalked = 0`) at `MaxBarWalkSteps = 10,000`, whereas `ETHUSDT` organically bounds `1,686` high-range bars (`Applied = [barWalkBounded;tickSizePath]`).

### B. Clean 2×2 Ablation (`TickSizePath`, `BarVolumeShare = 0.10`)

| Range Gate | Volume Cap | SOL Dev | SOL Holdout | SOL Full | ETH Full | Attribution |
| :---: | :---: | ---: | ---: | ---: | ---: | :--- |
| Off | Off (`Control`) | `-14.85%` | `-9.37%` | `-14.85%` | `-15.01%` | Baseline (hits 15% breaker) |
| **On** | Off (`RangeOnly`) | **`+3.05%`** | **`+0.83%`** | **`+3.91%`** | **`-4.92%`** | Drives >98% of trade selection & DD reduction |
| Off | **On** (`VolCapOnly`) | `-14.74%` | `-9.37%` | `-14.74%` | `-15.01%` | Does not fix path losses alone; acts only on thin bars |
| **On** | **On** (`Guarded`) | **`+3.14%`** | **`+0.83%`** | **`+4.00%`** | **`-4.92%`** | Full treatment (range filter + volume headroom) |

### C. Capacity (`BarVolumeShare`), Fee/Slippage & Latency Stress (`SOLUSDT`, `TickSizePath`)

| Stress Dimension | Scenario | SOL Dev | SOL Holdout | SOL Full | Notes |
| :--- | :--- | ---: | ---: | ---: | :--- |
| **Capacity** | `WholeFills` / `VolShare 0.10` | `+3.14%` (0 bnd) | `+0.83%` (0 bnd) | `+4.00%` (0 bnd) | Unbounded at $100k scale |
| **Capacity** | `VolShare 0.02` | `+3.16%` (2 bnd) | `+0.83%` (0 bnd) | `+4.01%` (2 bnd) | Minor partial fills |
| **Capacity** | `VolShare 0.005` | `+2.78%` (16 bnd) | `+0.74%` (4 bnd) | `+3.56%` (20 bnd) | Partial entries immediately protected by OCO |
| **Capacity** | `VolShare 0.001` | **`-0.18%`** (46 bnd, DD `2.58%`) | `+0.69%` (28 bnd) | **`+0.51%`** (74 bnd, DD `3.46%`) | Clean capacity degradation (0 unprotected positions) |
| **Fees/Slippage** | `5 bps` / `10 bps` / `20 bps` / `30 bps` | `+4.02%` / `+3.14%` / `+1.41%` / **`-0.30%`** | `+1.50%` / `+0.83%` / **`-0.50%`** / **`-1.82%`** | `+5.58%` / `+4.00%` / `+0.91%` / **`-2.10%`** | Holdout turns negative at `20 bps`; Full turns negative at `30 bps` |
| **Latency** | `500 ms` / `2000 ms` | `+3.14%` / `+3.14%` | `+0.83%` / `+0.83%` | `+4.00%` / `+4.00%` | Hourly resting brackets insensitive to sub-minute order latency |

---

## 6. Independent Accounting, Provenance & Lifecycle Verification

[`scripts/verify_replay.mjs`](./scripts/verify_replay.mjs) (zero BYTEX code, zero npm dependencies, fixed-point `BigInt` 1e-8 arithmetic) independently verifies `manifest.sha256`, every fill against raw Binance Vision ZIP candles, order-to-fill linkage, closed position count, per-position realized PnL sum, commissions, and ending balances—plus a `--self-test` mutation suite confirming 6/6 tampered artifacts are rejected:

```text
Manifest SHA-256 ZIPs:  59 / 59 verified (43079 hourly bars)
Fills audited:          88 / 88 (100% inside raw [Low, High], linked to orders)
Closed positions:       44 (matches trades.closedPositions=44)
Independent Ending USDT:104002.60210066 | BYTEX: 104002.60210066 | diff=0.00000000
Independent Total PnL:  4002.60210066   | BYTEX: 4002.60210066   | diff=0.00000000
Position PnL sum diff:  0.00000000
Independent Fees:       3124.82297934   | BYTEX: 3124.82297934   | diff=0.00000000
Independent Ending SOL: 0.00000000 (flat)
Violations:             0
Mutation self-test:     6 / 6 tampered artifacts rejected.
```

---

## 7. Honest Limitations

1. **Weak statistical significance & negative cross-asset alpha:** `SOLUSDT` Full Guarded (`+4.00%`, `44` trades, `t = 1.03`, Bootstrap 95% CI `[-$69, +$267]`) and Holdout (`+0.83%`, `19` trades, `t = 0.40`, `WorstAll5 = -0.79%`) are statistically indistinguishable from zero, and `ETHUSDT` Guarded is negative (`-4.92%` Full, `-2.19%` Holdout). The strategy is flat `99.6%` of the time (`RangeGate` filters ~98% of raw setups).
2. **Synthesized OHLC anchors vs real tick/L2 queues:** Even `TickSizePath` walks synthesized OHLC paths rather than true exchange trade/L2 queues; real stop-market gap slippage, queue priority, and market impact are not captured.
3. **Long-only spot regime exposure:** No short-side hedge; sits in cash during sustained bear markets.

---

## 8. Exact Clean-Clone Reproduction Steps (Cross-Platform)

All commands run from the repository root (`0cc833d`) with `.NET 10 SDK` (`10.0.100+`). No manual config edits are required.

```sh
# 1. Build the strategy plugin (Release) into repo-root gitignored /data/ (keeps examples/ clean for ShippedExampleTests)
dotnet build -c Release -o ./data/kangmochi-path-guarded-bracket/plugins \
  examples/community/kangmochi-path-guarded-bracket/Kangmochi.PathGuardedBracket.csproj

# 2. Download & verify all 118 official Binance Vision ZIP archives (SOLUSDT + ETHUSDT 1h, 2022-01..2026-11)
#    and build the local BYTEX V2 Parquet snapshot under ./data/kangmochi-path-guarded-bracket/catalog-snapshot
dotnet run --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  download examples/community/kangmochi-path-guarded-bracket
dotnet run --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  build-catalog examples/community/kangmochi-path-guarded-bracket

# 3. Run the official BYTEX CLI backtest (reproduces result.json)
dotnet run --project src/Bytex.Cli -- \
  --plugins ./data/kangmochi-path-guarded-bracket/plugins \
  backtest --config examples/community/kangmochi-path-guarded-bracket/backtest.json \
  --output ./data/kangmochi-path-guarded-bracket/reports

# 4. Run the full 123-scenario Dual-Asset Path-Fragility Certificate + 2x2 Ablation + Determinism Proof
dotnet run --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  certificate examples/community/kangmochi-path-guarded-bracket

# 5. Run all 18 strategy xUnit tests and BYTEX's 14 ShippedExampleTests
dotnet test examples/community/kangmochi-path-guarded-bracket/Tests/PathGuardedBracket.Tests.csproj
dotnet test tests/Bytex.Cli.Tests --filter "FullyQualifiedName~ShippedExampleTests"

# 6. Run the independent accounting, provenance & lifecycle verifier + mutation self-test (Node.js 18+)
node examples/community/kangmochi-path-guarded-bracket/scripts/verify_replay.mjs --self-test \
  examples/community/kangmochi-path-guarded-bracket
```

---

## AI Disclosure

AI tooling assisted in design, implementation, adversarial audit, and verification scripting. Every build, unit test (`18/18`), `ShippedExampleTests` (`14/14`), `123`-scenario certificate run, official CLI execution, and independent accounting/mutation verification was executed and verified directly on `.NET 10.0.405` (Windows 11 x64) against BYTEX Engine `v1.0.1` (`0cc833d`).
