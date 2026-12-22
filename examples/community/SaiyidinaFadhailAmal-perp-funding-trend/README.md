# Long-Short Perpetual Trend & Realized Funding-Carry Alignment (`PerpFundingTrend`)

A deterministic, multi-contract C# (`Strategy<PerpFundingTrendConfig>`) strategy for **BYTEX Engine 1.0.1** trading four liquid **Binance USD-M Perpetual** contracts (`BTCUSDT-PERP`, `ETHUSDT-PERP`, `SOLUSDT-PERP`, `BNBUSDT-PERP`) on a **`MarginAccount`** (`OmsType = Netting`, `DefaultLeverage = 2x`, `Liquidate = true`).

Unlike spot-only or price-only strategies, `PerpFundingTrend` subscribes to **both** synchronized 4-hour perpetual OHLCV `Bar` streams (`SubscribeBars`) **and** real 8-hour `FundingRateUpdate` streams (`SubscribeFundingRates` → `OnFundingRate`), accounting for **8,284 realized funding settlements** directly in BYTEX's `SimulatedExchange` (`applied: ["funding"]`).

---

## 1. Strategy Idea & Economic Rationale

Crypto perpetual futures exhibit two structural alpha/risk drivers that spot markets cannot exploit:

1. **Two-Sided Macro Trend Persistence (Long & Short):** Persistent multi-week directional regimes allow shorting confirmed bear markets instead of sitting idle in cash or absorbing `-60%+` drawdowns.
2. **Perpetual Funding-Rate Crowding & Carry Asymmetry:** During euphoric bull spikes, annualized 8-hour funding rates regularly exceed `+50%` to `+150% APR`, bleeding long holders and heralding crowded liquidation cascades. Conversely, during downtrends, persistent positive retail funding *pays* disciplined trend shorts (`+$2,018.01` collected on short legs in this 35-month backtest).

### Mechanism (100% Fixed-Point `decimal`, Zero `double`/`float`)

1. **Multi-Contract Timestamp Barrier:** Ignores forming revisions (`bar.IsRevision == true`) and evaluates the 4-contract cross-section only when all contracts have closed the identical 4-hour bar timestamp (`ts`).
2. **Dual-Horizon Directional Filter (per contract):**
   - **Confirmed Long (`+1`):** `Close > SlowEma(168)` **and** `FastEma(42) > SlowEma(168)` **and** 28-day lookback return `R_168 > 0` (`42` bars = 7d, `168` bars = 28d).
   - **Confirmed Short (`-1`):** `Close < SlowEma(168)` **and** `FastEma(42) < SlowEma(168)` **and** `R_168 < 0`.
   - **Neutral (`0`):** Mixed regime → flat (`0%` exposure).
3. **Realized Funding-Rate Crowding Gate & Carry Scaling (`OnFundingRate`):**
   - Tracks a rolling 9-settlement (`72h`) mean realized 8h funding rate $\bar{f}_i$ per contract.
   - Let adverse funding $a_i = \text{dir}_i \cdot \bar{f}_i$ (positive when our direction *pays* funding).
   - **Crowding Veto:** If $a_i > 0.0005$ (`5 bps / 8h` $\approx$ `54.8% APR`), the leg is vetoed to `0%` weight.
   - **Carry-Drag Scaling:** If $0.0002 < a_i \le 0.0005$ (`2–5 bps / 8h`), the leg's risk weight is scaled to `0.65x`; legs with neutral or favorable carry receive full `1.00x`.
4. **Inverse-Volatility Parity & Volatility Targeting:**
   - Computes realized daily volatility via `DecimalMath.Sqrt(mean(r^2)) * DecimalMath.Sqrt(6)` over `60` bars (`10d`), floored at `0.5%/day`.
   - Allocates risk weights proportional to `carryScale_i / dailyVol_i`, scaled to target `2.5%` daily portfolio volatility, capped at `1.20x` gross leverage and `45%` single-contract weight.
5. **Two-Pass Risk-First Execution & Restart-Safe Drawdown Throttle:**
   - Scheduled 48-hour (`12`-bar) rebalance with a `6%` same-side weight deadband (full exits and direction flips always bypass).
   - **Pass 1** submits all exits, trims, and the closing half of direction flips with `reduceOnly: true` to release margin first; **Pass 2** (`OnOrderFilled` callback) opens or expands legs within a `92%` free-margin safety buffer.
   - **Drawdown Throttle (`OnSave`/`OnLoad`):** Engages `0.50x` gross exposure at `10.0%` mark-to-market drawdown and releases at `5.0%` drawdown; all state survives engine restarts cleanly.

---

## 2. Markets, Timeframe & Risk Rules

| Parameter | Value / Specification |
| --- | --- |
| **Universe** | `BTCUSDT-PERP`, `ETHUSDT-PERP`, `SOLUSDT-PERP`, `BNBUSDT-PERP` (`BINANCE` USD-M Perpetuals, `CryptoPerpetual`) |
| **Data Streams** | `4` closed 4h `bars` streams (`6,390` bars each = `25,560` bars) + `4` real 8h `funding` streams (`3,194` settlements in-window each = `12,776` updates) |
| **Sample Window** | `2024-01-01T04:00:00Z` to `2026-12-01T00:00:00Z` (`35` months across bull + bear cycles) |
| **Account & Margin** | `MarginAccount`, `OmsType = Netting`, `100,000 USDT`, `defaultLeverage = 2x`, `MarginInit = 10%`, `MarginMaint = 5%`, `liquidate = true` |
| **Fees & Execution** | Binance USD-M VIP0 (`maker = 0.0002`, `taker = 0.0005` = 5 bps/side), `barExecution = OhlcPath`, `probSlippage = 0.1`, `fillModelSeed = 42`, `closePositionsAtEnd = true` |
| **Risk Caps** | `targetDailyVol = 2.5%`, `maxGrossLeverage = 1.20x`, `maxSingleAssetWeight = 45%`, `maxAdverseFunding8h = 5 bps`, `drawdownThrottle = 10% → 0.50x` (release `5%`) |

---

## 3. Verifiable Figures (`result.json`)

The included [`result.json`](./result.json) was produced directly by `Bytex.Cli` from [`backtest.json`](./backtest.json). Two independent cold runs match **100% identically** across all `749` orders, `749` fills, `238` closed positions, `8,284` funding payments, account balances, and equity curves (`1.734s` wall time).

| Metric | Reported Value (`result.json`) | Notes |
| --- | --- | --- |
| **Iterations (data elements)** | `38,336` | `25,560` 4h bars + `12,776` 8h funding updates |
| **Total orders / fills** | `749` / `749` | `0` rejected orders, `0` liquidations, `0` faulted strategies |
| **Closed / open positions** | `238` / `0` | `121` Long + `117` Short (`76` winners = `31.9%`, avg hold `13d 11h`) |
| **Starting balance** | `100,000.00` USDT | `MarginAccount` (`2x` leverage, `liquidate = true`) |
| **Ending balance** | `148,534.09468756` USDT | **`+48.53%`** net return vs `+15.99%` EW 4-Perp B&H (**`3.03x`**) |
| **Net Realized P&L** | `+48,534.09468756` USDT | Trading P&L `+52,207.25` (net of `$6,997.28` fees) + Net Funding `-3,673.15` |
| **Realized Funding Breakdown** | `8,284` settlements | Shorts collected **`+2,018.01`** USDT; Longs paid `-5,691.16` USDT (`+4,809.05` received / `-8,482.20` paid) |
| **Total Commissions** | `6,997.27707212` USDT | Binance USD-M VIP0 taker `5 bps/side` |
| **Maximum Drawdown** | `41,560.62` USDT (`28.04%`) | **`-54.9%`** lower than `62.15%` EW 4-Perp B&H |
| **Sharpe / Sortino / PF** | `+0.580` / `+0.904` / `1.337` | Expectancy **`+$219.36`** per closed position |
| **Capabilities Applied** | `["funding"]` | Active simulation suite: `bookDepth`, `funding`, `liquidation`, `partialFills` |

### Per-Contract & Long/Short Attribution (`result.json`)

Both the **Long book (`+$38,453.66`)** and the **Short book (`+$13,753.60` trading + `+$2,018.01` funding carry)** contribute positive net P&L across 3 of 4 contracts:

| Contract | Positions (`L / S`) | Win Rate | Long Trade P&L | Short Trade P&L | Total Trade P&L | Realized Funding | Commissions |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `BNBUSDT-PERP` | 65 (`36 / 29`) | 30.8% | `+22,065.98` | `+2,063.41` | `+24,129.39` | `+0.10` | `2,116.40` |
| `ETHUSDT-PERP` | 57 (`25 / 32`) | 31.6% | `+9,253.44` | `+10,959.99` | `+20,213.43` | `-1,040.93` | `1,614.14` |
| `BTCUSDT-PERP` | 60 (`32 / 28`) | 31.7% | `+9,513.98` | `+4,659.60` | `+14,173.57` | `-1,493.55` | `1,959.08` |
| `SOLUSDT-PERP` | 56 (`28 / 28`) | 33.9% | `-2,379.74` | `-3,929.40` | `-6,309.15` | `-1,138.78` | `1,307.65` |
| **Total** | **238 (`121 / 117`)** | **31.9%** | **`+38,453.66`** | **`+13,753.60`** | **`+52,207.25`** | **`-3,673.15`** | **`6,997.28`** |

---

## 4. Validation, Out-of-Sample Holdout, Ablation & Stress Testing

### 4.1 Strict Chronological Split (Positive in Both IS and Untouched OOS)

All parameters (`42 / 168 / 60 / 9 / 12`, `targetDailyVol = 0.025`, `maxGrossLeverage = 1.20`, `maxAdverseFunding8h = 0.0005`, `deadband = 0.06`, `throttle = 10% / 5%`) were fixed as round economic defaults before touching the 17-month Out-of-Sample holdout:

| Window (UTC) | Strategy Net Return | Strategy Max DD | Sharpe / PF | EW 4-Perp B&H Return | EW 4-Perp B&H Max DD |
| --- | ---: | ---: | ---: | ---: | ---: |
| **In-Sample (`2024-01` – `2025-06`)** | **`+19.46%`** | `28.04%` | `+0.514` / `1.255` | `+81.19%` | `43.26%` |
| **Untouched OOS (`2025-07` – `2026-11`)** | **`+3.03%`** | **`23.24%`** | **`+0.175` / `1.051`** | **`-36.49%`** | **`63.65%`** |
| **Full 35m Continuous (`result.json`)** | **`+48.53%`** | **`28.04%`** | **`+0.580` / `1.337`** | `+15.99%` | `62.15%` |

During the severe 17-month OOS crypto bear market (`-36.49%` / `63.65%` max DD for equal-weight Buy & Hold), the untouched strategy remained **net positive (`+3.03%`)**, outperforming Buy & Hold by **`+39.52` percentage points** with **`63.5%` lower peak drawdown** and **`0` liquidations**.

### 4.2 Structural Component Ablation (Full 35m)

| Variant | Net Return | Max DD | Sharpe | PF | Commissions | Net Funding | Liquidations |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **Full Strategy (`result.json`)** | **`+48.53%`** | **`28.04%`** | **`+0.580`** | `1.337` | `6,997.28` | **`-3,673.15`** | `0` |
| No Drawdown Throttle (`99%`) | `+19.39%` | `53.73%` | `+0.292` | `1.107` | `8,951.43` | `-4,185.39` | `0` |
| No Rebalance Deadband (`0%`) | `+37.92%` | `29.54%` | `+0.500` | `1.262` | `7,741.07` | `-3,311.15` | `0` |
| Long-Only (`allowShorts = false`) | `+40.67%` | `25.42%` | `+0.558` | `1.450` | `4,922.34` | `-5,942.36` | `0` |
| No Funding Filter (`enableFundingFilter = false`) | `+57.69%` | `27.28%` | `+0.630` | `1.392` | `7,215.26` | `-5,045.56` | `0` |

**Honest ablation takeaways:**
- **Drawdown Throttle** is the largest risk-adjusted contributor: disabling it nearly doubles MaxDD (`28.04% → 53.73%`) and halves Sharpe (`0.580 → 0.292`).
- **Short Book** adds `+7.86 pp` full-cycle return, flips OOS into positive territory during the 2025–2026 bear crash, and cuts net funding bleed by **`$2,269.21` (`-38.2%`)**.
- **Deadband (`6%`)** eliminates `$743.79` in fee churn and improves net return by `+10.61 pp`.
- **Funding Crowding Filter** cuts realized funding bleed by **`$1,372.41` (`-27.2%`)** and reduces fee turnover (`$6,997` vs `$7,215`), at the honest trade-off of sitting out high-funding parabolic spikes (`+48.53%` vs `+57.69%` raw return).

### 4.3 Fee Stress & Intrabar Execution Path Sensitivity (Full 35m)

| Scenario | Net Return | Max DD | Sharpe | PF | Commissions |
| --- | ---: | ---: | ---: | ---: | ---: |
| `0 bps` taker (zero-fee baseline) | `+65.26%` | `26.71%` | `+0.702` | `1.443` | `0.00` |
| **`5 bps` taker (Binance USD-M VIP0, `result.json`)** | **`+48.53%`** | **`28.04%`** | **`+0.580`** | **`1.337`** | `6,997.28` |
| `10 bps` taker (`2x` VIP0 stress) | `+46.23%` | `29.36%` | `+0.566` | `1.320` | `13,521.91` |
| `15 bps` taker (`3x` VIP0 stress) | `+34.54%` | `30.71%` | `+0.467` | `1.246` | `19,516.18` |
| `barExecution = OhlcPath` / `HighFirst` / `LowFirst` | **`+48.53%`** (identical) | **`28.04%`** (identical) | **`+0.580`** (identical) | **`1.337`** (identical) | `6,997.28` |

---

## 5. Exact Reproduction Instructions

All commands are run from the repository root (`bytex/`):

### Step 1: Download & verify real Binance USD-M Futures 4h klines + 8h funding rates

```sh
python3 examples/community/SaiyidinaFadhailAmal-perp-funding-trend/scripts/prepare_data.py ./data-perp
# Windows PowerShell: use `python` instead of `python3`
```

Verified LF CSV SHA-256 checksums (`6,390` 4h bars and `3,195` 8h funding settlements per contract):
- `btcusdt_perp_4h.csv`: `a1691ea48c510feca9effaa80733e1ed68700b09c0c3806f3c613d822494d81d`
- `btcusdt_perp_funding.csv`: `9fb3be15c5cb132b5758ec7fef113751687573b9b800e7a06e22c3d9ced4ca9f`
- `ethusdt_perp_4h.csv`: `74d1cea08862010c253284ebe79e3a526a1271d7f2ae81f36a84ef486b014758`
- `ethusdt_perp_funding.csv`: `5653e3d45bbddc43c4b8be199f1d54b7f2f9394029a0f47bfb7db260198e00fd`
- `solusdt_perp_4h.csv`: `e4a6aba232dd82e1e66014a53f6a488cb7dac69c3016800bd0d2374b4272eae7`
- `solusdt_perp_funding.csv`: `17a725f137ccb12cb16d6e2fe01e95d6a0a87cddaac9aec6e191f589ff09dc35`
- `bnbusdt_perp_4h.csv`: `6756d8bf6b9dacd7fa689bfe9fddbcae459e8132a1275586237899e6dc634715`
- `bnbusdt_perp_funding.csv`: `d8aac0fe574c5ed1a4eba74f32a0c6e5ec22727e2372288d9f79d7c9ed12b49c`

### Step 2: Populate `./catalog` with `CryptoPerpetual` instruments, 4h bars, and 8h funding rates

Because `bytex catalog import-csv` currently imports `bars`, `quotes`, and `trades` only, the included zero-dependency `loader/PerpCatalogLoader.csproj` calls `MarketArchive.WriteInstrumentsAsync`, `WriteBarsAsync`, and `WriteFundingRatesAsync` directly in one command:

```sh
dotnet run --project examples/community/SaiyidinaFadhailAmal-perp-funding-trend/loader/PerpCatalogLoader.csproj -- ./data-perp ./catalog
```

### Step 3: Build the C# strategy plugin & run its 8 public-API xUnit tests

```sh
dotnet build examples/community/SaiyidinaFadhailAmal-perp-funding-trend/strategy/PerpFundingTrend.Strategy.csproj -c Release
dotnet test examples/community/SaiyidinaFadhailAmal-perp-funding-trend/strategy.tests/PerpFundingTrend.Strategy.Tests.csproj -c Release
```

All `8/8` tests pass in both Release and Debug (`0` warnings, `0` errors), verifying: multi-contract synchronization & forming-revision filtering, short perpetual opening + positive realized `FundingRateUpdate` collection, extreme funding crowding veto, moderate adverse carry scaling, inverse-volatility parity, long-to-short direction flip bypassing deadband, drawdown throttle persistence across two-phase `Save()`/`Load()` restart, and deterministic replay under comma-decimal culture.

### Step 4: Run the backtest & verify exact reproducibility

```sh
dotnet run --project src/Bytex.Cli -- \
  --plugins examples/community/SaiyidinaFadhailAmal-perp-funding-trend/strategy/bin/Release/net10.0 \
  backtest \
  --config examples/community/SaiyidinaFadhailAmal-perp-funding-trend/backtest.json \
  --output ./reports
```

Compare `./reports/saiyidinafadhailamal-perp-funding-trend/result.json` against [`result.json`](./result.json): every order, fill, position, funding settlement, balance, and equity point matches identically.
