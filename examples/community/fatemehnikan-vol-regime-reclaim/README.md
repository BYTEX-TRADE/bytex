# Volatility-Regime Exhaustion Reclaim (C# Strategy Plugin)

An original compiled C# strategy plugin (`VolRegimeReclaimStrategy`) evaluated on **1 full year of real OKX `BTC-USDT` spot 1-hour candles** (`2025-07-01` to `2026-07-01`, `8,760` bars), built around an explicit cancel-confirmed order-lifecycle state machine for cash spot accounts.

## Trading Idea & Architecture

Mean-reversion dip buyers typically suffer severe drawdowns during macro bear regimes and volatility cascades. This strategy combines a **volatility-regime filter**, **trend-adaptive RSI threshold**, **prior-bar volume confirmation**, and **strict exchange-side risk controls**:

1. **Volatility & Trend Regime Filter:**
   - Computes `ATR(14) / ATR(56)` and blocks entries whenever short-term volatility exceeds `1.45×` long-term volatility (`MaxVolRatio`), avoiding waterfall cascades.
   - Blocks counter-trend mean reversion when `ADX(14) > 34` (`MaxAdx`).
   - Uses `EMA(200)` (`TrendEmaPeriod`) to adapt the oversold requirement: `RSI(14) <= 36` above `EMA(200)`, tightening to `RSI(14) <= 26` below `EMA(200)`.
2. **Two-Step Exhaustion + Reclaim Entry:**
   - **Arm:** Bar low pierces `BollingerBands(20, 2.0)` lower band while RSI meets the regime-adaptive threshold and regime guards pass.
   - **Trigger (within 2 bars):** Bullish candle (`Close > Open`) closing back above `BB.Lower` and above the exhaustion bar's midpoint, confirmed by volume `>= 1.05×` the **prior-20-bar** volume average (snapshotted before updating the SMA to avoid self-inclusion).
3. **Exact-Decimal Risk Sizing & Guards:**
   - Risks `1.0%` of estimated account equity (`quoteTotal + baseTotal * close`) divided by `1.75 × ATR(14)`, capped at `35%` max notional exposure (`MaxNotionalFraction`).
   - UTC daily realized-loss circuit breaker (`2.5%` of day-start equity) halts new entries until the next UTC day.
   - `6`-bar flat-only cooldown after any closed position.
   - Zero `double`/`float` arithmetic on prices, quantities, or balances; all constructor parameters validated.
4. **Cancel-Confirmed Cash-Account Order State Machine (`TradePhase`):**
   - Explicitly tracks `Flat → EntryPending → Open → ReplacingStop → Exiting`.
   - Places an exchange-side `StopMarket` sell order sized to `min(NetPosition, BalanceFree(BTC))` once base balance settles, plus a continuous bar-close hard-stop backstop.
   - Ratchets the resting stop to fee-buffered breakeven (`entry × 1.002`) once price reaches `+1.0R`, waiting for `OnOrderCanceled` before submitting the replacement stop so cash-account base locks never cause double-sells or balance denials.
   - Exits cleanly via cancel-then-close on profitable mean reversion (`Close >= BB.Middle` and `>= +1.25R`), full `+2.5R` target, or `36`-hour time stop (`MaxHoldBars`).

## Market, Real Dataset, and Assumptions

- **Base engine commit:** `0cc833dadc17d5e616a2109f1c7f184541184ab8` (BYTEX Engine 1.0.1 / V2 SDK)
- **Market:** `bx-market:v2/OKX/BTC-USDT` (`bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider`)
- **Dataset:** `8,760` real confirmed 1-hour candles from OKX public REST API (`/api/v5/market/history-candles`, no API key required) covering **`2025-07-01T01:00:00Z` – `2026-07-01T00:00:00Z`** (`fetch_okx_candles.py`, CSV SHA-256: `8bae51414c66746f384a0402af6f0dfaefa0185d6ba1da49b86c4db97d0e6477`).
- **Starting balance & fees:** `100,000 USDT` (`Cash` account on `OKX`) using live-fetched OKX spot instrument precision, lot size, and fee schedule (`0.10%` taker).
- **Honest stress-test note:** Over this 1-year real window, spot `BTC-USDT` fell **−45.28%** (`107,140.1 → 58,628.0 USDT`). Because this is an un-curve-fitted long-only spot strategy, it finished modestly negative (**−3.26%**, `3.39%` max drawdown), demonstrating strict capital preservation (`+42.02%` vs buy-and-hold), zero order rejections/denials, and tightly bounded single-trade losses (`−656.41 USDT` worst trade = `−0.66%` of capital).

## Build and Reproduce the Run

Run all commands from the repository root (`.NET 10 SDK` and Python 3 required; no API keys needed):

```sh
# 1. Build the C# strategy plugin
dotnet build examples/community/fatemehnikan-vol-regime-reclaim/VolRegimeReclaim.csproj

# 2. Fetch the 1-year real OKX BTC-USDT 1H candles (prints SHA-256)
python3 examples/community/fatemehnikan-vol-regime-reclaim/fetch_okx_candles.py ./okx_btcusdt_1h_1y.csv

# 3. Populate the Parquet catalog with live OKX spot instruments and the CSV bars
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog-okx --venue OKX --instrument-type Spot --quote USDT

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-okx --file ./okx_btcusdt_1h_1y.csv --kind bars \
  --instrument bx-market:v2/OKX/BTC-USDT \
  --candle-series bx-candle:v2/OKX/BTC-USDT/hour/1/last/provider \
  --timestamp-format iso

# 4. Run the deterministic backtest using the compiled plugin
dotnet run --project src/Bytex.Cli -- \
  --plugins examples/community/fatemehnikan-vol-regime-reclaim/bin/Debug/net10.0 \
  backtest \
  --config examples/community/fatemehnikan-vol-regime-reclaim/backtest.json \
  --output ./reports

# 5. Verify bit-for-bit determinism against submitted result.json
diff -u \
  <(jq 'del(.runStarted,.runFinished,.elapsedSeconds)' examples/community/fatemehnikan-vol-regime-reclaim/result.json) \
  <(jq 'del(.runStarted,.runFinished,.elapsedSeconds)' reports/fatemehnikan-vol-regime-reclaim/result.json)
```

## Verification Figures (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Plugin build | `0 Warning(s), 0 Error(s)` | `.NET 10.0.405` |
| Bars processed (`iterations`) | `8,760` | Real OKX 1H bars (`2025-07-01` – `2026-07-01`) |
| Underlying BTC-USDT buy & hold | `-45.28%` | `107,140.1 → 58,628.0 USDT` |
| Faulted strategies / denied orders | `0` / `0` | Clean cash-account stop lifecycle |
| Total orders / fills | `29` orders / `22` fills | `11` closed positions, `0` open |
| Win rate | `18.18%` (`2` winners / `9` losers) | Bear-market stress window |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `96,742.74724567` | `USDT` (`0 BTC`) |
| Realized / Total PnL | `-3,257.25275435` (`-3.26%`) | `USDT` (net of `760.38391544 USDT` fees) |
| Max drawdown | `3,392.29030658` (`3.39%`) | `USDT` (vs `-45.28%` underlying decline) |
| Largest winner / largest loser | `+364.01` / `-656.41` | `USDT` (worst single loss `-0.66%` of capital) |
