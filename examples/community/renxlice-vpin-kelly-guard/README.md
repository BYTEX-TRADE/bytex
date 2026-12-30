# VPIN-Gated Passive Liquidity Provision & Drawdown-Constrained Fractional Kelly (`renxlice-vpin-kelly-guard`)

A compiled, deterministic C# (.NET 10) community strategy plugin for **BYTEX Engine `v1.0.1`** that tackles two failure modes of short-horizon crypto mean-reversion strategies — **adverse selection during toxic order flow** and **drawdown spirals under fixed sizing** — strictly in fixed-point `decimal` arithmetic (zero `double`/`float` anywhere in the strategy assembly).

---

## 1. Trading Idea & Market Microstructure Motivation

Passive mean-reversion bids in spot crypto markets earn a small spread and reversion edge during balanced, liquidity-driven pullbacks, but suffer severe left-tail losses when informed order flow or liquidation cascades sweep straight through resting bids. Time-clock candles react only after the bar closes.

This strategy combines four composable, independently testable modules inside one compiled plugin:

1. **Volume-Clock VPIN Toxic-Flow Guard (`VpinVolumeClock`):**
   Implements Volume-Synchronized Probability of Informed Trading (Easley, Lopez de Prado, & O'Hara, 2012) in **volume time** rather than wall-clock time. Incoming bars are classified using deterministic fixed-point Bulk Volume Classification (blending intrabar body displacement with ATR-normalized close-to-close return through a bounded rational S-curve, `bvcSteepness = 4.0`) and partitioned across fixed volume buckets (`V = 1,238 BTC`, calibrated solely from the 2024 In-Sample median daily BTC volume `29,716.60 / 24`). Over a rolling window of `N = 40` buckets:
   - **Pre-Entry Gate (`VpinEntryCeiling = 0.37`, 2024 IS P75):** Refuses to quote new passive bids when VPIN signals toxic flow.
   - **Resting-Bid Cancellation:** If a passive limit bid is already resting in the book and VPIN rises to `>= 0.37` before fill, the strategy cancels the resting bid immediately to avoid adverse selection.
   - **Emergency Panic Flatten (`VpinPanicThreshold = 0.46`, 2024 IS P95, with 5-bucket `RecentSignedFlow <= -0.20`):** Immediately cancels working exits and flattens an open long when extreme adverse selling toxicity erupts.
2. **Passive Limit Execution + Maker/Taker Exit Brackets:**
   Instead of crossing the spread via bar-midpoint market orders, entries rest as passive `GTC` `Limit` bids `0.25 * ATR(14)` below bar close (with a 4-bar TTL cancel for stale bids). On fill, the strategy submits a reduce-only resting `Limit` take-profit at `max(rolling mean, fill + 2.6 * ATR)` and a reduce-only protective `StopMarket` stop-loss at `fill - 2.0 * ATR`, plus a 64-bar (16-hour) time-stop.
3. **Microstructure Cost-to-Edge Hurdle (`CostEdgeGate`):**
   Blocks entries whose expected reversion distance to the target does not clear `3.0x` the modeled round-trip friction (`22 bps` = `2 x 10 bps` Binance VIP0 spot fee + `2 bps` slippage buffer = `66 bps` minimum excursion).
4. **Bayesian-Prior Drawdown-Constrained Fractional Kelly (`DrawdownConstrainedKellySizer`):**
   Tracks realized PnL across the last `30` closed trades (`OnPositionClosed`), blends empirical win rate and payoff ratio with a conservative Bayesian prior (`p0 = 0.50`, `b0 = 1.25`, `weight = 10`), scales full Kelly `f* = p - (1 - p) / b` by `0.25x` bounded to `[0.25%, 1.50%]` equity risk per trade, linearly throttles risk down to `0.25x` as drawdown approaches `8%`, pauses for `16` bars after `3` consecutive losses, and halts new entries at `15%` strategy drawdown. Native BYTEX `OrderPolicy` limits (`maxExposure: 50%`, `maxOpenPositionsPerInstrument: 1`) act as an independent engine-level safety layer.

---

## 2. Market, Data & Reproducibility Specification

- **Engine Commit:** `0cc833dadc17d5e616a2109f1c7f184541184ab8` (BYTEX Engine `v1.0.1`, `.NET 10.0.405`)
- **Instrument & Venue:** `bx-market:v2/BINANCE/BTCUSDT` (spot cash account, `100,000 USDT` starting balance, `10 bps` maker / `10 bps` taker fees, `probSlippage: 0.25`, `fillModelSeed: 42`, `barVolumeShare: 0.10`, `closePositionsAtEnd: true`)
- **Candle Series:** `bx-candle:v2/BINANCE/BTCUSDT/minute/15/last/provider` (`15m` OHLCV bars)
- **Dataset Provenance:** Official public Binance Vision monthly spot archives (`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/`), verified against Binance's published `.CHECKSUM` SHA-256 files and recorded in `data/SHA256SUMS.txt`. No proprietary or redistributed data is committed; the single stdlib-only Python script below downloads, verifies every archive checksum, normalizes Binance's post-2025 microsecond timestamps to `unix_ms`, and builds three clean BYTEX Parquet catalogs:
  - **In-Sample Calibration (`2024`):** `2024-01-01 00:00:00` → `2024-12-31 23:45:00` (`35,136` bars)
  - **Primary Out-of-Sample (`2025` — `backtest.json` & `result.json`):** `2025-01-01 00:00:00` → `2025-12-31 23:45:00` (`35,040` bars)
  - **Untouched Holdout (`2026`):** `2026-01-01 00:00:00` → `2026-11-30 23:45:00` (`32,064` bars)

See [`RESEARCH_PROTOCOL.md`](RESEARCH_PROTOCOL.md) for the pre-registered split and ablation rules.

---

## 3. Exact Commands to Build, Test & Reproduce

Run all commands from the **repository root**:

### Step 1 — Run the 15 unit, determinism, reflection, and hostile-culture tests
```bash
dotnet test examples/community/renxlice-vpin-kelly-guard/tests/VpinKellyGuard.Tests/VpinKellyGuard.Tests.csproj
```
Verifies:
- Hand-derived fixed-point `VpinVolumeClock`, `CostEdgeGate`, `DrawdownConstrainedKellySizer`, and `DecimalMath.Sqrt` accuracy
- Byte-for-byte backtest determinism across independent runs
- Invariant formatting and backtest output under a hostile comma-decimal culture (`CommaDecimalCulture`, e.g. `id-ID` / `de-DE`)
- Reflection audit confirming **zero `double` or `float` fields, properties, or method signatures** anywhere in `VpinKellyGuard.dll`
- End-to-end integration proof that VPIN blocks toxic entries, pulls resting passive bids when toxicity arrives, and emergency-flattens open longs on panic spikes

### Step 2 — Download verified 2024–2026 Binance Vision data and build Parquet catalogs
```bash
dotnet build src/Bytex.Cli/Bytex.Cli.csproj
python examples/community/renxlice-vpin-kelly-guard/scripts/prepare_binance_vision_data.py
```

### Step 3 — Publish the C# strategy plugin
```bash
dotnet publish examples/community/renxlice-vpin-kelly-guard/src/VpinKellyGuard/VpinKellyGuard.csproj -c Release -o ./work/vpin-kelly-guard/plugins/VpinKellyGuard
```

### Step 4 — Reproduce the primary Out-of-Sample (`result.json`) and ablation runs
```bash
# Primary Out-of-Sample 2025 run (reproduces committed result.json identically)
dotnet run --project src/Bytex.Cli -- --plugins ./work/vpin-kelly-guard/plugins backtest --config examples/community/renxlice-vpin-kelly-guard/backtest.json --output ./reports

# Multi-year splits (In-Sample 2024 & Untouched Holdout 2026)
dotnet run --project src/Bytex.Cli -- --plugins ./work/vpin-kelly-guard/plugins backtest --config examples/community/renxlice-vpin-kelly-guard/backtest-in-sample-2024.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins ./work/vpin-kelly-guard/plugins backtest --config examples/community/renxlice-vpin-kelly-guard/backtest-holdout-2026.json --output ./reports

# Pre-registered 2025 OOS ablations & R8.25 intrabar order sensitivity
dotnet run --project src/Bytex.Cli -- --plugins ./work/vpin-kelly-guard/plugins backtest --config examples/community/renxlice-vpin-kelly-guard/ablation-no-vpin.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins ./work/vpin-kelly-guard/plugins backtest --config examples/community/renxlice-vpin-kelly-guard/ablation-no-kelly.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins ./work/vpin-kelly-guard/plugins backtest --config examples/community/renxlice-vpin-kelly-guard/ablation-market-exec.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins ./work/vpin-kelly-guard/plugins backtest --config examples/community/renxlice-vpin-kelly-guard/ablation-high-first.json --output ./reports
dotnet run --project src/Bytex.Cli -- --plugins ./work/vpin-kelly-guard/plugins backtest --config examples/community/renxlice-vpin-kelly-guard/ablation-low-first.json --output ./reports
```

---

## 4. Checkable Figures (`result.json` — Primary 2025 Out-of-Sample)

All figures below match `result.json` (`runId: "renxlice-vpin-kelly-oos-2025"`) in **USDT** (`startingBalance: 100,000.00 USDT`):

| Metric | Value in `result.json` | Units |
| --- | ---: | --- |
| Iterations (bars) | `35,040` | 15m bars |
| Total Orders | `1,192` | orders |
| Total Fills | `728` | fills |
| Closed Positions | `364` (open `0`) | positions |
| Faulted Strategies | `0` | count |
| Ending Balance | `86,191.00425211` | USDT |
| Net Realized PnL | `-13,808.99574789` (`-13.81%`) | USDT |
| Total Commissions (10 bps/side) | `12,475.04019549` | USDT |
| Max Drawdown | `13,922.00423949` (`13.91%`) | USDT |
| Win Rate | `37.9%` (`138` winners / `226` losers) | % |
| Sharpe Ratio | `-2.97` | annualized |
| Sortino Ratio | `-3.37` | annualized |
| Profit Factor | `0.58` | gross profit / gross loss |
| Expectancy | `-37.94` | USDT / trade |

---

## 5. Multi-Year Results & 5-Way Ablation Evidence (Reported Honestly)

### A. Multi-Year Generalization (Locked 2024 In-Sample Parameters, Unchanged Across All 3 Years)

| Split (102,240 total bars) | Closed Trades | Win Rate | Net PnL (USDT) | Commissions (USDT) | Gross PnL Before Fees (USDT) | Max Drawdown | Profit Factor |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **2024 In-Sample** (`35,136` bars) | `401` | `43.1%` | `-10,320.74` (`-10.32%`) | `13,146.26` | **`+2,825.52` (`+2.83%`)** | `14.66%` | `0.72` |
| **2025 Primary OOS** (`35,040` bars) | `364` | `37.9%` | `-13,809.00` (`-13.81%`) | `12,475.04` | `-1,333.96` (`-1.33%`) | `13.91%` | `0.58` |
| **2026 Holdout** (`32,064` bars) | `364` | `40.7%` | `-13,749.12` (`-13.75%`) | `11,056.16` | `-2,692.96` (`-2.69%`) | `14.33%` | `0.56` |

### B. Pre-Registered 2025 Out-of-Sample Ablation & R8.25 Intrabar Sensitivity Matrix

| Configuration (2025 OOS, `35,040` bars) | Closed Trades | Net PnL (USDT) | Commissions (USDT) | Max Drawdown | Sharpe | Profit Factor | Telemetry Highlight |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| **Full System (`backtest.json`)** | `364` | **`-13,809.00` (`-13.81%`)** | `12,475.04` | **`13.91%`** | **`-2.97`** | **`0.58`** | `vpinBlocked=34`, `vpinCanceledBids=1`, `costBlocked=802` |
| **No VPIN Guard (`ablation-no-vpin.json`)** | `352` | `-14,994.64` (`-14.99%`) | `10,261.33` | `15.16%` *(halted)* | `-3.92` | `0.48` | Breached 15% halt; 5-loss streak |
| **No Kelly / No DD Governor (`ablation-no-kelly.json`)** | `421` | `-37,601.87` (`-37.60%`) | `30,344.67` | `37.85%` | `-4.33` | `0.56` | Fixed 1% risk bled `2.7x` deeper drawdown |
| **Naive Market Orders (`ablation-market-exec.json`)** | `267` | `-15,121.03` (`-15.12%`) | `6,713.84` | `15.12%` *(halted)* | `-5.66` | `0.22` | Bar-midpoint market slippage crushed PF `0.58 -> 0.22` |
| **R8.25 Bound: `HighFirst` (`ablation-high-first.json`)** | `363` | `-14,112.52` (`-14.11%`) | `10,881.47` | `14.21%` | `-3.49` | `0.52` | `0.30%` spread vs `LowFirst` |
| **R8.25 Bound: `LowFirst` (`ablation-low-first.json`)** | `364` | `-13,809.00` (`-13.81%`) | `12,475.04` | `13.91%` | `-2.97` | `0.58` | Matches `OhlcPath` identically |

---

## 6. Key Empirical Findings & Honest Limitations

1. **Every protective component earns its keep out-of-sample:**
   - Adding the **VPIN toxic-flow guard** improved 2025 OOS net PnL by **`+1,185.64 USDT`**, reduced Max Drawdown from `15.16%` (halt breach) to `13.91%`, and improved Profit Factor (`0.48 -> 0.58`) and Sharpe (`-3.92 -> -2.97`).
   - Adding the **Drawdown-Constrained Fractional Kelly Governor** saved **`+23,792.87 USDT`** and cut Max Drawdown by **`23.94` percentage points** (`37.85% -> 13.91%`): when posterior Kelly turned negative (`FullKelly = -0.33`), the sizer automatically compressed position size to its floor and throttled risk as drawdown rose.
   - Switching from **market orders** to **passive limit bids + maker TP brackets** nearly tripled Profit Factor (`0.22 -> 0.58`) by eliminating BYTEX's bar-midpoint adverse slippage.
   - The **R8.25 `HighFirst` vs `LowFirst`** spread across 364 trades is only **`303.52 USDT` (`0.30%`)**, demonstrating low dependence on intrabar price-ordering assumptions.
2. **Fee friction dominates 15m spot mean-reversion at retail VIP0 tiers:**
   In 2024 In-Sample the strategy generated **`+2,825.52 USDT` (`+2.83%`) gross profit before fees**, yet `20 bps` round-trip retail spot commissions (`11k–13k USDT/year`) pushed net PnL negative in all three years (`-10.32%`, `-13.81%`, `-13.75%`). We intentionally did **not** curve-fit parameters on 2025/2026 to manufacture a synthetic positive equity curve; the clean empirical takeaway is that 15-minute spot mean-reversion requires either institutional maker fee rebates (`<= 2 bps`) or a coarser bar horizon with larger gross excursions.
3. **Bar-level BVC approximation:**
   Because public monthly archives provide 15m OHLCV bars rather than tick-by-tick trade prints, `VpinVolumeClock` estimates buy/sell volume splits via deterministic intrabar BVC. On live or archived tick feeds, swapping the classifier input to exact `TradeTick.Aggressor` signs is straightforward without changing the volume-clock or risk architecture.
