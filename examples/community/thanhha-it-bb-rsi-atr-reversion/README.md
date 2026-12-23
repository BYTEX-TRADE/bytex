# Bollinger-RSI Oversold Mean-Reversion with ATR Risk Bracket

An original Bytex Engine v2 JSON strategy (`schemaVersion: "2.0"`) combining **Bollinger Bands (`ind.bbands`)**, **RSI (`ind.rsi`)**, and **ATR (`ind.atr`)** with explicit **post-close cooldown (`risk.cooldown`)**, **daily loss circuit breaker (`risk.dailyLoss`)**, and **automated bracket exit management (`risk.exit`)**.

---

## Trading Idea & Rules

- **Market:** `bx-market:v2/SIM/BTCUSDT` (SIM cash account, netting OMS)
- **Candle Input:** 1-minute last-price bars (`bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider`)
- **Entry Conditions (Long, `onlyWhenFlat: true` — all 4 required via `cond.all`):**
  1. `close < BollingerBands(period=20, k=2.0).lower` (short-term downside stretch)
  2. `RSI(period=14) < 32` (oversold momentum confirmation)
  3. `risk.cooldown(bars=15, afterAnyClose=true)` is `ok` (prevents immediate re-entry churn)
  4. `risk.dailyLoss(limit=2%, unit=percentOfBalance)` is `ok` (daily loss circuit breaker)
- **Position Sizing:** Fixed `0.25 BTC` market buy order (`act.order`).
- **Exit & Risk Management (`risk.exit`):**
  - **Stop-Loss:** `2.0 × ATR(14)` below fill price (`anchor: "entry"`, `unit: "atr"`).
  - **Take-Profit:** `2.0R` above fill price (`unit: "r"`).
  - **Trailing Stop:** Moves stop to breakeven `+0.1%` once unrealized profit reaches `+1.0R`.
  - **Time Stop:** Closes any open position after `90` bars (`90` minutes) to avoid holding stale mean-reversion trades.

---

## Dataset & Reproduction Commands

- **Engine / Environment:** `BYTEX-TRADE/bytex` (`main`, `.NET SDK 10.0.405`, Windows 11 x64)
- **Input Dataset:** Deterministic built-in sample catalog (`5,000` 1-minute bars of `SIM/BTCUSDT`, `2025-01-01T00:01:00Z` → `2025-01-04T11:20:00Z`) generated via `Bytex.Examples`:

```powershell
# 1. Generate the deterministic 5,000-bar sample catalog
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000

# 2. Validate the v2 strategy document (same validator as CI)
dotnet run --project src/Bytex.Cli -- documents validate `
  --document examples/community/thanhha-it-bb-rsi-atr-reversion/strategy.json `
  --catalog ./catalog

# 3. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest `
  --config examples/community/thanhha-it-bb-rsi-atr-reversion/backtest.json `
  --output ./reports
```

The Engine writes `reports/thanhha-it-bb-rsi-atr-reversion-001/result.json`, which matches the committed `result.json` in this directory.

---

## Verified Summary Figures (`result.json`)

- **Run ID:** `thanhha-it-bb-rsi-atr-reversion-001` (`faultedStrategies: []`)
- **Bars Processed:** `5,000` (`2025-01-01T00:01:00Z` to `2025-01-04T11:20:00Z`)
- **Starting Balances:** `100,000.00 USDT`, `2.00 BTC`
- **Total Orders / Positions:** `55` orders, `18` positions (`17` closed, `1` open at end of window)
- **Ending Balances:** `84,871.09 USDT`, `2.25 BTC` (includes `0.25 BTC` open position)
- **Total PnL (USDT):** `-747.89 USDT` (`-0.75%`; realized `-777.36 USDT`, unrealized `+29.48 USDT`)
- **Total Commissions:** `458.78 USDT`
- **Maximum Drawdown (USDT):** `876.64 USDT` (`0.88%`)
- **Validation Output:** `Bollinger-RSI Oversold Mean-Reversion with ATR Risk Bracket: valid (0 warnings)`

*(Note: On this strongly trending synthetic 5,000-bar uptrend sample, tight 1-minute mean-reversion stops naturally incur high taker fees and low win rate while the `risk.exit` bracket and `0.88%` max drawdown cap risk cleanly as designed.)*
