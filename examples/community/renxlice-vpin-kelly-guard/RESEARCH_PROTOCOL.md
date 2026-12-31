# Pre-Registered Research Protocol — `renxlice-vpin-kelly-guard`

This protocol is locked **before** running out-of-sample (2025) or untouched holdout (2026) backtests.

## 1. Research Hypothesis

Short-horizon mean-reversion strategies in spot crypto markets suffer severe left-tail drawdowns when informed institutional order flow or liquidation cascades sweep through resting bids.

We test two microstructure and capital-preservation mechanisms implemented strictly in fixed-point `decimal` arithmetic:

1. **Volume-Clock VPIN Guard (`VpinVolumeClock`):** Measuring order-flow toxicity in volume time (Easley, Lopez de Prado, & O'Hara, 2012) to block mean-reversion entries during toxic flow (`VPIN >= VpinEntryCeiling`) and flatten open long positions during adverse panic spikes (`VPIN >= VpinPanicThreshold` with negative short-horizon signed flow).
2. **Bayesian-Prior Drawdown-Constrained Fractional Kelly (`DrawdownConstrainedKellySizer`) + Microstructure Cost Gate (`CostEdgeGate`):** Sizing positions dynamically from posterior win-rate/payoff estimates with an equity drawdown throttle, consecutive-loss cooldown, and minimum expected excursion hurdle (`>= 2.5x` round-trip fee + slippage).

## 2. Dataset & Split Governance

- **Source:** Official Binance Public Vision archive (`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/15m/`), verified against Binance's published `.CHECKSUM` SHA-256 files.
- **Instrument:** `bx-market:v2/BINANCE/BTCUSDT` (spot cash account, `100,000 USDT` starting balance, `10 bps` maker / `10 bps` taker fees, `probSlippage: 0.25`, `fillModelSeed: 42`, `barVolumeShare: 0.10`, `closePositionsAtEnd: true`).
- **Splits:**
  - **In-Sample (`2024-01-01` to `2024-12-31`):** Used strictly to anchor the volume-clock bucket size `VpinBucketVolume = round(medianDailyVolume2024 / 24) = 1,238 BTC` and empirical VPIN toxicity quantiles (`bvcSteepness = 4.0`, `VpinEntryCeiling = 0.37` ≈ P75, `VpinPanicThreshold = 0.46` ≈ P95). No brute-force grid search is run on OOS or Holdout.
  - **Primary Out-of-Sample (`2025-01-01` to `2025-12-31`):** Locked parameters evaluated once in `backtest.json` (producing the submitted `result.json`) alongside pre-registered ablation and intrabar execution sensitivity controls.
  - **Untouched Second Holdout (`2026-01-01` to `2026-11-30`):** Evaluated once with the exact same locked parameters; results are reported as-is without re-tuning.

## 3. Pre-Registered Evaluation Matrix (2025 OOS)

All five runs use the exact same compiled `VpinKellyGuard.dll` plugin and identical catalog:

| Config | Purpose | Difference from Primary |
| --- | --- | --- |
| `backtest.json` | Primary OOS system | Full VPIN + Kelly + Drawdown Governor + Cost Gate (`ohlcPath`) |
| `ablation-no-vpin.json` | VPIN ablation control | `enableVpinGate: false`, `enableVpinEmergencyExit: false` |
| `ablation-no-kelly.json` | Sizing/governor control | `enableKellySizing: false`, `enableDrawdownGovernor: false` (fixed 1.0% risk) |
| `ablation-market-exec.json` | Execution mode control | `usePassiveLimitExecution: false` (market orders vs passive limit bids & brackets) |
| `ablation-high-first.json` | Intrabar order bound (R8.25) | `barExecution: "highFirst"` |
| `ablation-low-first.json` | Intrabar order bound (R8.25) | `barExecution: "lowFirst"` |

## 4. Reporting Commitment

All results — whether positive, flat, or negative after 20 bps round-trip fees — are reported verbatim from the BYTEX Engine's `result.json` output, including fill count, net PnL, total fees, maximum drawdown, Sharpe/Sortino ratios, and `HighFirst` vs `LowFirst` sensitivity spread.
