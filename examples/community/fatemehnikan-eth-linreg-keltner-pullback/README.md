# ETH Linear-Regression Keltner Pullback (JSON V2 Strategy)

An original, deterministic Bytex V2 strategy document (`strategy.json`) evaluated on **1 full year of real OKX `ETH-USDT` spot 4-hour candles** (`2025-07-01` – `2026-07-01`, `2,190` bars). It filters for statistically well-fitted uptrends using `ind.linreg` (`slope` and `rSquared`) and enters on bounded pullbacks that reclaim the Keltner Channel midline.

## Trading Idea

Trend-pullback strategies fail when they buy dips inside noisy, directionless chop. This strategy requires statistical trend quality first and a bounded midline reclaim second:

1. **Statistical Trend-Quality Gate (`ind.linreg`, period `30`):**
   - `lr:slope > 0` requires a positive least-squares regression slope.
   - `lr:rSquared >= 0.45` rejects noisy sideways markets where price does not fit a linear trend.
2. **Bounded Pullback & Midline Reclaim (`hunt` phase):**
   - Pullback arms when `trendQuality` holds, bar low touches or dips below `KeltnerChannel(20, 1.5, atrPeriod=14)` midline (`bars:low <= kc:middle`), and `RSI(14) <= 55`.
   - A `cond.time.afterBars` expiry (`pullbackWindowBars = 5`, 20 hours on 4H bars) resets `pullbackArmed` (`flow.latch`) if price fails to reclaim promptly.
   - Entry fires when `bars:close` crosses back above `kc:middle` (`cond.cross`, `confirm="barClose"`) while `trendQuality` and `pullbackArmed` are both active.
3. **Aligned Sizing & Four-Layer Risk Guards:**
   - **Aligned risk sizing:** `act.order` uses `riskPercent = 0.5%` sized against `kc:lower` (`onlyWhenFlat: true`), matching `risk.exit`'s protective stop anchor (`anchor: "level"`, `stopLevel = kc:lower`, `offset = 0 ATR`).
   - **Notional exposure cap:** `risk.exposure` caps open notional at `35,000 USDT`.
   - **Daily loss cap:** `risk.dailyLoss` pauses new entries at `2.0%` daily realized loss (`unit: "percentOfBalance"`).
   - **Cooldown & position cap:** `risk.cooldown` enforces `3` bars (`12` hours) after any close (`afterAnyClose: true`), and `risk.maxPositions` caps open positions at `1`.
4. **Two-Phase Trade Management (`manage` phase):**
   - Transitions `hunt → manage` on `buy:filled`.
   - `risk.exit` (`anchor: "averageEntry"`) manages the `kc:lower` stop, a `2.5R` take-profit target, a breakeven trail after `+1R`, and a `30`-bar (`5`-day) time stop.
   - An explicit trend-failure exit (`act.close`) closes the position if `lr:slope` turns negative (`< 0`).
   - Returns to `hunt` on `protect:closed` or `trendExit:filled`, resetting `pullbackArmed`.

## Market, Real Dataset, and Assumptions

- **Base engine commit:** `0cc833dadc17d5e616a2109f1c7f184541184ab8` (BYTEX Engine 1.0.1 / V2 SDK)
- **Market:** `bx-market:v2/OKX/ETH-USDT` (`bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider`)
- **Dataset:** `2,190` real confirmed 4-hour candles from OKX public REST API (`/api/v5/market/history-candles`, no API key required) covering **`2025-07-01T04:00:00Z` – `2026-07-01T00:00:00Z`** (`fetch_okx_eth_4h.py`, CSV SHA-256: `7b23eba5a1be0247306786df56a13f0e75d796da688489567d44b503d057bb3d`).
- **Starting balance & fees:** `100,000 USDT` (`Cash` account on `OKX`) with live-fetched OKX spot instrument rules and fee schedule.
- **Honest stress-test note:** Over this 1-year real window, spot `ETH-USDT` fell **−36.75%** (`2,485.30 → 1,572.04 USDT`). Without parameter overfitting, this long-only spot trend-pullback strategy limited losses to **−1.67%** (`3.97%` max drawdown, `+35.08%` vs buy-and-hold), kept worst single-trade loss to `−578.64 USDT` (`−0.58%` of capital), and maintained a `1.93:1` average win/loss payoff ratio across `13` closed trades.

## Reproduce the Run

Run all commands from the repository root (`.NET 10 SDK` and Python 3 required; no API keys needed):

```sh
# 1. Fetch 1 year of real OKX ETH-USDT 4H candles (prints SHA-256)
python3 examples/community/fatemehnikan-eth-linreg-keltner-pullback/fetch_okx_eth_4h.py ./okx_ethusdt_4h_1y.csv

# 2. Populate the Parquet catalog with live OKX spot instruments and ETH-USDT 4H bars
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog-okx-eth --venue OKX --instrument-type Spot --quote USDT

dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog-okx-eth --file ./okx_ethusdt_4h_1y.csv --kind bars \
  --instrument bx-market:v2/OKX/ETH-USDT \
  --candle-series bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider \
  --timestamp-format iso

# 3. Validate the V2 strategy document against the catalog
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/fatemehnikan-eth-linreg-keltner-pullback/strategy.json \
  --catalog ./catalog-okx-eth

# 4. Run the deterministic backtest
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/fatemehnikan-eth-linreg-keltner-pullback/backtest.json \
  --output ./reports

# 5. Verify bit-for-bit determinism against submitted result.json
diff -u \
  <(jq 'del(.runStarted,.runFinished,.elapsedSeconds)' examples/community/fatemehnikan-eth-linreg-keltner-pullback/result.json) \
  <(jq 'del(.runStarted,.runFinished,.elapsedSeconds)' reports/fatemehnikan-eth-linreg-keltner-pullback/result.json)
```

## Verification Figures (`result.json`)

| Metric | Value | Units / Notes |
| --- | --- | --- |
| Document validation | `valid (0 warnings)` | Checked against `./catalog-okx-eth` |
| Bars processed (`iterations`) | `2,190` | Real OKX 4H bars (`2025-07-01` – `2026-07-01`) |
| Underlying ETH-USDT buy & hold | `-36.75%` | `2,485.30 → 1,572.04 USDT` |
| Faulted strategies | `0` | — |
| Total orders / fills | `42` orders / `26` fills | `13` closed positions, `0` open |
| Win rate / payoff ratio | `23.08%` (`3` W / `10` L) / `1.93:1` | Avg winner `+765.45` vs avg loser `-396.85 USDT` |
| Starting balance | `100,000.00` | `USDT` |
| Ending balance | `98,327.84292566` | `USDT` (`0 ETH`) |
| Realized / Total PnL | `-1,672.15707434` (`-1.67%`) | `USDT` (net of `370.20877623 USDT` fees) |
| Max drawdown | `3,972.23847396` (`3.97%`) | `USDT` (vs `-36.75%` underlying decline) |
| Largest winner / largest loser | `+1,219.51` / `-578.64` | `USDT` (worst trade `-0.58%` of capital) |
