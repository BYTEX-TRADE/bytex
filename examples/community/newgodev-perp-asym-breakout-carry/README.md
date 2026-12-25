# PerpAsymBreakoutCarry — Asymmetric Long/Short Volatility-Buffered Perpetual Breakout with Funding-Climax Defense

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Plugin ID:** `newgodev.perp-asym-breakout-carry` (`PerpAsymBreakoutCarry.dll`)
- **Strategy Type:** Native C# `Strategy<PerpAsymBreakoutCarryConfig>` plugin (`IPlugin`, 100% pure `decimal` math — zero IEEE-754 binary floating-point arithmetic)
- **Markets:** 4 Binance USD-M Perpetuals (`BTCUSDT-PERP`, `ETHUSDT-PERP`, `SOLUSDT-PERP`, `BNBUSDT-PERP`) on 4-hour OHLCV bars + real 8-hour historical funding settlements
- **Backtest Window:** `2022-01-01T00:00:00Z` → `2026-12-20T04:00:00Z`

---

## 1. Trading Thesis & Asymmetric Perpetual Microstructure Architecture

Crypto perpetual markets exhibit pronounced **directional asymmetry**: bull expansions grind higher over longer windows with high upside drift, whereas bear breakdowns accelerate abruptly via forced liquidations. Meanwhile, 8-hour perpetual funding rates expose **leveraged crowding and squeeze fragility** directly on the order book.

`PerpAsymBreakoutCarry` combines asymmetric Long/Short volatility-buffered breakouts with perpetual funding-rate risk controls in 100% pure `decimal` math:

1. **Asymmetric Dual-Horizon Macro Filter & Volatility-Buffered Breakout (`AsymBreakoutMath.EvaluateBreakoutEntry`):**
   - Requires dual-EMA trend alignment (`EMA(72) > EMA(240)` and `close > EMA(240)` for longs; reversed for shorts).
   - **Asymmetric completed-bar channels (strictly zero lookahead):** `30`-bar (`5d`) highest-high `+ 0.25 × ATR(20)` buffer for **long** breakouts vs faster `20`-bar (`3.3d`) lowest-low `- 0.25 × ATR(20)` buffer for **short** breakdowns.
   - **Stop-hunt & blow-off filters:** Bar close-location conviction (`CLV >= 0.55` for longs, `<= 0.45` for shorts), anti-chase cap (`<= 2.0 × ATR(20)` past breakout level), and volatility-expansion cap (`ATR(20) / EMA_ATR(120) <= 1.85`).
2. **Perpetual Funding-Crowding Veto & Carry-Tilted Risk Sizing (`SubscribeFundingRates` / `OnFundingRate`):**
   - Tracks 7-day funding EMA (`fundingEmaPeriod = 21`) and rolling 30-day Z-score (`fundingHistoryWindow = 90`).
   - Vetoes euphorically crowded **longs** (`EMA > +0.045% / 8h` or `Z > +2.0`) and squeeze-prone **shorts** (`EMA < -0.035% / 8h` or `Z < -1.75`).
   - Tilts per-trade risk budget (`1.00%` long / `0.75%` short base risk) to **`1.15×`** on positive-carry entries (e.g., shorting a breakdown with positive funding, longing a breakout with negative funding) and **`0.75×`** under mild crowding (`|Z| >= 1.0`).
3. **Dynamic Funding-Climax Trailing Exit & Liquidation-Safe Portfolio Risk:**
   - Asymmetric initial hard stops (`2.50 × ATR` long / `2.25 × ATR` short), fee-buffered breakeven lock at `+1.5R` (`0.25%` buffer = `2.5×` round-trip perp taker fees), monotonic trailing stop armed at `+1.0R` (`3.50 × ATR` long / `3.00 × ATR` short).
   - **Funding-Climax Profit Protection:** Dynamically tightens the trailing stop to **`2.00 × ATR`** on longs if `fundingZ >= +2.5` (euphoria) and **`1.75 × ATR`** on shorts if `fundingZ <= -2.2` (panic/squeeze risk).
   - Emergency adverse-funding exit (`>= 0.08% / 8h`), slow-EMA trend-flip exit, side-specific post-loss cooldown (`12` bars = `48h`), `40%` single-asset cap, `1.40×` portfolio gross cap on `2.0×` margin, smooth drawdown hysteresis brake (`10% -> 20%` DD down to `0.45×`, recover `<= 5%`), intra-timestamp arrival-order invariance, and full `OnSave` / `OnLoad` state persistence.

---

## 2. Verified 5-Year Backtest Results (`result.json`)

### Portfolio Summary (`BINANCE` USD-M Perpetuals, 4h + 8h Funding, `2022-01-01` → `2026-12-20`)

| Metric | With Real Funding (`result.json`) | Zero-Funding Ablation |
| --- | ---: | ---: |
| **Starting Equity** | `100,000.00 USDT` | `100,000.00 USDT` |
| **Ending Equity** | **`184,720.69 USDT`** | `191,827.62 USDT` |
| **Net Return** | **`+84.72%`** | `+91.83%` |
| **Max Drawdown** | **`22.80%`** (`$43,502.05`) | `22.28%` |
| **Profit Factor** | **`1.45`** | `1.44` |
| **Sharpe / Sortino** | **`0.65` / `1.06`** | `0.69` / — |
| **Expectancy** | **`+$225.39`** | — |
| **Orders / Closed Positions** | `814` / **`407/407`** (`0` open, `151W/256L`, `37.1%` WR) | `410` positions |
| **Commissions (`0.05%` taker/side)** | `$7,612.16` | — |
| **Real 8h Funding (`6,699` events)** | **`-$7,011.94`** | `$0.00` (`0` events) |
| **Liquidations / Faulted Strategies** | **`0` / `0`** | `0` / `0` |

### Per-Asset, Side & Year-by-Year Breakdown (Reconciled from `result.json`)

| Instrument | Closed Trades | Price PnL (post-fee, pre-funding) | Net Funding (`USDT`) | Net Combined (`USDT`) |
| --- | ---: | ---: | ---: | ---: |
| `BTCUSDT-PERP` | `103` | `+$18,524.41` | `-$2,876.78` | **`+$15,647.63`** |
| `ETHUSDT-PERP` | `105` | `+$6,360.69` | `-$2,477.23` | **`+$3,883.46`** |
| `SOLUSDT-PERP` | `99` | `+$33,300.49` | `-$2,156.59` | **`+$31,143.90`** |
| `BNBUSDT-PERP` | `100` | `+$33,547.04` | `+$498.65` | **`+$34,045.70`** |

- **By Side (price PnL, post-fee, pre-funding):** **Long** `178` trades **`+$83,641.32`** · **Short** `229` trades **`+$8,091.31`** (both sides profitable!).
- **By Exit Year (price PnL, post-fee, pre-funding):** `2022`: `-$350.21` · `2023`: `+$28,016.52` · `2024`: `+$29,329.83` · `2025`: `+$14,756.28` · `2026`: `+$19,980.21`
- **Determinism:** Two independent runs produced **`0` diffs** across all `6` CSV files (`accounts.csv`, `equity_USDT.csv`, `fills.csv`, `funding.csv`, `orders.csv`, `positions.csv`; `fills.csv` SHA-256 prefix `99e9b445628dca13`) and identical canonical `result.json` (excluding `runStarted`, `runFinished`, `elapsedSeconds`).
- **Committed LF `result.json` SHA-256:** `21c56c25d34da1faa907fff1f0b7148b774eba953abc0985281a067fc0c4a64a`

---

## 3. Exact Reproduction Instructions

All commands are run from the `BYTEX-TRADE/bytex` repository root (`.NET 10 SDK` as pinned in `global.json`).

### Step 1: Fetch the 5-Year Binance USD-M Perpetual Catalog (Bars + Funding)

```bash
dotnet run --project examples/community/newgodev-perp-asym-breakout-carry/tools/FetchCatalog.csproj -- \
  --output ./catalog --start 2022-01-01T00:00:00Z --end 2026-12-20T04:00:00Z
```

### Step 2: Run Unit & Integration Tests (22 Tests)

```bash
dotnet test examples/community/newgodev-perp-asym-breakout-carry/tests/PerpAsymBreakoutCarry.Tests.csproj
```

### Step 3: Build the Release Plugin & Run the 5-Year Backtest

```bash
dotnet build examples/community/newgodev-perp-asym-breakout-carry/PerpAsymBreakoutCarry.csproj -c Release -o ./plugins/perp-asym-breakout-carry

dotnet run -c Release --project src/Bytex.Cli -- \
  --plugins ./plugins/perp-asym-breakout-carry \
  backtest \
  --config examples/community/newgodev-perp-asym-breakout-carry/backtest.json \
  --output ./reports
```

### Step 4: Verify Determinism

Running Step 3 twice produces bit-for-bit identical canonical `result.json` outputs (excluding wall-clock `runStarted`, `runFinished`, `elapsedSeconds`).

- **Committed LF `result.json` SHA-256:** `21c56c25d34da1faa907fff1f0b7148b774eba953abc0985281a067fc0c4a64a`

---

## 4. Risks & Limitations

- **Range-Bound Whipsaw Drawdowns:** Trend-following breakout strategies experience clustered small stop-outs during extended sideways consolidations; the ATR entry buffer, close-conviction filter, and per-side cooldown mitigate but cannot eliminate chop drawdowns.
- **Taker Fee & Slippage Assumptions:** All fills execute at `bar.Close` paying Binance's full `0.05%` USD-M perpetual taker fee per side under `BarExecutionMode.OhlcPath`; live execution during sharp liquidation cascades can incur additional slippage beyond close-stamped OHLC bars.
- **AI disclosure:** AI tools assisted with architecture, unit-test authoring, documentation, and verification scripts; all builds, tests, determinism checks, and multi-year backtests are executed directly on BYTEX Engine `v1.0.1` (`0cc833da`).
