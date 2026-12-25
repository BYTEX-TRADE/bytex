# CryptoPerpCrossSectional — 4-Perpetual Dollar-Neutral Multi-Horizon Relative-Momentum & Funding-Crowding Factor Strategy

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Plugin ID:** `newgodev.crypto-perp-cross-sectional` (`CryptoPerpCrossSectional.dll`)
- **Strategy Type:** Native C# `Strategy<CryptoPerpCrossSectionalConfig>` plugin (`IPlugin`, 100% pure `decimal` math — zero IEEE-754 binary floating-point arithmetic)
- **Markets:** 4 liquid Binance USD-M Perpetual Futures (`BTCUSDT-PERP`, `ETHUSDT-PERP`, `SOLUSDT-PERP`, `BNBUSDT-PERP`), 4-hour OHLCV bars + real 8-hour/4-hour funding rate settlements
- **Backtest Window:** `2022-01-01T00:00:00Z` → `2026-12-20T04:00:00Z` (~4.97 years across the 2022 crypto winter, 2023–2024 bull expansion, 2025 consolidation, and 2026 bear market)

---

## 1. Trading Thesis & Institutional Factor Architecture

Empirical cryptocurrency asset-pricing literature (Liu, Tsyvinski & Wu, *Journal of Finance* 2022) documents that cross-sectional relative momentum is a persistent risk factor across major digital assets because relative Layer-1 leadership trends over multi-week horizons (e.g., `BTC`/`BNB` defensive leadership during 2022 deleveraging, `SOL` expansion during 2023–2024, and structural `ETH/BTC` rotation). Conversely, directional crypto momentum incurs severe bear-market drawdowns, while unguarded perpetual momentum can overpay crowded positive funding rates at local peaks.

`CryptoPerpCrossSectional` implements a **strictly dollar-neutral (`sum(weights) == 0.00`, zero net market beta) 4-perpetual factor engine** built exclusively on pure-`decimal` arithmetic:

1. **Multi-Horizon Volatility-Adjusted Momentum (`CrossSectionalFactorMath.ComputeMultiHorizonMomentum`):**
   - Computes exact pure-`decimal` natural logarithms (`ComputeDecimalLn`, binary range reduction + $\operatorname{artanh}$ series) and 10-day rolling log-return realized volatility $\sigma_i$ (`volWindowBars = 60` 4-hour bars, Newton–Raphson `ComputeDecimalSqrt`).
   - Scores each perpetual across three canonical horizons — **7 days (`42` bars)**, **21 days (`126` bars)**, and **42 days (`252` bars)** — normalized by $\sigma_i \sqrt{h}$:
     $$M_i = \frac{1}{3}\left(\frac{\ln(P_{i,t}/P_{i,t-42})}{\sigma_i\sqrt{42}} + \frac{\ln(P_{i,t}/P_{i,t-126})}{\sigma_i\sqrt{126}} + \frac{\ln(P_{i,t}/P_{i,t-252})}{\sigma_i\sqrt{252}}\right)$$
2. **Cross-Sectional Standardization & Contrarian Funding-Crowding Penalty (`SubscribeFundingRates` / `OnFundingRate`):**
   - Standardizes $M_i$ across the 4-perpetual universe into unit-variance $Z^{\text{mom}}_i$, and standardizes each perpetual's 7-day funding EWMA (`fundingEmaPeriod = 21`) into $Z^{\text{fund}}_i$.
   - Composite factor score $S_i = Z^{\text{mom}}_i - 0.25 \cdot Z^{\text{fund}}_i$ plus an extreme crowding/short-squeeze guard (`±0.50σ` penalty when funding exceeds `+5 bps/8h` on longs or falls below `-3 bps/8h` on shorts) and `±0.15σ` incumbent score hysteresis to eliminate tie-flip commission churn.
3. **Strict Dollar-Neutral, Inverse-Volatility Balanced Portfolio Construction:**
   - Longs the **Top 2** ranked perpetuals and shorts the **Bottom 2** ranked perpetuals (`targetGrossExposure = 1.20` = `+0.60` long basket / `-0.60` short basket), weighted inversely by realized volatility $\sigma_i$ inside each basket so volatile perpetuals (`SOL`) never dominate lower-volatility benchmarks (`BTC`).
   - Symmetrically enforces `maxSingleAssetWeight = 0.45` while mathematically preserving exact zero net exposure ($\sum w_i = 0$) on every rebalance, and stays flat whenever cross-sectional momentum dispersion is below `minMomentumSpread = 0.25`.
4. **Calm Rebalance Cadence, Drawdown Hysteresis, Margin-Safe Execution & Persistence:**
   - Rebalances every **72 hours (`rebalanceIntervalBars = 18` 4-hour bars)** with a `5%` weight deadband (`rebalanceDeadband = 0.05`) to contain taker commissions.
   - Smooth drawdown brake linearly tapers exposure from `1.00x` at `12%` drawdown down to `0.50x` at `22%`, latching until drawdown recovers to `<= 6%`.
   - Executes in two passes via price-collared GTC `LimitOrder`s at `bar.Close` (Pass 1: `reduceOnly` exits, direction-flip flattens, and trims first; Pass 2: entries/additions bounded by `maxMarginUtilization = 0.85` × `leverage = 2.0` minus `feeReserveRatio = 0.0010`), paying full conservative **Binance USD-M Taker fees (`0.05%`)**.
   - Full `OnSave` / `OnLoad` checkpointing persists rolling log-price buffers, funding history/EMAs, bar counters, pending follow-ups, drawdown high-water mark/latch, and active order IDs.

---

## 2. Verified 5-Year Backtest Results (`result.json`) & Funding-Crowding Ablation

All figures below are reported directly by BYTEX `v1.0.1` (`Bytex.Cli`) from `backtest.json` (`100,000.00 USDT` starting margin balance, `2.0x` leverage, `BarExecutionMode.OhlcPath`, `Liquidate = true`, real Binance `0.05%` taker / `0.02%` maker instrument fees, untouched textbook defaults).

### Headline Summary & Funding-Crowding Ablation (`USDT`)

| Metric | **Official Entry (`fundingPenalty = 0.25`, `result.json`)** | Pure Momentum Ablation (`fundingPenalty = 0.00`) | Funding-Factor Delta |
| --- | ---: | ---: | ---: |
| **Starting Balance** | `100,000.00 USDT` | `100,000.00 USDT` | — |
| **Ending Wallet Balance (Realized)** | **`124,451.16 USDT`** | `107,068.95 USDT` | `+17,382.21 USDT` |
| **Ending Equity (Incl. Open MTM)** | **`125,355.41 USDT`** | — | **`+16.77 pp`** |
| **Total Return (`returnPercent`)** | **`+25.36%`** (`25.35540818622%`) | `+8.59%` | **`+16.77 pp`** |
| **Max Drawdown** | **`30.34%`** | `32.91%` | **`-2.57 pp`** *(better)* |
| **Sharpe Ratio / Sortino Ratio** | **`0.305` / `0.425`** | `0.160` / `0.220` | **`+0.145` / `+0.205`** |
| **Profit Factor / Expectancy** | **`1.045` / `+$48.49 USDT`** | `1.028` / — | `+0.017` |
| **Total Orders / Positions (Closed WR)** | `1,113` / `438` (`434` closed, `4` open; `45.9%` closed WR = `199W / 235L`) | `1,062` / `452` (`44.5%` WR) | `+1.4 pp` WR |
| **Total Commissions Paid (`0.05%` taker)** | `12,024.80 USDT` | `9,204.83 USDT` | `+$2,819.97` |
| **Realized Perpetual Funding Net P&L** | **`+3,445.01 USDT`** (`17,555` settlements) | `-3,293.76 USDT` (`17,526` settlements) | **`+$6,738.77 USDT`** |
| **Liquidations / Faulted Strategies** | **`0` / `0`** | `0` / `0` | — |
| **Canonical `result.json` SHA-256** | `5cecffa93f10bf807e8c4dcf92b03e8be9c593e0f57068da09eb60e4dbb6ae39` | `0fb05b258f08133e1252d78375623c15ce352b36978587be0c70f91d8341d9a1` | 2/2 runs bit-for-bit identical |

> **Empirical Ablation Takeaway:** Adding the contrarian perpetual funding-crowding penalty (`0.25 × Z_funding` + extreme crowding guard) nearly doubles Sharpe (`0.160 → 0.305`), adds **`+16.77 pp`** of net return, reduces Max Drawdown by `2.57 pp`, and flips 5-year realized perpetual funding from **`-$3,293.76`** drag into **`+$3,445.01`** positive net carry (`+$6,738.77` swing).

### Accounting Reconciliation (`Official Entry`, `USDT`)

- Realized Closed-Position Trade P&L (net of `$12,024.80` commissions): **`+$21,006.15 USDT`**
- Realized Perpetual Funding Net P&L (`17,555` settlements): **`+$3,445.01 USDT`**
- Realized Wallet Balance (`$100,000.00 + $21,006.15 + $3,445.01`): **`124,451.16 USDT`**
- Open End-of-Window Unrealized Mark-to-Market P&L: **`+$904.25 USDT`**
- Total Ending Equity: **`125,355.41 USDT`** (`+25.36%` total return)

### Per-Instrument Attribution (`Official Entry`, `USDT`)

| Instrument | Closed-Position Trade P&L (`USDT`) | Positions | Net Perpetual Funding (`USDT`) | Combined Realized P&L (`USDT`) |
| --- | ---: | ---: | ---: | ---: |
| `BTCUSDT-PERP` | **`+$40,504.64`** | `111` | `-$1,723.61` | **`+$38,781.03`** |
| `SOLUSDT-PERP` | **`+$27,906.64`** | `118` | `-$4,719.75` | **`+$23,186.89`** |
| `ETHUSDT-PERP` | `-$1,676.09` | `95` | **`+$2,546.77`** | **`+$870.68`** |
| `BNBUSDT-PERP` | `-$45,729.04` | `114` | **`+$7,341.59`** | `-$38,387.45` |
| **Total** | **`+$21,006.15`** | **`438`** | **`+$3,445.01`** | **`+$24,451.16`** |

### Year-by-Year Closed-Position Realized Trade P&L (`Official Entry`, `USDT`)

| Year | Market Backdrop | Closed-Position Trade P&L (`USDT`) | Positions | Regime Split |
| :---: | --- | ---: | ---: | --- |
| **2022** | Crypto Winter (`-71%` B&H) | **`+$14,035.31`** | `54` | In-Sample (`2022–2024`) |
| **2023** | Bull Recovery | **`+$7,345.60`** | `86` | In-Sample (`2022–2024`) |
| **2024** | Secular Bull / Rotations | `-$21,617.92` | `110` | In-Sample (`2022–2024`) |
| **2025** | Choppy Top | **`+$25,805.30`** | `74` | Out-of-Sample (`2025–2026`) |
| **2026** | Bear Market (`-48%` B&H) | `-$4,562.13` | `114` | Out-of-Sample (`2025–2026`) |
| **Total** | **Full 5-Year Cycle** | **`+$21,006.15`** *(excl. `+$3,445.01` funding)* | **`438`** | **IS `-$237.01` / OOS `+$21,243.17`** |

---

## 3. Exact Reproduction Instructions

All commands are run from the `BYTEX-TRADE/bytex` repository root (`.NET 10 SDK` as pinned in `global.json`).

### Step 1: Fetch the Real 5-Year Binance USD-M Perpetual Catalog (Bars + Funding)

A self-contained native BYTEX downloader using `BinanceHttp`, `BinanceInstrumentProvider`, `BinanceHistory.FetchBarsAsync`, `BinanceHistory.FetchFundingRatesAsync`, and `MarketArchive` is included under `tools/`:

```bash
dotnet run --project examples/community/newgodev-crypto-perp-cross-sectional/tools/FetchCatalog.csproj -- \
  --output ./catalog --start 2022-01-01T00:00:00Z --end 2026-12-20T04:00:00Z
```

### Step 2: Run Unit & Integration Tests (22 Tests)

```bash
dotnet test examples/community/newgodev-crypto-perp-cross-sectional/tests/CryptoPerpCrossSectional.Tests.csproj
```

Covers pure-`decimal` `ComputeDecimalLn` & Newton–Raphson `ComputeDecimalSqrt`, EWMA convergence, 3-horizon vol-adjusted momentum, degenerate buffer guards, exact zero-sum dollar-neutral inverse-vol weighting, single-asset cap preservation of exact `sum(w) == 0`, contrarian funding-crowding penalty, extreme short-squeeze guard, score hysteresis, minimum momentum dispersion gate, drawdown brake linear taper & latch hysteresis, constructor validation, plugin registration, synthetic 4-perp regime-rotation backtest with bit-for-bit determinism, intra-timestamp bar arrival-order invariance, synthetic funding-penalty ablation, bear-crash dollar-neutral survival (`0` liquidations), `OnSave`/`OnLoad` state checkpointing, `OnReset`, unready asset exclusion, and deterministic tie-breaking.

### Step 3: Build the Release Plugin & Run the 5-Year Backtest

```bash
dotnet build examples/community/newgodev-crypto-perp-cross-sectional/CryptoPerpCrossSectional.csproj -c Release -o ./plugins/crypto-perp-cross-sectional

dotnet run -c Release --project src/Bytex.Cli -- \
  --plugins ./plugins/crypto-perp-cross-sectional \
  backtest \
  --config examples/community/newgodev-crypto-perp-cross-sectional/backtest.json \
  --output ./reports
```

### Step 4: Verify Determinism

Running Step 3 twice produces bit-for-bit identical canonical `result.json` outputs (excluding wall-clock `runStarted`, `runFinished`, `elapsedSeconds`):

- **Canonical `result.json` SHA-256:** `5cecffa93f10bf807e8c4dcf92b03e8be9c593e0f57068da09eb60e4dbb6ae39`

---

## 4. Risks & Limitations

- **Cross-Sectional Momentum Reversal Risk:** Abrupt short-covering rallies in lagging perpetuals (such as parts of `2024`, `-$21,617.92`) can cause rapid mark-to-market drawdowns between 72-hour rebalances before the 7d/21d/42d momentum signals rotate.
- **Small Cross-Section Concentration:** Running a `2` long / `2` short book across 4 liquid majors exposes each position to idiosyncratic ecosystem shocks (e.g., `BNBUSDT-PERP` `-$38,387.45` combined realized PnL); expanding the perpetual universe reduces single-name variance.
- **Bar-Level Execution Assumptions:** All `1,113` orders pay Binance's full conservative `0.05%` USD-M taker fee (`$12,024.80` total) under `BarExecutionMode.OhlcPath`, but bar-level backtests do not simulate L2 order-book depth during flash crashes or exchange auto-deleveraging (ADL).

---

### Provenance & Verification Notes

- **Committed LF `result.json` SHA-256:** `2a067878bf1c7123398a9642be7ac574efc4c3e2d6ce423adee9c810e837af66`
- **AI disclosure:** Strategy design, verification scripts, and documentation were assisted by an AI coding assistant under human direction; all builds, tests, validations, and backtests were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`).
