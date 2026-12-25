# SpotCoreCrisisHedge — Dual-Venue Spot Core + Perpetual Crisis-Alpha & Volatility/Correlation Beta Hedger

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Plugin ID:** `newgodev.spot-core-crisis-hedge` (`SpotCoreCrisisHedge.dll`)
- **Strategy Type:** Native C# `Strategy<SpotCoreCrisisHedgeConfig>` plugin (`IPlugin`, 100% pure `decimal` math — zero IEEE-754 binary floating-point arithmetic)
- **Dual-Venue Architecture (Truly Separated Wallets, Standard Non-VIP Binance Fees):**
  - `BINANCE` (`accountType: "cash"`, `65,000 USDT`, `1.0x` unleveraged Spot, `0.10%` fee): `BTCUSDT`, `ETHUSDT`, `SOLUSDT`, `BNBUSDT`
  - `BINANCEUSDM` (`accountType: "margin"`, `35,000 USDT`, `2.0x` leverage, `liquidate: true`, `0.05%` taker / `0.02%` maker, real 8h `FundingRateUpdate`): `BTCUSDT-PERP`, `ETHUSDT-PERP`
- **Backtest Window:** `2022-01-01T00:00:00Z` → `2026-12-20T04:00:00Z` (5 full years across 2022 crypto winter, 2023–2024 bull expansion, 2025 choppy top, and 2026 bear market)

---

## 1. Trading Thesis & Dual-Venue Institutional Architecture

Spot-only crypto trend portfolios face an acute structural dilemma: staying invested through bull markets captures secular upside, yet slow trend exits absorb severe drawdowns during sudden systemic liquidations (e.g., May/Nov 2022, Aug 2024, 2026) and sit idle during prolonged bear markets. Conversely, static 1:1 delta-neutral cash-and-carry sacrifices all directional bull upside.

`SpotCoreCrisisHedge` resolves this trade-off with a **two-wallet, three-regime dynamic hedging engine** written in 100% pure `System.Decimal`:

1. **Unleveraged Volatility-Targeted 4-Major Spot Core (`BINANCE` Cash Wallet):**
   - Computes composite close-to-close + Parkinson range realized volatility (`30`/`180` 4h bars = `5d`/`30d`) and dual-horizon risk-adjusted momentum (`84`/`210` bars = `14d`/`35d`).
   - Allocates via a hysteretic conviction ramp (`enter >= 0.40 -> full 1.40`, hold until `< 0.05`) inversely scaled by effective annualized volatility (`16%` leg target, `25%` single-coin cap, `60%` total Spot cap inside the `65%` cash wallet) on a calm 4-day (`24`-bar) rebalance cadence (`6%` deadband).
2. **Cross-Asset Correlation Absorption Ratio & Rolling OLS Beta (`CrisisHedgeMath`):**
   - Computes the exact rolling 10-day (`60`-bar) **average pairwise Pearson correlation** $\bar{\rho}_{\text{sys}}$ across all 6 pairs of `{BTC, ETH, SOL, BNB}` ("correlations go to 1 in a crash") alongside the cross-asset 5d/30d volatility expansion ratio $\bar{V}$.
   - Tracks each Spot asset's 30-day (`180`-bar) rolling OLS beta $\beta_{i,\text{bench}}$ (`clamped [0.5, 2.0]`) to the `60/40 BTC/ETH` benchmark to compute exact live Spot portfolio beta $B_{\text{spot}}$.
3. **Three-Regime Perpetual Overlay (`BINANCEUSDM` Isolated Margin Wallet):**
   - **Regime 1 — Bull Positive-Carry Overlay:** When Spot is active, systemic stress is calm, and real 7-day benchmark funding (`SubscribeFundingRates` / `OnFundingRate`) clears `>= +0.00008 / 8h` (`~9% APR`), hedges `20%–40%` of Spot beta via `BTC/ETH-PERP` shorts — harvesting positive funding carry and dampening bull volatility while retaining `60%–80%` net upside (`0%` when funding is flat/negative).
   - **Regime 2 — Systemic Stress Beta-Neutralization:** As $\bar{V} \in [1.20, 1.70]$ or $\bar{\rho}_{\text{sys}} \in [0.72, 0.88]$ spikes (latched at `>= 0.85` until `<= 0.40`), ramps short `BTC/ETH-PERP` immediately on **every 4h bar** up to `1.00×` Spot beta at `0.05%` perp fees without liquidating Spot prematurely.
   - **Regime 3 — Bear Crisis-Alpha Short Overlay:** When Spot steps to cash (`<= 10%`) and both `BTC` and `ETH` trend `<= -0.55`, deploys a conservative `10%`-ann-vol short sleeve (`10%–25%` of total equity), strictly gated by a short-squeeze funding veto (`>= -0.00025/8h`, emergency cover `< -0.00050/8h`).
4. **Isolated-Wallet Liquidation Shield, Funding Tilt & Determinism:**
   - Tilts the `60/40 BTC/ETH` perp split `[45..75%]` toward whichever perpetual offers superior funding carry.
   - Enforces a strict isolated-wallet ceiling (`PerpNotional <= 1.25 × PerpWalletEquity`) plus an every-bar margin-health trim whenever `PerpWalletEquity / OpenPerpNotional < 0.55`, ensuring **`0` liquidations** even across abrupt `+60%` vertical rallies.
   - Synchronizes all 6 bar streams by `bar.EventTime` (100% intra-timestamp arrival-order invariant), applies a smooth portfolio drawdown hysteresis brake (`6% -> 12%` down to `0.40×`, recover `<= 3%`), and implements full `OnSave` / `OnLoad` / `OnReset` persistence.

---

## 2. Verified 5-Year Backtest Results & 6-Suite Rigor Matrix (`result.json`)

| Metric | Value |
|---|---:|
| Starting Combined Equity (`USDT`: `65k` `BINANCE` Cash + `35k` `BINANCEUSDM` Margin) | `100,000.00` |
| Ending Balance (`USDT`, realized) | `128,877.62` |
| Total PnL (`realized` + `unrealized`) | `$+41,249.29` (`+41.25%`) |
| Net Funding Collected (`USDT`, `7094` settlements) | `+3648.61` (`BTCUSDT-PERP` `+2257.67`, `ETHUSDT-PERP` `+1390.95`) |
| Max Drawdown | `13.87%` |
| Sharpe / Sortino / Win Rate | `0.61` / `0.89` / `40.7%` |
| Orders / Positions / Liquidations / Faults | `638` / `216` / `0` / `0` |
| `result.json` LF SHA-256 | `865035d01e9fd142009818ef69b5f2fde6108152f3fdd01e370ba2c1e5a1eef1` |

| Suite | Experiment | Return | Max DD | Sharpe | Funding (`USDT`) | Liquidations |
|---|---|---:|---:|---:|---:|---:|
| Official | **5y Dual-Wallet (`2022–2026`, standard non-VIP fees)** | `+41.25%` | `13.87%` | `+0.61` | `+3648.61` | `0` |
| 1 | **Zero-Funding Ablation** | `+33.02%` | `14.43%` | `+0.50` | `0.00` | `0` |
| 2 | **No-Hedge Ablation (pure Spot Core)** | `+57.07%` | `15.58%` | `+0.71` | `0.00` | `0` |
| 3a | **Strict In-Sample (`2022–2023` LUNA/FTX bear)** | `+3.44%` | `13.87%` | `+0.18` | — | `0` |
| 3b | **Strict Out-of-Sample (`2024–2026`)** | `+33.65%` | `12.28%` | `+0.92` | — | `0` |
| 5 | **2× Taker Fee Stress (`0.20%` Spot / `0.10%` Perp)** | `+36.84%` | `13.83%` | `+0.57` | — | `0` |
| 5 | **Reversed `data[]` Stream Order** | `+41.22%` | `13.87%` | — | — | `0` |

- **Key Economic Finding:** Real 8h funding adds **`+8.23pp`** total return and **`+0.11`** Sharpe over zero-funding; the dynamic Perp beta hedger cuts MaxDD from **`15.58%` -> `13.87%` (`-1.71pp`)** with `0` liquidations (transparently trading off part of the `2024–2025` bull upside vs unhedged Spot).
- **Determinism & Independent Verification:** `csv_diffs=[]`, `DETERMINISM_VERIFIED` and `VERIFY_OK` (`Decimal(50)` exact parity across both runs), **`24/24`** xUnit tests passing, **`20/20`** robustness runs profitable!

### 4-Offset Rebalance Cadence Sensitivity

| Rebalance Bar Offset | Return | Max DD | Sharpe |
|---|---:|---:|---:|
| `barOffset=0` | `+41.25%` | `13.87%` | `+0.61` |
| `barOffset=6` | `+23.15%` | `14.94%` | `+0.44` |
| `barOffset=12` | `+36.27%` | `12.61%` | `+0.61` |
| `barOffset=18` | `+24.09%` | `16.03%` | `+0.45` |

### 20-Run Robustness Matrix

| Run | Return | Max DD | Sharpe | Liquidations |
|---|---:|---:|---:|---:|
| `carryMax_32` | `+41.67%` | `13.87%` | `+0.61` | `0` |
| `carryMax_48` | `+41.37%` | `13.87%` | `+0.61` | `0` |
| `corrSt_068` | `+52.94%` | `12.66%` | `+0.70` | `0` |
| `corrSt_076` | `+34.15%` | `14.43%` | `+0.53` | `0` |
| `fastVol_24` | `+38.58%` | `13.74%` | `+0.58` | `0` |
| `fastVol_36` | `+44.92%` | `13.36%` | `+0.62` | `0` |
| `longTr_180` | `+44.68%` | `12.42%` | `+0.61` | `0` |
| `longTr_240` | `+45.93%` | `13.11%` | `+0.68` | `0` |
| `rebInt_18` | `+36.52%` | `13.53%` | `+0.59` | `0` |
| `rebInt_30` | `+26.19%` | `14.30%` | `+0.44` | `0` |
| `shortTr_72` | `+28.56%` | `14.03%` | `+0.49` | `0` |
| `shortTr_96` | `+75.18%` | `13.65%` | `+0.91` | `0` |
| `slowVol_150` | `+44.45%` | `13.74%` | `+0.63` | `0` |
| `slowVol_210` | `+31.95%` | `13.90%` | `+0.50` | `0` |
| `spotVol_13` | `+27.08%` | `14.28%` | `+0.47` | `0` |
| `spotVol_19` | `+53.21%` | `14.00%` | `+0.68` | `0` |
| `stream_reversed` | `+41.22%` | `13.87%` | `+0.61` | `0` |
| `two_x_fees` | `+36.84%` | `13.83%` | `+0.57` | `0` |
| `volSt_110` | `+39.87%` | `13.84%` | `+0.58` | `0` |
| `volSt_130` | `+43.06%` | `14.44%` | `+0.62` | `0` |

---

## 3. Exact Reproduction Instructions

All commands run from the `BYTEX-TRADE/bytex` repository root (`.NET 10 SDK`):

```bash
# 1. Fetch 5-year Binance Spot (BINANCE) + USD-M Perpetual (BINANCEUSDM) + 8h Funding catalog
dotnet run --project examples/community/newgodev-spot-core-crisis-hedge/tools/FetchCatalog.csproj -- \
  --output ./catalog --start 2022-01-01T00:00:00Z --end 2026-12-20T04:00:00Z

# 2. Run all 24 xUnit unit & dual-venue integration tests
dotnet test examples/community/newgodev-spot-core-crisis-hedge/tests/SpotCoreCrisisHedge.Tests.csproj

# 3. Build Release plugin and run 5-year dual-venue backtest
dotnet build examples/community/newgodev-spot-core-crisis-hedge/SpotCoreCrisisHedge.csproj -c Release -o ./plugins/spot-core-crisis-hedge
dotnet run -c Release --project src/Bytex.Cli -- \
  --plugins ./plugins/spot-core-crisis-hedge \
  backtest \
  --config examples/community/newgodev-spot-core-crisis-hedge/backtest.json \
  --output ./reports

# 4. Run independent Decimal(50) verifier
python examples/community/newgodev-spot-core-crisis-hedge/verify.py ./reports/result.json
```

- **Committed LF `result.json` SHA-256:** `865035d01e9fd142009818ef69b5f2fde6108152f3fdd01e370ba2c1e5a1eef1`

---

## 4. Risks & Limitations

- **Cross-Wallet Collateral Separation:** Keeping Spot (`65%`) and Futures (`35%`) strictly isolated eliminates cross-collateral liquidation illusion, but means sustained multi-year bull rallies without manual capital rebalancing can eventually cap perp hedge sizing via the `1.25×` isolated-wallet safety ratio.
- **Discrete 4-Hour Bar Execution:** All orders simulate full non-VIP Binance taker fees (`0.10%` Spot / `0.05%` Perp) at `bar.Close` under `BarExecutionMode.OhlcPath`; live deployments during extreme liquidation cascades should incorporate order-book liquidity checks and exchange rebalancing workflows.

---

## 5. AI Disclosure

AI assistance was used to help draft code, tests, verification scripts, and documentation; all quantitative logic, pure-`decimal` invariants, dual-venue accounting, ablations, and multi-year backtest outputs are built, tested, and verified directly against BYTEX `v1.0.1` (`0cc833da`).
