# Path-Guarded Compression Bracket (`Intrabar Path-Fragility Certificate`)

A compiled C# community strategy and **5-mode intrabar path-fragility certificate** for **BYTEX Engine `1.0.1`** (`0cc833d`).

## 1. Research Question & Hypothesis

Bar-based backtests of resting breakout brackets routinely hide two simulator assumptions:

1. **Intrabar path ambiguity & corner-jump inflation:** A candle reports `(Open, High, Low, Close)` without stating which extreme happened first, and 4-point corner jumps (`OhlcPath`) can trigger a resting `StopLimit` entry and immediately fill its newly activated OTO take-profit at the candle's outer extreme rather than at the limit price.
2. **Single-bar volume budget contention:** Under BYTEX's `BarVolumeShare` (`0.10` default), one bar carries **one** shared liquidity budget across its entire path. When an entry and a same-bar exit share a thin candle, `WholeFills` hides partial-fill spillover and adverse forced exits.

**Falsifiable hypothesis (pre-registered before running on real data):**
A volatility-compression breakout system using venue-native OTO/OCO `StopLimit` brackets on **Binance Spot `SOLUSDT` (1h)** will exhibit severe intrabar path divergence and heavy losses when unguarded (`Control`), whereas adding two strictly causal risk rules (**Path-Fragility Gate** + **Single-Bar Volume Cap**, `Guarded`) will:
- materially shrink the **`HighFirst` vs `LowFirst` path dispersion** on unseen holdout data,
- eliminate **phantom corner-jump profit** when verified under `TickSizePath`, and
- expose the exact `BarVolumeShare` capacity cliff and fee sensitivity honestly rather than hiding them.

---

## 2. Market, Dataset Provenance & Pre-Registered Split

| Field | Value |
| :--- | :--- |
| **BYTEX Engine** | `v1.0.1` (commit `0cc833d`) |
| **Market / Instrument** | `bx-market:v2/BINANCE/SOLUSDT` (Spot, `PriceIncrement = 0.01`, `SizeIncrement = 0.001`, `MinQuantity = 0.001`) |
| **Candle Series** | `bx-candle:v2/BINANCE/SOLUSDT/hour/1/last/provider` (`1h` real bars) |
| **Source** | Official public Binance Vision monthly spot archives (`https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/1h/SOLUSDT-1h-YYYY-MM.zip`), 59 months (`2022-01` through `2026-11`), **43,079 verified hourly bars** (`2022-01-01T01:00:00Z` → `2026-12-01T00:00:00Z`). |
| **Archive Verification** | All 59 raw ZIP SHA-256 digests pinned in [`manifest.sha256`](./manifest.sha256). |
| **Pinned Catalog Revision** | `BA4EE475299E368E6AEB2302865D2DF649D405B4FCB7E14AA764B93BCDBCA23F` (verified via `ArchiveSnapshot.CreateAsync` and enforced in `backtest.json`). |
| **Development Split** | `2022-01-01` → `2024-12-31` (**26,302 bars**). |
| **Untouched Holdout Split** | `2025-01-01` → `2026-11-30` (**16,776 bars**). Parameters were frozen before running Holdout; no parameter was re-tuned after viewing Holdout results. |
| **Starting Balances** | `100,000.00 USDT`, `0.000 SOL` (`Cash`, `Netting`). |
| **Base Fee / Fill Model** | `0.10%` (`0.001`) per fill (`PercentFeeModel`), `FillSizing = AvailableSize`, `BarVolumeShare = 0.10`, `BarExecution = TickSizePath`, `MaxBarWalkSteps = 10,000`, `FillModelSeed = 42`. |

**Why `SOLUSDT` (tick `0.01`) instead of `BTCUSDT`?** At SOL's historical price range (~10–260 USDT), 100% of the 43,079 hourly candles walk tick-by-tick within BYTEX's default `MaxBarWalkSteps = 10,000` (`BarsNotWalked = 0`), while lowering the bound to `500` organically triggers `BarsNotWalked = 3,341` (`Applied = [barWalkBounded;tickSizePath]`), allowing direct measurement of walk-bounding sensitivity.

---

## 3. Strategy Rules & Risk Architecture (100% Causal, Exact `decimal`)

Implemented in [`PathGuardedBracketStrategy.cs`](./PathGuardedBracketStrategy.cs) with zero `double`/`float` arithmetic on prices, quantities, or balances and strict `CultureInfo.InvariantCulture` formatting:

1. **Trend & Volatility Compression Signal (closed bars only):**
   - Macro uptrend: `Close > EMA(200)`.
   - Volatility compression: `ATR(14) / ATR(50) <= 0.90`.
2. **Venue-Native OTO/OCO `StopLimit` Bracket (`OrderFactory.BracketOrder`):**
   - `EntryTrigger = CeilToTick(max(HighestHigh(12) + 0.10 * ATR(14), Close + 2 ticks))`
   - `EntryLimitCap = CeilToTick(EntryTrigger + 0.35 * ATR(14))` (protects against runaway wick slippage)
   - `StopLoss (StopMarket) = FloorToTick(EntryTrigger - 1.15 * ATR(14))`
   - `TakeProfit (Limit) = CeilToTick(EntryTrigger + 1.90 * ATR(14))`
3. **Original Causal Risk Rule — Path-Fragility Gate (`EnableFragilityGate = true`):**
   - **Intrabar Ambiguity Clearance:** Computes `recentMaxRange = max(High - Low)` and `recentMedianRange = median(High - Low)` over the prior 24 closed bars. Skips any setup where `TP - SL < 1.25 * recentMaxRange` or `min(TP - Entry, Entry - SL) < 1.50 * recentMedianRange`.
   - **Causal Single-Bar Volume Cap:** Caps order quantity at `0.04 * medianVolume(24)` — less than half of BYTEX's default `0.10` `BarVolumeShare`, preserving headroom if entry and exit occur inside one bar.
4. **Position Sizing & Portfolio Protections:**
   - Risk-sized to `1.0%` of current equity at stop-loss, capped at `35%` max spot notional and available free USDT (with fee buffer).
   - **Entry Expiry:** Unfilled resting brackets cancel after `6` closed bars.
   - **Hard Time-Stop:** Open positions flatten after `48` closed bars.
   - **Drawdown Circuit Breaker:** Halts new entries if peak-to-trough equity drawdown reaches `15%`.

Custom `IPerformanceStatistic` figures ([`PathFragilityStatistics.cs`](./PathFragilityStatistics.cs)) — `CommissionDragPct`, `SameBarExitPct`, `WorstTradeReturnPct`, `NetToFeeRatio`, and `TurnoverMultiple` — attach natively via `BacktestEngineConfig.Statistics`.

---

## 4. Official CLI Baseline Results (`result.json`, Full 2022–2026)

From the unedited [`result.json`](./result.json) produced by `bytex --plugins ... backtest --config ...`:

| Metric | Value (USDT / Units) |
| :--- | ---: |
| **Period** | `2022-01-01T01:00:00Z` → `2026-12-01T00:00:00Z` (`43,079` bars) |
| **Starting Account Value** | `100,000.00 USDT`, `0.000 SOL` |
| **Ending Account Value** | **`103,906.68727749 USDT`**, `0.000 SOL` |
| **Net Realized PnL** | **`+3,906.68727749 USDT` (`+3.91%`)** |
| **Total Commissions Paid** | `3,130.65773251 USDT` (`3.13%` of starting equity) |
| **Maximum Drawdown** | `3,985.19070768 USDT` (**`3.78%`**) |
| **Orders / Fills / Closed Positions** | `258` orders / `88` fills / **`44` closed positions** (`0` open) |
| **Win Rate / Profit Factor** | `52.27%` (`23` winners / `21` losers) / `1.40` |
| **Sharpe / Sortino / Expectancy** | `0.38` / `0.75` / `+88.79 USDT` per closed position |
| **Applied Engine Capabilities** | `tickSizePath` (`BarsNotWalked = 0`, `BoundedFills = 0`) |
| **Determinism SHA-256 (fresh1 = fresh2 = Reset)** | `70aec81fc2c55af685e0875b7daf9a200160683fa7590e7359f3463d64f576d9` |

---

## 5. Intrabar Path-Fragility Certificate (87 Pre-Registered Scenarios)

Full machine-readable output is in [`certificate.csv`](./certificate.csv).

### A. 5-Mode Path-Fragility Matrix: Control (`Gate=false`) vs Guarded (`Gate=true`)

| Split | Variant | `OhlcPath` | `TickSizePath` (`10k`) | `HighFirst` | `LowFirst` | `CloseOnly` | Path Dispersion (`\|HF-LF\|`) | Worst-Case Path | Trades (`Tick`) | Max DD (`Tick`) |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **Development** (`2022–2024`) | Control | `-14.48%` | `-14.77%` | `-15.07%` | `-14.43%` | `-16.15%` | `0.65%` (`$646.23`)* | `-15.07%` | 210 | `15.34%` |
| **Development** (`2022–2024`) | **Guarded** | `+4.77%` | **`+3.14%`** | **`+1.71%`** | `+4.26%` | `+1.10%` | `2.55%` (`$2,550.19`) | **`+1.71%`** | 25 | **`2.23%`** |
| **Holdout** (`2025–2026`) | Control | `-7.14%` | `-9.54%` | `-11.38%` | `-7.21%` | `-12.85%` | `4.18%` (`$4,177.72`) | `-11.38%` | 137 | `11.61%` |
| **Holdout** (`2025–2026`) | **Guarded** | `+1.11%` | **`+0.74%`** | **`+0.45%`** | `+1.11%` | `-0.90%` | **`0.66%` (`$663.97`)** | **`+0.45%`** | 19 | **`1.71%`** |
| **Full** (`2022–2026`) | Control | `-14.48%` | `-14.77%` | `-15.07%` | `-14.43%` | `-16.15%` | `0.65%` (`$646.23`)* | `-15.07%` | 210 | `15.34%` |
| **Full** (`2022–2026`) | **Guarded** | `+5.94%` | **`+3.91%`** | **`+2.16%`** | `+5.41%` | `+0.19%` | `3.25%` (`$3,253.82`) | **`+2.16%`** | 44 | **`3.78%`** |

*\*Note: In Development and Full, Control hit the 15% drawdown circuit breaker across all modes, artificially capping Control's dispersion. In **Holdout** (where Control never hit the 15% breaker), Control's unmasked path dispersion was **`4.18%` (`$4,177.72`)**, which the causal Fragility Gate reduced by **84%** to **`0.66%` (`$663.97`)**.*

**Three structural engine findings revealed by the matrix:**
1. **`OhlcPath` inflates returns by `+2.03%` over `TickSizePath` on Full (`+5.94%` vs `+3.91%`):** Corner jumps fill newly activated OTO take-profit legs at the bar's `High` extreme (`Taker`), whereas `TickSizePath` walks price tick-by-tick and fills honestly at the resting `Limit` price (`Maker`).
2. **Why `HighFirst` is the worst-case path (`+2.16%`) and `LowFirst` is optimistic (`+5.41%`) for Buy-Stop brackets:** Under `HighFirst` (`O → H → L → C`), price breaks up to `High` first, triggers the Buy-Stop and activates its OTO stop-loss, then reverses to `Low` and stops out inside the same bar (`SameBarExitPct = 34.0%`). Under `LowFirst` (`O → L → H → C`), price visits `Low` *before* the Buy-Stop exists.
3. **`MaxBarWalkSteps` sensitivity:** Default `10,000` matches `100,000` identically (`BarsNotWalked = 0`), whereas tightening to `500` jumps `3,341` bars (`Applied = [barWalkBounded;tickSizePath]`), causing Control's Holdout loss to appear `1.04%` better (`-8.50%` vs `-9.54%`) solely from walk bounding.

### B. Single-Bar Volume Budget Capacity Stress (`BarVolumeShare`, `TickSizePath`, Full 2022–2026)

| `FillSizing` / `BarVolumeShare` | Guarded Return | Guarded Max DD | Guarded `BoundedFills` | Guarded `BoundedQty` (SOL) | `Applied` |
| :--- | ---: | ---: | ---: | ---: | :--- |
| `WholeFills` (`null`) | `+3.91%` | `3.78%` | `0` | `0.000` | `tickSizePath` |
| `AvailableSize` (`0.10`, default) | `+3.91%` | `3.78%` | `0` | `0.000` | `tickSizePath` |
| `AvailableSize` (`0.02`) | `+3.92%` | `3.76%` | `2` | `963.401` | `partialFills;tickSizePath` |
| `AvailableSize` (`0.005`) | `+3.05%` | `4.09%` | `33` | `22,315.174` | `partialFills;tickSizePath` |
| `AvailableSize` (`0.001`) | **`-0.10%`** | **`7.78%`** | **`256`** | **`37,964.385`** | `partialFills;tickSizePath` |

At `BarVolumeShare = 0.001` (equivalent to scaling capital ~100× against 1h spot bar liquidity), single-bar budget contention drives `256` bounded fills, doubles drawdown (`3.78% → 7.78%`), and erases net return (`-0.10%`).

### C. Fee & Probabilistic FillModel Stress (`TickSizePath`)

| Scenario | Development (`2022–2024`) | Untouched Holdout (`2025–2026`) | Full (`2022–2026`) |
| :--- | ---: | ---: | ---: |
| **0.5× Fees (`5 bps`)** | `+4.02%` (DD `1.90%`) | `+1.41%` (DD `1.64%`) | `+5.49%` (DD `3.26%`) |
| **1.0× Fees (`10 bps`, baseline)** | `+3.14%` (DD `2.23%`) | `+0.74%` (DD `1.71%`) | `+3.91%` (DD `3.78%`) |
| **2.0× Fees (`20 bps`)** | `+1.41%` (DD `3.11%`) | **`-0.59%`** (DD `1.84%`) | `+0.81%` (DD `4.81%`) |
| **Probabilistic FillModel (`probLimit=0.75, probSlip=0.25`, Seed `42` & `101`)** | `+3.14%` (identical) | `+0.74%` (identical) | `+3.91%` (identical) |

**Honest engine note on `FillModel` seeds:** Both `seed = 42` and `seed = 101` produced identical results because `ProbSlippage` in `OrderMatchingEngine` applies to `Market` orders (Guarded had `0` time-stopped market exits) and `ProbFillOnLimit` only rolls when price touches a limit without trading through it (under `TickSizePath`, every filled TP limit was traded through, and `ProbFillOnStop` defaults to `1.0`).

---

## 6. Independent Replay Verification (Zero BYTEX Engine Code)

[`scripts/verify_replay.mjs`](./scripts/verify_replay.mjs) parses the 59 raw Binance Vision ZIPs directly in Node.js (zero npm dependencies, fixed-point `BigInt` 1e-8 arithmetic) and audits [`result.json`](./result.json) completely outside BYTEX:

```text
Raw ZIPs verified:      59 archives (43079 hourly bars)
Fills audited:          88 / 88 (100% inside raw [Low, High])
Independent Ending USDT:103906.68727749  | BYTEX: 103906.68727749  | diff=0.00000000
Independent Total PnL:  3906.68727749    | BYTEX: 3906.68727749    | diff=0.00000000
Independent Fees:       3130.65773251    | BYTEX: 3130.65773251    | diff=0.00000000
Independent Ending SOL: 0.00000000 (flat)
Violations:             0
```

---

## 7. Honest Limitations

1. **Modest Holdout return & sample size:** Untouched Holdout (`2025–2026`) produced `+0.74%` (`+739.97 USDT`) across `19` trades (`Sharpe = 0.22`) at `10 bps` and turned **`-0.59%`** under `2×` fees (`20 bps`) and **`-0.90%`** under `CloseOnly`. This is a conservative, low-turnover (`44` trades over ~5 years) risk-study strategy, not a high-Sharpe alpha claim.
2. **Bar-level simulation bounds:** Even `TickSizePath` walks synthesized OHLC anchors rather than real exchange trade/L2 queues; real order-book queue priority, stop-limit non-fills during violent gaps, and market impact at institutional size are not modeled here.
3. **Long-only spot regime exposure:** By design (`Close > EMA(200)` on Spot `SOLUSDT`), the strategy sits flat in sustained bear markets and holds no short-side hedge.

---

## 8. Exact Reproduction Steps (From Repository Root)

All commands assume `.NET 10 SDK` (`10.0.100+`) from the repository root (`0cc833d`).

```sh
# 1. Build the strategy plugin (Release) and stage the plugin DLL
dotnet build -c Release examples/community/kangmochi-path-guarded-bracket/Kangmochi.PathGuardedBracket.csproj
mkdir -p examples/community/kangmochi-path-guarded-bracket/plugins
cp examples/community/kangmochi-path-guarded-bracket/bin/Release/net10.0/Kangmochi.PathGuardedBracket.dll \
   examples/community/kangmochi-path-guarded-bracket/plugins/

# 2. Download the 59 official Binance Vision SOLUSDT 1h archives (verified against manifest.sha256)
#    and build the pinned Parquet snapshot under ./data/kangmochi-path-guarded-bracket/catalog-snapshot
dotnet run --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  download examples/community/kangmochi-path-guarded-bracket
dotnet run --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  build-catalog examples/community/kangmochi-path-guarded-bracket

# 3. Run the official BYTEX CLI backtest (reproduces result.json)
dotnet run --project src/Bytex.Cli -- \
  --plugins examples/community/kangmochi-path-guarded-bracket/plugins \
  backtest --config examples/community/kangmochi-path-guarded-bracket/backtest.json \
  --output ./data/kangmochi-path-guarded-bracket/reports

# 4. Run the complete 87-scenario Path-Fragility Certificate + Determinism Proof (reproduces certificate.csv)
dotnet run --project examples/community/kangmochi-path-guarded-bracket/Runner/CertificateRunner.csproj -- \
  certificate examples/community/kangmochi-path-guarded-bracket

# 5. Run the strategy xUnit test suite (12 tests) and BYTEX ShippedExampleTests (14 tests)
dotnet test examples/community/kangmochi-path-guarded-bracket/Tests/PathGuardedBracket.Tests.csproj
dotnet test tests/Bytex.Cli.Tests --filter "FullyQualifiedName~ShippedExampleTests"

# 6. Run the zero-BYTEX-code independent fill & accounting verifier (Node.js 18+)
node examples/community/kangmochi-path-guarded-bracket/scripts/verify_replay.mjs \
  examples/community/kangmochi-path-guarded-bracket
```

---

## AI Disclosure

AI tooling assisted in scaffolding, test generation, and verification scripting. Every build, unit test, 87-scenario backtest run, official CLI execution, and independent replay check was run and verified directly on `.NET 10.0.405` (Windows 11 x64) against BYTEX Engine `v1.0.1` (`0cc833d`).
