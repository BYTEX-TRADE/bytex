# Market Regime Trend Pullback (`BTCUSDT` 4h Spot)

A 100% causal, long-only spot trend-following and pullback-reclaim strategy for `BTCUSDT` on 4-hour candles (`bx-market:v2/SIM/BTCUSDT`), expressed entirely in BYTEX Strategy Document v2.0 JSON (`strategy.json`).

The strategy gates entries by market regime—requiring macro trend alignment, minimum directional trend strength (`ADX(14)`), and non-exhausted short-term volatility (`ATR(14) / ATR(50)`)—before taking either calm EMA trend-initiation crosses or stacked-ribbon RSI pullback reclaims, with ATR-normalized risk sizing and an ATR trailing stop.

---

## Trading Thesis & Market Regime Logic

Trend-following strategies on spot crypto lose most of their edge during two regimes:
1. **Directionless sideways chop**, where moving-average crosses whipsaw repeatedly (`ADX(14) < 18`).
2. **Blow-off volatility spikes / exhaustion tops**, where short-horizon range expands far above baseline volatility (`ATR(14) / ATR(50) > 1.45`), causing wide stops and rapid mean-reversion snapbacks.

This strategy combines a two-part regime filter with two complementary, causal entry setups on `barClose`:

### 1. Regime & Trend Filters
- **Macro Trend Filter (`aboveMacro`)**: `close > EMA(200)` ensures trades only align with the primary 4h trend.
- **Trend Strength Gate (`adxOk`)**: `ADX(14) >= 18` filters out low-conviction, range-bound chop.
- **Volatility-Expansion Gate (`volCalm` / `volCalmPb`)**: `ATR(14) / ATR(50) <= 1.45` for EMA crossovers (`<= 1.35` for pullback reclaims) blocks entries during extreme short-term volatility expansion.

### 2. Dual Causal Entry Setups (`cond.any`)
- **Setup A — Calm Regime Trend Initiation (`crossSetup`)**:
  - `EMA(21)` crosses above `EMA(50)` (`cond.cross`, `confirm: "barClose"`)
  - While `close > EMA(200)`, `ADX(14) >= 18`, and `ATR(14) / ATR(50) <= 1.45`
- **Setup B — Stacked-Ribbon Pullback Reclaim (`pullbackSetup`)**:
  - Full bullish EMA hierarchy: `EMA(21) > EMA(50) > EMA(200)` and `close > EMA(200)`
  - While `ADX(14) >= 18` and `ATR(14) / ATR(50) <= 1.35`
  - Momentum turns back up out of a pullback: `RSI(14)` crosses above `48` (`cond.cross`, `confirm: "barClose"`)

### 3. Position Sizing & Risk Management
- **Volatility-Normalized Risk Sizing (`act.order`)**:
  - `mode: "riskPercent"`, `value: 1.5` (risks 1.5% of free `USDT` balance against the `2.0 * ATR(14)` initial stop distance)
  - Capped by `maxPercentOfBalance: 35` so low-volatility entries never over-concentrate capital
  - `onlyWhenFlat: true`, reinforced with explicit `entry` / `manage` phase transitions (`buy:filled` -> `protect:closed`)
- **Adaptive Exit Protection (`risk.exit`)**:
  - **Initial Stop**: `entry - 2.0 * ATR(14)` (`StopMarket`, reduce-only)
  - **Target**: Uncapped (`target.unit: "none"`), letting sustained macro trends compound rather than clipping winners early
  - **Trailing Stop**: Activates at `+1.5R` (`+3.0 * ATR(14)` unrealized close profit) and trails `2.5 * ATR(14)` behind bar closes (locking in at least `+0.5 * ATR(14)` on activation and ratcheting strictly upward)
- **Portfolio Guards**:
  - **Loss Cooldown (`risk.cooldown`)**: Waits `2` bars (`8 hours`) after any losing close before permitting a new entry
  - **Daily Loss Limit (`risk.dailyLoss`)**: Halts new entries if UTC intraday realized losses exceed `5.0%` of free balance

---

## Strategy Parameters (`strategy.json`)

| Parameter | Value | Range | Purpose |
| --- | ---: | --- | --- |
| `fastEma` | `21` | `5..100` | Fast ribbon EMA period |
| `midEma` | `50` | `10..200` | Medium trend EMA period |
| `macroEma` | `200` | `50..500` | Macro trend filter EMA period |
| `adxPeriod` | `14` | `5..50` | ADX lookback |
| `adxMin` | `18` | `10..40` | Minimum ADX trend strength threshold |
| `atrFastPeriod` | `14` | `5..50` | Short-horizon ATR (sizing, stop, numerator) |
| `atrSlowPeriod` | `50` | `20..200` | Baseline ATR (volatility-ratio denominator) |
| `atrRatioMax` | `1.45` | `1.0..3.0` | Max `ATR(14)/ATR(50)` for EMA crossover |
| `atrRatioPullbackMax` | `1.35` | `1.0..3.0` | Max `ATR(14)/ATR(50)` for pullback reclaim |
| `rsiPeriod` | `14` | `5..50` | Pullback oscillator period |
| `rsiTrigger` | `48` | `30..70` | RSI reclaim cross-above level |
| `stopAtrMult` | `2.0` | `0.5..6.0` | Initial protective stop distance (`× ATR(14)`) |
| `trailAfterR` | `1.5` | `0.5..5.0` | Unrealized R-multiple activating ATR trail |
| `trailAtrMult` | `2.5` | `0.5..6.0` | Trailing stop distance (`× ATR(14)`) |
| `riskPct` | `1.5` | `0.1..5.0` | Account risk budget per trade (`%`) |
| `maxBalancePct` | `35` | `5..100` | Position notional cap (`%` of free balance) |
| `cooldownBars` | `2` | `1..50` | Bars waited after a losing position closes |
| `dailyLossPct` | `5.0` | `1..25` | Intraday UTC realized loss limit (`%`) |

---

## Market Data & Simulation Assumptions

- **Engine Version**: BYTEX Engine `1.0.1` (base commit `9a6856b`)
- **Market / Instrument**: `bx-market:v2/SIM/BTCUSDT` (`CurrencyPair`, Spot, tick `0.01 USDT`, step `0.00001 BTC`, min qty `0.00001 BTC`, min notional `5 USDT`)
- **Candle Series**: `bx-candle:v2/SIM/BTCUSDT/hour/4/last/provider` (`4-hour` last-price bars)
- **Data Source**: Real Binance Spot public REST API (`https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=4h`)
- **Period Covered**: `2024-01-01T00:00:00Z` to `2026-12-19T20:00:00Z` (`6,504` bars; `--start 2024-01-01T00:00:00Z --end 2026-12-20T00:00:00Z`)
- **CSV SHA-256 Checksum**: `ca9b9d7226433d1a676ba55bdf92ebf49154c90c4dd5085e14ae1b70ac9e6a9c`
- **Starting Balance**: `100,000.00 USDT` (`accountType: "cash"`, `omsType: "netting"`)
- **Commission Assumption**: `0.10%` (`0.001`) per fill (`feeModel: { "kind": "percent", "rate": 0.001 }`, matching Binance Spot tier-0 maker/taker fees)
- **Bar Execution**: `ohlcPath` (verified identical across `highFirst`, `lowFirst`, and `tickSizePath`)

---

## Reproducing the Backtest

Run all commands from the repository root:

### 1. Fetch Real Historical Data & Populate `./data/catalog`

```sh
python examples/community/devC-here-regime-trend-pullback/fetch_data.py --catalog ./data/catalog --verify-sha256
```

This downloads all `6,504` 4-hour `BTCUSDT` candles from Binance Spot into a temporary CSV, verifies its SHA-256 checksum (`ca9b9d7226433d1a676ba55bdf92ebf49154c90c4dd5085e14ae1b70ac9e6a9c`), registers `bx-market:v2/SIM/BTCUSDT` via `bytex catalog add-instrument`, and imports the Parquet bars via `bytex catalog import-csv` (leaving no extra JSON files under `examples/`).

### 2. Validate the Strategy Document

```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/devC-here-regime-trend-pullback/strategy.json --catalog ./data/catalog
```

Expected output:

```text
Market Regime Trend Pullback: valid (0 warnings)
```

### 3. Run the Backtest

```sh
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/devC-here-regime-trend-pullback/backtest.json --output ./reports
```

The Engine writes `./reports/devc-here-regime-trend-pullback/result.json`, matching `examples/community/devC-here-regime-trend-pullback/result.json` identically across all orders, fills, positions, equity points, and statistics.

---

## Backtest Results (`USDT` Account)

All metrics below are directly from `result.json` produced by BYTEX Engine `1.0.1`:

| Metric | Value | Units / Notes |
| --- | ---: | --- |
| **Starting Balance** | `100,000.00` | `USDT` |
| **Ending Balance** | `130,835.32` | `USDT` (`130835.32092572`) |
| **Net Profit / Loss** | `+30,835.32` | `USDT` (`+30.84%` total return) |
| **Total Commissions** | `3,486.33` | `USDT` (`0.10%` per fill, `84` orders) |
| **Max Drawdown** | `7,271.41` | `USDT` (`6.55%` peak-to-trough) |
| **Profit Factor** | `2.44` | Gross profit / gross loss (`2.4387`) |
| **Sharpe Ratio** | `1.03` | Annualized daily equity return ratio (`1.0291`) |
| **Sortino Ratio** | `1.98` | Annualized downside-deviation ratio (`1.9848`) |
| **Total Positions** | `42` | `42` closed, `0` open (`42` long, `0` short) |
| **Win Rate** | `50.0%` | `21` winners / `21` losers |
| **Average Winner** | `+2,488.98` | `USDT` (`+2.44x` avg loser) |
| **Average Loser** | `-1,020.63` | `USDT` |
| **Largest Winner / Loser** | `+8,947.65` / `-1,627.35` | `USDT` |
| **Expectancy** | `+734.17` | `USDT` per closed position |
| **Avg Trade Duration** | `5d 10h 45m 43s` | `470,742.86` seconds |

### Yearly Consistency Breakdown

| Year | Closed Trades | Winners (`Win %`) | Net Realized PnL (`USDT`) |
| --- | ---: | ---: | ---: |
| `2024` | `17` | `9` (`52.9%`) | `+14,678.50` |
| `2025` | `12` | `6` (`50.0%`) | `+8,392.38` |
| `2026` | `13` | `6` (`46.2%`) | `+7,764.44` |

### Component Ablation & Execution Robustness

- **Setup A alone** (`EMA(21) × EMA(50)` calm cross): `18` trades, `50.0%` WR, `+16,875.91 USDT`, `4.55%` DD, PF `2.90`, Sharpe `0.84`.
- **Setup B alone** (stacked ribbon + `RSI(14) × 48` pullback reclaim): `29` trades, `48.3%` WR, `+12,587.26 USDT`, `5.38%` DD, PF `1.89`, Sharpe `0.62`.
- **Without `ADX(14) >= 18` chop filter**: `57` trades (+`15` whipsaw entries), win rate drops to `45.6%`, drawdown rises to `7.15%`, commissions climb `44%` to `$5,028.96`, and Profit Factor drops from `2.44` to `2.05`.
- **Intra-bar path invariance**: Re-running under `ohlcPath`, `highFirst`, `lowFirst`, and `tickSizePath` bar execution modes yields identical results (`42` positions, `+30,835.32 USDT`, `6.55%` max drawdown, PF `2.44`, Sharpe `1.03`).

---

## AI Disclosure

This community strategy (`strategy.json`, `backtest.json`, `fetch_data.py`, `result.json`, and `README.md`) was researched, implemented, validated, and backtested with the assistance of an AI coding agent directly against BYTEX Engine `1.0.1` (`src/Bytex.Cli`) using verified historical Binance Spot market data.
