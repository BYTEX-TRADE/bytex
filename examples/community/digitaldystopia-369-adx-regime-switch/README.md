# ADX Dual-Regime Trend and Range Switch

An original BYTEX Engine v2 strategy document (`strategy.json`) that partitions the market into **directional trend** and **mean-reverting range** regimes using ADX and +DI/−DI, and runs two mutually exclusive entry modules with different risk geometry inside one graph. Entries only fire in a clearly defined regime; a deliberate **deadband** (ADX between 18 and 22) keeps the strategy flat during ambiguous transitions.

## Trading idea

Single-rule strategies apply the same logic to every market state: breakouts get faded in ranges, and mean-reversion gets run over in trends. This document separates regime classification from execution:

- **Regime classifier (`ind.adx`, period 14, 4h bars):**
  - **Trend regime:** `ADX >= 22` **and** `plusDi > minusDi` (directional pressure must be bullish, since ADX alone also rises during sell-offs).
  - **Range regime:** `ADX <= 18` (weak directional movement).
  - **Transition deadband:** `18 < ADX < 22` produces **no new entries** from either module.
- **Trend module — Donchian breakout (`ind.donchian`, 25 bars, `excludeCurrent: true`):**
  - Entry: bar close crosses above the prior 25-bar Donchian upper band (`cond.cross` above) while close is above `EMA(100)` (`ind.ema`) in the trend regime.
  - Protection (`risk.exit`): stop `3.0 × ATR(14)` below fill; **no fixed profit cap** (`target.unit = none`); ATR trailing stop (`4.0 × ATR(14)` behind close) activates after `+1.5 R` unrealized gain and never loosens; time stop after `240` bars (40 days on 4h).
- **Range module — Bollinger dip reversion (`ind.bbands`, 20, 2.0σ; `ind.rsi`, 14):**
  - Entry: close at or below the lower Bollinger band **and** `RSI(14) <= 42` in the range regime (`ADX <= 18`).
  - Protection (`risk.exit`): stop `2.0 × ATR(14)` below fill; **profit target wired dynamically to the Bollinger middle band** (`target.unit = level`, `targetLevel` from `bbands:middle`); stop moves to breakeven (+0.05%) after `+1.2 R`; time stop after `60` bars (10 days on 4h).

`onlyWhenFlat: true` on both `act.order` nodes and `risk.maxPositions` (`max: 1`, `thisInstrumentOnly: true`) ensure the modules never stack positions: whichever regime fires first owns the position until its own `risk.exit` closes it.

## Market, dataset, and provenance

- **Instrument:** `bx-market:v2/SIM/ETHUSDT` (Binance spot `ETHUSDT` OHLCV mapped to the simulated `SIM` cash venue so the venue and instrument market keys match 1:1). Instrument definition is committed at `instrument.json` (tick `0.01`, step `0.0001`, min notional `5 USDT`).
- **Candle series:** `bx-candle:v2/SIM/ETHUSDT/hour/4/last/provider` (4-hour last-trade bars, bar-close evaluation).
- **Window & coverage:** 6,576 bars from `2023-01-01T00:00:00Z` to `2025-12-31T20:00:00Z` (1,096 days including the 2024 leap day × 6 bars/day = 6,576 — exact calendar coverage, zero gaps).
- **Source (free, public, no API key):** Binance public spot kline archive monthly zips at `https://data.binance.vision/data/spot/monthly/klines/ETHUSDT/4h/ETHUSDT-4h-YYYY-MM.zip` for all 36 months `2023-01` through `2025-12`.
  - `data/ETHUSDT-4h-2023-2025.csv` was built deterministically by unzipping those 36 archives, deduplicating on `open_time`, normalizing timestamps to UTC ISO-8601 open time (`YYYY-MM-DDTHH:MM:SSZ`), sorting ascending, and writing columns `timestamp,open,high,low,close,volume`.
  - SHA-256 of `data/ETHUSDT-4h-2023-2025.csv`: `{'ETHUSDT-4h-2023-2025.csv': '98e885a5cab1786573a3beabd82fa3cea9cf4db80f591acdd0a011725d1456c0'}`.
  - Binance spot monthly archives are public exchange market data and redistributable.

## Position sizing, fees, and risk controls

- **Starting capital:** `100,000 USDT` on simulated `SIM` (`cash` account, `netting` OMS, no margin/leverage).
- **Real stop-risk position sizing (`riskPercent`):**
  - Quantity is sized from the distance between the signal price and the stop input (`close − stopAtr × ATR(14)`, computed by two `ind.math` nodes and wired into `act.order` `stop`).
  - Trend module risks `2.0%` of balance at its stop (`maxPercentOfBalance: 85%` notional ceiling).
  - Range module risks `0.8%` of balance at its tighter stop (`maxPercentOfBalance: 60%` ceiling).
- **Fees & execution assumptions (`backtest.json`):**
  - `feeModel`: `percent` rate `0.001` (**0.10% taker fee per side**, Binance non-VIP spot rate).
  - `barExecution`: `ohlcPath` (venue walks open → nearer extreme → farther extreme → close, so resting stops and targets fill intrabar).
  - `probFillOnLimit`: `1.0`, `probSlippage`: `1.0` (always apply one-tick adverse slip on top of candle-range market pricing), `fillModelSeed`: `42`.
  - `closePositionsAtEnd`: `true` — liquidates any open position at the final simulated timestamp so strategy and baseline both report fully realized ending cash.

## Parameter selection & out-of-sample protocol

Parameters were chosen on the **in-sample window 2023-01-01 to 2024-12-31** by maximizing Sharpe over a small grid subject to ≥15 closed trades, **before** running out-of-sample 2025. The exact same `strategy.json` (zero parameter overrides) was then evaluated on out-of-sample 2025 and on the full 2023–2025 window. 2025 is a genuine regime break for `ETHUSDT`: buy-and-hold lost money with a drawdown over 62%.

### Buy-and-hold baseline (`baseline-backtest.json` / `baseline-result.json`)

Same 4h bars, `100,000 USDT` start, 0.10% fee per side, identical execution model, investing `99.5%` of free USDT on bar 1 and liquidating at `closePositionsAtEnd`. All monetary values in **USDT**.

| Window / Metric | Strategy | Buy & Hold baseline |
| --- | ---: | ---: |
| Full 2023–2025: closed positions | `70` (36 winners / 34 losers) | `1` |
| Full: fills / total orders | `140` / `176` | `2` / `2` |
| Full: ending account value | **156194.35** | `247779.50` |
| Full: net PnL / return | `+56194.35` (**+56.19%**) | `+147779.50` (**+147.78%**) |
| Full: max drawdown | **19775.42 (13.10%)** | `220727.50 (65.04%)` |
| Full: commissions | `6201.52` | `347.13` |
| Full: Sharpe / Sortino | `0.901` / `1.644` | `0.657` / `1.012` |
| OOS 2025: return / max DD | **+9.21% / 8.49%** | **-11.56% / 61.58%** |
| OOS 2025: ending equity / closed trades | `109,205.99` USDT / `20` | `88,437.16` USDT / `1` |

In-sample only (2023–2024, run on a catalog restricted to 2023–2024 bars): `+50.52%` return, `13.10%` max drawdown, Sharpe `1.118`, `49` closed positions.

### Honest read & caveats

- **Raw 3-year return trails buy-and-hold** (`+56.19%` vs `+147.78%`). The trade-off is drawdown and regime survival: max drawdown is **13.10% vs 65.04%** (roughly 1/5th), Sharpe is higher (**0.901 vs 0.657**), and out-of-sample 2025 was positive (**+9.21%**) while buy-and-hold lost **-11.56%**.
- Cross-asset check with identical code and parameter values on `BTCUSDT` 4h: full 2023–2025 `+88.59%` return at `12.72%` max drawdown (buy-and-hold BTC: `+427.47%` return at `34.74%` max drawdown), OOS 2025 `+0.48%` vs buy-and-hold `-7.31%`.
- Single venue, single pair, long-only spot cash trading; fees of `6201.52` USDT were paid on full-period trading (higher fee tiers reduce net return).

## Reproduce the run

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8` (BYTEX `1.0.1`, .NET SDK `10.0.405`). Run all commands **from the repository root**.

The ready-to-read Parquet catalog (`catalog/`, ~430 KB) and the exact source CSVs (`data/`) are both bundled — no network download is needed to run the reported figures:

```sh
# 1. Validate the strategy document (standalone and against the bundled catalog)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/digitaldystopia-369-adx-regime-switch/strategy.json --catalog examples/community/digitaldystopia-369-adx-regime-switch/catalog

# 2. Run the committed backtest -> writes ./reports/digitaldystopia-369-adx-regime-switch/result.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/digitaldystopia-369-adx-regime-switch/backtest.json --output ./reports

# 3. Run the buy-and-hold baseline -> writes ./reports-bh/digitaldystopia-369-adx-regime-switch-bh/result.json
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/digitaldystopia-369-adx-regime-switch/baseline-backtest.json --output ./reports-bh
```

To rebuild `catalog/` offline from the committed CSVs using the Engine CLI (Python 3.10+ stdlib only) and rerun against it:

```sh
python examples/community/digitaldystopia-369-adx-regime-switch/build-catalog.py --in-place
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/digitaldystopia-369-adx-regime-switch/backtest.json --output ./reports
```

To rebuild the CSV from Binance's archive directly: download the 36 monthly zips at the URL pattern above, skip each CSV's `open_time` header row, concatenate data rows, write columns `timestamp,open,high,low,close,volume` with `open_time` (ms) formatted as `YYYY-MM-DDTHH:MM:SSZ` sorted ascending, and verify SHA-256 `{'ETHUSDT-4h-2023-2025.csv': '98e885a5cab1786573a3beabd82fa3cea9cf4db80f591acdd0a011725d1456c0'}`.

`result.json` is the exact output of running the committed `backtest.json`; rerunning reproduced every deterministic field identically (only `runStarted`, `runFinished`, `elapsedSeconds` differ). Spot-check figures (USDT): `totalOrders` = `176`, `fills` length = `140`, `totalPositions` = `70` (`70` closed, `0` open), `currencies[0].endingBalance` = `156194.35404062`, `currencies[0].totalPnl` = `56194.35404062`, `currencies[0].maxDrawdownPercent` = `13.104781963140105`, `currencies[0].totalCommissions` = `6201.52052038`. Baseline `baseline-result.json`: `currencies[0].endingBalance` = `247779.50199276`, `maxDrawdownPercent` = `65.04295021126349`.

AI disclosure: written with AI assistance; document validation, parameter selection, and all backtests were executed and verified locally.
