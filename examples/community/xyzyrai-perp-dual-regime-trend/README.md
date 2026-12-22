# ETHUSDT-PERP 4h Dual-Regime Perpetual Trend (`xyzyrai-perp-dual-regime-trend`)

A compiled C# `Strategy<PerpDualRegimeTrendConfig>` plugin for Binance USD-M perpetual futures (`bx-market:v2/BINANCE/ETHUSDT-PERP`, `Margin` account at `2x` default leverage, `Netting` OMS) combining multi-factor trend linearity and momentum filtering with volatility-targeted `decimal` position sizing and two-stage protective stop ratcheting.

## Strategy Logic

### 1. Multi-Factor Regime & Entry Filter (`4h` Bars)
- **Trend Alignment:** `EMA(21)` vs `EMA(55)` defines directional bias; close must confirm above `EMA(21)` and `KeltnerChannel(20, 1.5, 10).Middle` for longs (below both for shorts).
- **Trend Strength & Linearity:** Requires `ADX(14) >= 20` with matching `+DI` / `-DI` dominance and `LinearRegression(20).RSquared >= 0.25` with positive/negative slope alignment to avoid choppy sideways whipsaws.
- **Momentum & Exhaustion Guard:** `ChandeMomentumOscillator(14)` must confirm impulse (`>= +15` long, `<= -15` short) while `RSI(14)` blocks chasing already-stretched extremes (`<= 72` long, `>= 28` short).

### 2. Volatility-Targeted `decimal` Position Sizing & Risk Management
- **Per-Trade Risk Budget:** Allocates `1.5%` of free settlement balance divided by the `2.4 * ATR(14)` stop distance, capped at `70%` margin utilization times `1.80x` notional leverage cap, and quantized cleanly with `instrument.MakeQuantity(..., roundDown: true)`.
- **Protective Stop & Two-Stage Ratchet:**
  1. Immediately attaches a `reduceOnly` `StopMarket` order (`TriggerType.LastPrice`) at entry fill using the entry `ATR(14)` snapshot (`2.4x` ATR).
  2. On each eligible bar (both long and short paths), evaluates two independent stop candidates: (a) breakeven (`entry +/- 0.15 * ATR(14)`) once favorable excursion hits `1.5 * ATR(14)`, and (b) the `2.6 * ATR(14)` trailing stop (`bestExtreme -/+ 2.6 * ATR(14)`). Because the trail is checked on every eligible bar, it can tighten the stop via `ModifyOrder` (only when open and not pending) even before the `1.5 * ATR` breakeven trigger.
- **Regime Flip Exit & Cooldown:** Flattens early via `CancelAllOrders` + `CloseAllPositions` if `EMA(21)` crosses against the position alongside `CMO(14)` reversing past `+/- 25`, followed by a `3`-bar cooldown.

## Verified Backtest Results (`2025-01-01` to `2025-12-31`, Engine `1.0.1`)

- **Engine:** BYTEX Engine `1.0.1` (commit `9a6856b`, `.NET 10.0.405`)
- **Instrument:** `bx-market:v2/BINANCE/ETHUSDT-PERP` (`BINANCE`, Margin account, `2x` leverage, `100,000 USDT` starting balance, `ohlcPath` bar execution)
- **Sample:** `2,190` 4h bars (`2025-01-01T00:00:00Z` to `2025-12-31T20:00:00Z`)
- **Total Orders / Fills / Positions:** `124` orders / `122` fills / `61` closed positions (`0` open) — `23` long, `38` short
- **Win Rate:** `45.90%` (`28` winners, `33` losers)
- **Ending Balance:** `100,790.83 USDT` (`+790.83 USDT` / `+0.79%` net of `1,750.75 USDT` commissions)
- **Risk Metrics:** Max drawdown `10,488.13 USDT` (`10.49%`), Profit Factor `1.02`, Sharpe `0.10`, Sortino `0.17`, Expectancy `12.96 USDT`
- **Liquidation / Bounded Fills / Faults:** `0` liquidations, `0` bar-volume-bounded fills, `0` faulted strategies

## Source Dataset & Provenance

Twelve monthly Binance USD-M Futures kline archives (`ETHUSDT-4h-2025-01` through `2025-12`) from `https://data.binance.vision/data/futures/um/monthly/klines/ETHUSDT/4h/` normalized into `ETHUSDT-UM-4h-2025.csv` (`2,190` rows, normalized CSV SHA-256 `a0e9f2e22ec7f9588f1060a3ee944adc2e8fdb4c1ee671a8292050e4d67f9c20`):

| Month | Bars | ZIP Archive SHA-256 | Inner CSV SHA-256 |
|---|---:|---|---|
| 2025-01 | 186 | `c63b0fcfa075cfc73758db91937c52cc210e296bbeab43fb5dec3c72e9e46309` | `9c5c7a6158a96cad4fc8ddb2214a25ee8f65b0a346154e9ab5fce0695c36e26c` |
| 2025-02 | 168 | `2efcfcc9462e224cc3db85ec351b20b506873bfc2f65ca5648eb7a729046d5e6` | `655871388fa3d9689d5141b28819d87ec8d6fac1a76ed26c4571561dff64cd96` |
| 2025-03 | 186 | `19a5ff1803ac6354dd866712b21542d64fd60faab7575f2086cb5e5c5fb19ae0` | `b872c4ac93474eecfeab58d2921a08ea3d18b75d5faa79ff1147452d5961acd4` |
| 2025-04 | 180 | `19c96866fc3f924efad122f00af3eccee3a989aa755b30df02832ef8379c45c9` | `8f5d337a41ae005cd70e58d49b988a7eca1e4696a22468cf4a348cfb0f7f66e6` |
| 2025-05 | 186 | `7b57ec089df225787a1c22514d6bdf284011776835e19bd2ca0dde92b09e65e1` | `cf6ff9f5c8937d61d063eb0506da059a6b0a65f44668bb5f2d75115697c30091` |
| 2025-06 | 180 | `7a4cd2b299d15d9cfe2b2b4207ded726cd017a90d066f9edf69a43f53597e03e` | `976a90226922e63cdb5925aa061788637a98f9c1ea4f58a5aedf2850d3608e4d` |
| 2025-07 | 186 | `20a105ae46235428b1107c11720461665a27c793ab6c3bfc2b092afcba6a8ce0` | `3ea4b0f88eaef3c7d4be9f547863f26872576d3fd5a8ba74a11d765a467c1973` |
| 2025-08 | 186 | `e13d470b6124a59cfd45db41232d1b13a06fa5c66d8c08500ba28433254345f9` | `a5b2681974fddb24649f5a3aaa76feb8146e025d9e1281c1ff96e86479ea0298` |
| 2025-09 | 180 | `1a695c138e375386b77dfca64a17cc05ca74c60d8fd41e0c4c3d404aa103f72d` | `2e0b863928773a4b896f3d7ed50bccd6aafb1a66963e7fb2e34192fc6098721a` |
| 2025-10 | 186 | `b7fe5f547b6e7de15e9f1388acbbdc880051090a25ddc659622cc96e5fb79560` | `fa7694d960202e467d0db75f15515b6b2c048c68a61d3d4163276c7937fd7444` |
| 2025-11 | 180 | `f3929be77366ef7046b60a2ad79317ad99eda0715ae6883569fd8823031635cf` | `6442164aa87cc41865bc7c07040c23ca1ff7a07ae9c155f73f93ad41742e939d` |
| 2025-12 | 186 | `d82c09a24a82d25d5fa50422b5c6470931f6b111ccb658cfdf1cc02dc625d6db` | `697297ee0502c8b76aa0e81e36c19048a8fd266279875faf7c376fb6e1f52057` |

## Reproducing Locally

```bash
# 1. Build the strategy plugin assembly and run unit/determinism tests
dotnet build examples/community/xyzyrai-perp-dual-regime-trend/XyzyraiPerpDualRegime.csproj -c Release
dotnet test examples/community/xyzyrai-perp-dual-regime-trend/Tests/XyzyraiPerpDualRegime.Tests.csproj -c Release

# 2. Fetch Binance USD-M Futures instrument metadata and import 4h bars into ./catalog
dotnet run --project src/Bytex.Cli -c Release -- catalog fetch-instruments --venue BINANCE --instrument-type UsdMFutures -p ./catalog --quote USDT
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv \
  -p ./catalog -k bars -i "bx-market:v2/BINANCE/ETHUSDT-PERP" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/4/last/provider" \
  -f path/to/ETHUSDT-UM-4h-2025.csv --timestamp-format unix_ms

# 3. Copy the compiled plugin assembly and execute backtest
mkdir -p ./plugins
cp examples/community/xyzyrai-perp-dual-regime-trend/bin/Release/net10.0/XyzyraiPerpDualRegime.dll ./plugins/
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./plugins backtest \
  --config examples/community/xyzyrai-perp-dual-regime-trend/backtest.json --output ./reports
```
