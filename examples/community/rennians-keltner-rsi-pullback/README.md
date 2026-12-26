# Keltner-RSI Trend Pullback (`rennians-keltner-rsi-pullback`)

An original Bytex Engine v2 JSON strategy (`strategy.json`) by `@RenNians` for long-only spot `OKX/BTC-USDT` trading on **4-hour bars** that combines multi-factor trend/regime filtering, Keltner Channel volatility pullbacks, RSI momentum exhaustion, loss-cooldown and daily-loss guards, capped risk-percent sizing, and ATR-buffered stop/target/trailing/time-stop exits.

## Trading Thesis & Rationale

Simple trend crossovers (such as `ema-cross`) suffer heavy fee drag and whipsaws during sideways consolidations, while breakout entries (such as `breakout-retest`) often buy extended candles right before mean-reverting pullbacks.

This strategy separates **regime identification**, **pullback timing**, **portfolio risk gating**, and **trade management** into four explicit layers across 21 built-in catalog nodes and a two-phase state machine (`scan` -> `manage`):

1. **Trend Direction & Regime Filter (`regimeOk`)**
   - `ind.ema` (`period = 50`) defines the intermediate trend on 4-hour bars (~8.3 days); price must close above the EMA (`bars:close > trendEma:value`).
   - `ind.slope` (`lookback = 5`) confirms the trend EMA is actively rising (`trendSlope:value > 0`), staying flat when the average flattens or rolls over.
   - `ind.adx` (`period = 14`) requires `ADX >= 18` and bullish directional dominance (`plusDi > minusDi`), filtering out low-conviction chop and bearish trends.
2. **Volatility Pullback & Momentum Reset (`pullbackOk`)**
   - `ind.keltner` (`period = 20`, `atrPeriod = 14`, `k = 2.0`) frames an ATR-scaled volatility channel around price.
   - `cond.inBand` requires the close to pull back into the lower half of the channel (`kc:lower <= bars:close <= kc:middle`), entering on controlled dips instead of chasing upper-band extensions or catching falling knives below `kc:lower`.
   - `ind.rsi` (`period = 14`) must cool to `<= 52`, confirming short-term momentum has reset before re-entry.
3. **Portfolio Risk Guards (`riskOk`)**
   - `risk.cooldown` enforces a `6`-bar (24-hour) cooldown after any losing trade (`afterAnyClose = false`) to prevent clustered losses during regime reversals.
   - `risk.dailyLoss` halts new entries if intraday drawdown exceeds `2.5%` of account balance (`unit = "percentOfBalance"`).
4. **Capped Risk-Percent Sizing & Lifecycle Management (`buy` + `protect`)**
   - `act.order` enters via market buy (`onlyWhenFlat = true`) sized at `riskPercent = 1.0%` referenced to `kc:lower`, with an explicit hard cap of `maxPercentOfBalance = 25%` so tight-volatility regimes cannot over-allocate spot capital.
   - `risk.exit` manages every open position with:
     - **Protective stop**: anchored to `kc:lower` minus `0.5 * ATR(14)` (giving price a small volatility buffer below the sizing reference level, keeping realized stop-outs under ~1.5% of equity).
     - **Take-profit target**: `3.0R` resting limit exit (earning maker fees on target fills).
     - **ATR trailing stop**: activates after `+1.5R` and trails `2.5 * ATR(14)` behind bar close to lock in trend extensions.
     - **Time stop**: closes stagnant positions after `60` bars (10 days) to recycle capital.
   - A two-phase state machine (`scan` -> `manage` on `buy:filled`, `manage` -> `scan` on `protect:closed`) ensures entry conditions evaluate only while flat while indicators and risk guards remain continuously updated.

## Market, Timeframe & Parameters

- **Instrument**: `bx-market:v2/OKX/BTC-USDT` (OKX spot BTC/USDT, quote currency `USDT`, base currency `BTC`, OKX tier-1 instrument fees loaded directly via `catalog fetch-instruments`: `0.08%` maker / `0.10%` taker)
- **Candle Series**: `bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider` (4-hour close-stamped real OKX spot candles, matching `docs/integrations/okx.md`)
- **Account**: `OKX` simulated cash account starting with `100,000.00 USDT` (`0 BTC`), default simulator bar volume participation (`barVolumeShare = 0.10`).

| Parameter | Default | Role |
| --- | --- | --- |
| `trendPeriod` | `50` | Slow trend EMA period (4H bars) |
| `slopeLookback` | `5` | EMA slope lookback window (bars) |
| `adxPeriod` | `14` | ADX / DI period (bars) |
| `adxMin` | `18` | Minimum ADX threshold for trend regime |
| `kcPeriod` | `20` | Keltner Channel center EMA period |
| `kcAtrPeriod` | `14` | ATR period for Keltner Channel and stop/trail offsets |
| `kcMult` | `2.0` | Keltner Channel half-width (ATR multiple) |
| `rsiPeriod` | `14` | RSI period (bars) |
| `rsiMax` | `52` | Maximum RSI allowed for pullback entry |
| `riskPct` | `1.0` | Per-trade stop-out risk (% of quote balance) |
| `maxAllocPct` | `25` | Hard notional allocation cap (% of free quote balance) |
| `stopAtrMult` | `0.5` | Protective stop buffer below `kc:lower` (ATR multiple) |
| `targetR` | `3.0` | Take-profit target (R-multiple) |
| `trailAfterR` | `1.5` | Unrealized profit threshold to activate trailing stop (R) |
| `trailAtrMult` | `2.5` | Trailing stop distance behind bar close (ATR multiple) |
| `timeStopBars` | `60` | Maximum holding window before market exit (bars = 10 days) |
| `cooldownBars` | `6` | Cooldown bars after a losing trade (24 hours) |
| `dailyLossPct` | `2.5` | Intraday loss circuit-breaker (% of balance) |

## Dataset Provenance & Reproducing the Run

- **Engine commit**: `0cc833d`
- **Market data source**: Public unauthenticated OKX REST endpoint `GET https://www.okx.com/api/v5/market/history-candles?instId=BTC-USDT&bar=4H` (no API key or subscription required).
- **Window**: Full 2 calendar years, open timestamps `2024-01-01T00:00:00Z` through `2025-12-31T20:00:00Z` (**4,386** confirmed 4-hour bars, re-stamped to bar close `2024-01-01T04:00:00Z` -> `2026-01-01T00:00:00Z` matching Bytex's `OkxAdapter` convention).
- **Deterministic CSV checksum (SHA-256)**:
  - `data/okx-btc-usdt-4h-2024-2025.csv` (287,520 bytes, 4,386 bars): `6011E681D60D916F409B1342FA363E3BE27021A8B0BAE245829E03EE9AA37840`

Run all commands from the repository root (Python 3 standard library only for the public OKX fetch helper):

```sh
# 1. Fetch 2024-2025 OKX BTC-USDT 4H bars (close-stamped CSV + SHA-256 verification)
python3 examples/community/rennians-keltner-rsi-pullback/fetch-okx-bars.py ./data/okx-btc-usdt-4h-2024-2025.csv

# 2. Populate the local Parquet catalog with real OKX spot instrument specs & 4H bars
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX --instrument-type Spot --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./data/okx-btc-usdt-4h-2024-2025.csv --kind bars --instrument "bx-market:v2/OKX/BTC-USDT" --candle-series "bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider" --timestamp-format iso

# 3. Validate the strategy document (standalone, against catalog, and under live rules)
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/rennians-keltner-rsi-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/rennians-keltner-rsi-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/rennians-keltner-rsi-pullback/strategy.json --environment live

# 4. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/rennians-keltner-rsi-pullback/backtest.json --output ./reports
```

The Engine writes `reports/rennians-keltner-rsi-pullback/result.json`, which reproduces the submitted `result.json` identically across all orders, fills, positions, account snapshots, and statistics (only wall-clock timestamps `runStarted`, `runFinished`, and `elapsedSeconds` vary per execution).

## Verifiable Backtest Figures (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Bars processed (`iterations`) | `4,386` | Real OKX 4H bars (`2024-01-01T04:00:00Z` -> `2026-01-01T00:00:00Z`) |
| Total events (`totalEvents`) | `341` | Deterministic order/fill/position events |
| Total orders (`totalOrders`) | `74` | Entry market buys + stop/target/trailing/time-stop exits |
| Total fills (`fills.length`) | `46` | `0` volume-bounded partial fills (`barVolumeShare = 0.10`) |
| Positions (`totalPositions`) | `23` | `23` closed, `0` open (`23` long, `0` short) |
| Win / Loss count | `10` / `13` | `43.48%` win rate (`0` breakeven) |
| Starting balance | `100,000.00 USDT` | `0.00000000 BTC` |
| Ending balance | `105,833.41541162 USDT` | `0.00000000 BTC` |
| Net realized PnL | `+5,833.41541161 USDT` | `+5.83%` net return (`0.00 USDT` unrealized) |
| Total commissions paid | `1,213.72197625 USDT` | OKX `0.10%` taker on entries/stops, `0.08%` maker on limit targets |
| Maximum drawdown | `4,932.41258134 USDT` | `4.61%` peak-to-trough (`4.6117%`) |
| Average winner / loser | `+1,821.31` / `-952.28 USDT` | `1.91x` payoff ratio (largest win `+3,181.24`, largest loss `-1,459.29`) |
| Profit factor | `1.47` | `1.4712` |
| Expectancy | `+253.63 USDT` | Per closed position (`+253.6268 USDT`) |
| Sharpe / Sortino ratio | `0.54` / `0.90` | Annualized ratios reported by Engine (`0.5438` / `0.9013`) |
| Average holding duration | `5d 05:23:28.70` | `451,408.70 s` across 23 closed trades |

## Behavior & Risk Trade-offs

- **Capital preservation over raw leverage**: Because `maxAllocPct = 25%` caps exposure to at most one-quarter of spot equity and `regimeOk` stays flat during extended downtrends, absolute return (`+5.83%`) is intentionally conservative compared to fully invested buy-and-hold, while holding maximum drawdown to **4.61%** across two volatile years of BTC price action.
- **Stop vs. sizing buffer**: Position size is computed against `kc:lower` (`1.0%` risk), while the protective stop sits `0.5 * ATR(14)` below `kc:lower` to absorb wick noise; combined with the `25%` notional cap, the worst realized single-trade loss across all 23 trades was `-1,459.29 USDT` (`-1.46%`).
- **Disclaimer**: Historical backtest results are provided strictly for strategy reproducibility and Bytex Engine verification, not as a live trading guarantee.
