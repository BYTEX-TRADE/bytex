# FundingCarryRegime — Perpetual Futures Cross-Sectional Funding-Carry & Macro Breadth Regime Strategy

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Plugin ID:** `newgodev.funding-carry-regime` (`FundingCarryRegime.dll`)
- **Strategy Type:** Native C# `Strategy<FundingCarryRegimeConfig>` plugin (`IPlugin`, 100% pure `decimal` math)
- **Markets:** 4 liquid Binance USD-M Perpetual Futures (`BTCUSDT-PERP`, `ETHUSDT-PERP`, `SOLUSDT-PERP`, `BNBUSDT-PERP`), 4-hour OHLCV bars + real 8-hour/4-hour funding rate settlements
- **Backtest Window:** `2022-01-01T00:00:00Z` → `2026-12-20T04:00:00Z` (~4.97 years, spanning 2022 crypto winter, 2023–2024 secular bull, 2025 choppy top, and 2026 bear market)

---

## 1. Trading Thesis & Perpetual-Native Edge

Perpetual futures introduce a structural cashflow absent from spot markets: the periodic **funding rate** exchanged between longs and shorts every 8 hours (or 4 hours during high-volatility regimes). In BYTEX's `SimulatedExchange`, positive funding charges longs and pays shorts, while negative funding charges shorts and pays longs on open margin positions.

`FundingCarryRegime` exploits two complementary, perpetual-native mechanisms in a **two-sleeve architecture**:

1. **Sleeve 1 — Dollar-Neutral Cross-Sectional Funding-Carry Core (`coreGrossExposure = 1.20`):**
   - Subscribes directly to BYTEX's native `SubscribeFundingRates(marketKey)` / `OnFundingRate(FundingRateUpdate)` stream for all 4 perpetual contracts and tracks a 21-day pure-`decimal` exponential moving average (`fundingEmaPeriod = 63` settlements) plus rolling Z-score history (`fundingHistoryWindow = 90`).
   - Every 5 days (`rebalanceIntervalBars = 30` four-hour bars), ranks eligible perpetuals ascending by smoothed `FundingEma` with an incumbent hysteresis buffer (`rankHysteresisRate = 0.000005` = 0.05 bps/settlement) to suppress tie-flip churn, and assigns **Asness–Moskowitz–Pedersen linear rank weights**:
     $$w_r^{\text{core}} = \frac{\frac{N - 1}{2} - r}{\sum_{k=0}^{N-1} \left|\frac{N - 1}{2} - k\right|} \cdot G_{\text{core}}$$
     For $N = 4$ and $G_{\text{core}} = 1.20$, target core weights are `[+0.45, +0.15, -0.15, -0.45]` (exact `0.00` net market beta): **long** the two lowest/negative-funding perpetuals and **short** the two most overcrowded, highest-funding perpetuals.
   - This core sleeve earns positive structural 8h funding carry across all four instruments while also profiting when overcrowded high-funding leverage unwinds.

2. **Sleeve 2 — Macro Regime Breadth Overlay (`overlayGrossExposure = 0.45`):**
   - Measures cross-asset trend consensus (`BullBreadth` / `BearBreadth`) using each perpetual's 6-day fast EMA (`fastEmaPeriod = 36`) vs 60-day slow EMA (`slowEmaPeriod = 360`) on 4-hour candles.
   - **Unanimous Bull (`BullBreadth == 1.00`):** adds `+0.45` net long tilt split across the 2 lowest-funding leaders, gated by `maxLongFundingRate = 0.00030` (~32.9% APR crowding cap).
   - **Unanimous Bear (`BearBreadth == 1.00`):** adds `-0.45` net short tilt split across the 2 highest-funding laggards, gated by `maxShortNegativeFundingRate = 0.00002` (refuses to short negatively-funded short-squeeze traps, ensuring shorts harvest positive carry during secular bear markets).
   - **Mixed / Choppy Transition (`BullBreadth < 1.00` and `BearBreadth < 1.00`):** overlay contributes **`0.00`**, keeping the portfolio strictly dollar-neutral and avoiding sideways trend whipsaws.

---

## 2. Execution, Risk Management & Determinism

- **Price-Collared Limit Rebalancing:** Rebalances execute in two passes (Pass 1: closes, direction-flip flattens, and same-side `reduceOnly` trims to release margin first; Pass 2: entries and same-side additions strictly bounded by `maxMarginUtilization = 0.85` × `leverage = 2.0` minus `feeReserveRatio = 0.0010`). Orders are submitted as GTC `LimitOrder`s collared at `bar.Close` to bound execution at the reference bar close instead of crossing synthetic 4-hour High–Low bar ranges. In `BarExecutionMode.OhlcPath`, these marketable limits fill at `bar.Close` and pay the full conservative **Binance USD-M Taker fee (`0.05%`)** — `$13,188.03 USDT` total commissions across `683` filled orders (`0` rejected, `0` volume-clipped).
- **Smooth Drawdown Hysteresis Brake:** Linearly tapers both core and overlay gross exposure from `1.00x` at `softDrawdownLimit = 14%` down to `defensiveFloorScale = 0.55x` at `hardDrawdownLimit = 25%`, releasing cleanly once drawdown recovers to `<= 8%` (`recoveryDrawdownLimit = 0.08`).
- **Optional Catastrophe Trailing Stops:** Supports bidirectional monotonic `reduceOnly` `StopMarket` trails (`stopAtrMultiple > 0`, unit-tested in `Backtest_respects_stop_atr_protection_when_enabled_without_faults`). Disabled (`stopAtrMultiple = 0`) in the default dollar-neutral `backtest.json` so individual-leg volatility never prematurely breaks the hedged long/short pair.
- **Full `OnSave` / `OnLoad` Checkpoint Persistence:** Serializes `HighWaterMark`, `DrawdownBrakeLatched`, `BarStepsElapsed`, `PendingRebalanceFollowUp`, per-asset `FundingEma`, `FundingHistory`, active order IDs, and cooldown state.
- **Zero Floating-Point Math:** All EMA, square-root (Newton–Raphson), Z-score, rank weight, drawdown, and stop calculations in `FundingCarryMath.cs` use `decimal` exclusively.

---

## 3. Verified 5-Year Backtest Results (`result.json`)

All figures below are reported directly by BYTEX `v1.0.1` (`Bytex.Cli`) from `backtest.json` (`100,000.00 USDT` starting margin balance, `2.0x` leverage, `BarExecutionMode.OhlcPath`, `BarVolumeShare = 0.10`, `Liquidate = true`, real Binance `0.05%` taker / `0.02%` maker instrument fees).

### Headline Summary (`USDT`)

| Metric | Value | Notes |
| --- | ---: | --- |
| **Starting Balance** | `100,000.00 USDT` | Margin account (`BINANCE`, `netting`, `2.0x` leverage) |
| **Ending Wallet Balance (Realized)** | `294,271.60 USDT` | Exact `currencies[0].endingBalance = 294271.60311367` |
| **Unrealized P&L (4 Open Legs)** | `+26,255.52 USDT` | Exact `currencies[0].unrealizedPnl = 26255.51972459` |
| **Total P&L (Ending Equity = `320,527.12 USDT`)** | **`+220,527.12 USDT`** | Exact `currencies[0].totalPnl = 220527.12283826` |
| **Total Return** | **`+220.53%`** | Exact `currencies[0].returnPercent = 220.52712283826` (~26.4% CAGR) |
| **Max Drawdown** | `116,584.41 USDT` (`32.45%`) | Exact `maxDrawdownPercent = 32.449182562584846483456763350` |
| **Sharpe Ratio / Sortino Ratio** | `0.77` / `1.25` | Exact `0.7667850910480843` / `1.2504617716941662` |
| **Profit Factor / Expectancy** | `1.24` / `+1,494.27 USDT` | Avg winner `+16,609.35` vs avg loser `-11,369.63` (`1.46:1`) |
| **Total Orders / Fills** | `683` / `683` (`0` rejected) | `0` bar-volume-bounded fills (`participation.boundedFills = 0`) |
| **Positions (Long / Short)** | `91` (`45` Long / `46` Short) | `87` closed (`40` winners, `47` losers, `46.0%` win rate), `4` open |
| **Total Commissions Paid** | `13,188.03 USDT` | Full conservative `0.05%` taker fee on all `683` fills |
| **Realized Perpetual Funding Net P&L** | **`+53,101.81 USDT`** | `18,265` settlements (`+93,096.25` received, `-39,994.43` paid) |
| **Liquidations / Faulted Strategies** | **`0` / `0`** | `applied = ["funding"]`, `iterations = 65,391` (~2.6s runtime) |

> **Benchmark Context (`2022-01-01` → `2026-12-20`):** An equal-weight `1.0x` buy-and-hold portfolio across the exact same 4 Binance perpetual contracts suffered approximately `-23.9%` total return (`-72.3%` max drawdown, `0.21` Sharpe) across the 2022 (`-71%`) and 2026 (`-48%`) bear markets. `FundingCarryRegime` outperformed by `+244` percentage points with less than half the drawdown while remaining profitable in both major bear markets.

### Year-by-Year Equity & Funding Attribution (`USDT`)

| Year | Market Regime | Start Equity (`USDT`) | End Equity (`USDT`) | Annual Return | Intra-Year Max DD | Net Funding (`USDT`) | Funding Settlements |
| :---: | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **2022** | Crypto Winter (`-71%` B&H) | `100,000.00` | `124,006.51` | **`+24.01%`** | `22.01%` | `+11,672.63` | `3,285` |
| **2023** | Bull Recovery (`+198%` B&H) | `124,006.51` | `217,662.47` | **`+75.53%`** | `32.45%` | `+11,240.64` | `3,873` |
| **2024** | Secular Bull (`+85%` B&H) | `217,662.47` | `300,679.87` | **`+38.14%`** | `19.54%` | `+17,039.56` | `3,810` |
| **2025** | Choppy Top (`-7%` B&H) | `300,679.87` | `261,990.79` | `-12.87%` | `29.77%` | `+10,483.16` | `3,669` |
| **2026** | Bear Market (`-48%` B&H) | `261,990.79` | `320,527.12` | **`+22.34%`** | `6.95%` | `+2,665.82` | `3,628` |
| **Total** | **Full 5-Year Cycle** | **`100,000.00`** | **`320,527.12`** | **`+220.53%`** | **`32.45%`** | **`+53,101.81`** | **`18,265`** |

### Per-Instrument Perpetual Funding Attribution (`USDT`)

Every single instrument in the universe generated strictly positive net funding carry:

| Instrument | Funding Settlements | Received (`USDT`) | Paid (`USDT`) | Net Funding (`USDT`) |
| --- | ---: | ---: | ---: | ---: |
| `BNBUSDT-PERP` | `2,431` | `+30,695.93` | `-11,133.34` | **`+19,562.59`** |
| `SOLUSDT-PERP` | `5,338` | `+29,663.68` | `-13,418.69` | **`+16,244.98`** |
| `ETHUSDT-PERP` | `5,248` | `+18,604.00` | `-5,437.26` | **`+13,166.75`** |
| `BTCUSDT-PERP` | `5,248` | `+14,132.64` | `-10,005.15` | **`+4,127.49`** |
| **Total** | **`18,265`** | **`+93,096.25`** | **`-39,994.43`** | **`+53,101.81`** |

---

## 4. Exact Reproduction Instructions

All commands are run from the `BYTEX-TRADE/bytex` repository root (`.NET 10 SDK` as pinned in `global.json`).

### Step 1: Fetch the Real 5-Year Binance USD-M Perpetual Catalog (Bars + Funding)

A self-contained native BYTEX downloader using `BinanceHttp`, `BinanceInstrumentProvider`, `BinanceHistory.FetchBarsAsync`, `BinanceHistory.FetchFundingRatesAsync`, and `MarketArchive` is included under `tools/`:

```bash
dotnet run --project examples/community/newgodev-funding-carry-regime/tools/FetchCatalog.csproj -- \
  --output ./catalog --start 2022-01-01T00:00:00Z --end 2026-12-20T04:00:00Z
```

Expected dataset (`archive.Check()` reports `0` problems):
- 4h OHLCV bars: `10,886` bars per perpetual (`43,544` total)
- Funding settlements: `5,443` each for BTC/ETH/BNB and `5,518` for SOL (`21,847` total; `65,391` combined backtest elements)

### Step 2: Run Unit & Integration Tests (20 Tests)

```bash
dotnet test examples/community/newgodev-funding-carry-regime/tests/FundingCarryRegime.Tests.csproj
```

Covers pure-`decimal` EMA & Newton–Raphson `DecimalSqrt`, funding Z-score edge cases, macro breadth fractions, exact Asness linear rank weights, minimum spread gate, rank hysteresis, bull/bear breadth overlay & funding squeeze/crowding gates, exposure caps, drawdown brake taper/hysteresis, cooldown exclusion, monotonic bidirectional stops, constructor validation, plugin registration, synthetic bidirectional perpetual backtest with positive net funding + bit-for-bit determinism, catastrophe stop activation, and `OnSave`/`OnLoad` checkpoint round-trip.

### Step 3: Build the Release Plugin & Run the 5-Year Backtest

```bash
dotnet build examples/community/newgodev-funding-carry-regime/FundingCarryRegime.csproj -c Release -o ./plugins/funding-carry-regime

dotnet run -c Release --project src/Bytex.Cli -- \
  --plugins ./plugins/funding-carry-regime \
  backtest \
  --config examples/community/newgodev-funding-carry-regime/backtest.json \
  --output ./reports
```

### Step 4: Verify Determinism & Dataset Integrity

Running the Step 3 command twice produces bit-for-bit identical canonical `result.json` outputs (excluding wall-clock `runStarted`, `runFinished`, `elapsedSeconds`):

- **Canonical `result.json` SHA-256:** `f2d1bf9dc060816b2842a1c5c9e6e7c45ab45101feafa4de48a96103412194a2`
- **Catalog Parquet SHA-256 Checksums:**
  - `bars/.../BNBUSDT-PERP/.../d6a47b313ce34520a72b3637bf5cc589.parquet`: `1cf546353f0c66ea682ba157b2900eb5566864513f67e71740ec50d90f1a3ce0`
  - `bars/.../BTCUSDT-PERP/.../dbaf5c1be5974b96adbb750e3366eeef.parquet`: `5a072cc702a080645a3b463848d0bdebe070dc08c7e08b37aa2e5e8785dc9003`
  - `bars/.../ETHUSDT-PERP/.../d02485d5e72d43cdbf3e69090ca39edf.parquet`: `12c6a53ef0943b39669b6f7ff12aef08111d1cc23c18cb3d3cbe680cb6631fa1`
  - `bars/.../SOLUSDT-PERP/.../8cf96bf6dd9c4e448386ed92713d3752.parquet`: `5a6ec51969f71ff9c5c51aa9255b5c908ebc849177a251e66103f78325cbdb7e`
  - `funding/.../BNBUSDT-PERP/.../29096be92ab74a2dbfa683410ae9a38a.parquet`: `6b8396a5cdb509cb0a92a860245141e4c2a74c31f1c215b50021dcabc4be288f`
  - `funding/.../BTCUSDT-PERP/.../f7efba5b530e4f4c8fd78fca95a1ab69.parquet`: `a142a14e3db63614bd87eacd41cb71df324f36693b88d5d4d11a8b6282864d1a`
  - `funding/.../ETHUSDT-PERP/.../4a82153a025940e3a0105304cbf775c6.parquet`: `7ab1a28914ab05f698fe6dcd3eeafe5439567ac33ea1d8a51d529d3ef45379ed`
  - `funding/.../SOLUSDT-PERP/.../1b18e847ba514799a9c0e2293de8602d.parquet`: `900808849d8de1448404dd87660dfb63052936719223e961518a96461ae01237`

---

## 5. Risks & Limitations

- **Spread / Dispersion Risk:** The dollar-neutral core assumes that relative underperformance of high-funding perpetuals compensates for idiosyncratic rallies in the short leg. During sharp single-asset regime shifts (such as `2025`, `-12.87%` annual return, `29.77%` intra-year drawdown), a short leg can rally faster than funding carry accrues.
- **Funding-Frequency Changes:** Exchanges occasionally shorten funding intervals from 8h to 4h during extreme dislocations (observed on `SOLUSDT-PERP` in `5,518` vs `5,443` settlements). Because `FundingEma` smooths per-settlement rates, extreme 4h funding regimes could be modeled even more tightly with time-normalized annualized funding rates in live deployments.
- **Execution Assumptions:** Although all `683` fills pay full Binance taker fees (`0.05%`) and respect `BarVolumeShare = 0.10`, bar-level backtests do not simulate L2 order-book impact during flash-crash liquidity droughts or exchange ADL (auto-deleveraging). Live deployments should combine passive post-only limit execution with exchange-native circuit breakers.

---

### Provenance & Verification Notes

- **Committed LF `result.json` SHA-256:** `dda27fd7d5d97f479d09bba901cbedfe877d1fe028b42eb85964e4f9511c4a32`
- **AI disclosure:** Strategy design, verification scripts, and documentation were assisted by an AI coding assistant under human direction; all builds, tests, validations, and backtests were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`).
