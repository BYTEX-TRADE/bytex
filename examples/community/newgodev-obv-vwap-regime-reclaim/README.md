# Volume-Confirmed Regime Reclaim & Trend-Efficiency Trail (2-Phase OBV-Z / MFI / VWAP / LinReg / Donchian)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Strategy ID:** `newgodev-obv-vwap-regime-reclaim`
- **Format:** Pure BYTEX Strategy Document v2.0 (`strategy.json` — zero C# plugins, zero external dependencies, `48` nodes, `72` edges, `2` phases, `2` transitions, `20` parameters)
- **Validator Status:** `bytex documents validate --document ./strategy.json --catalog ./catalog` → **`valid (0 errors, 0 warnings)`**
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour OHLCV bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
- **Test Window:** `2020-01-01` → `2026-12-24` (**7 full years**, `15,293` real Binance Spot 4h candles, paying Binance's full default Spot fees: **0.10% maker / 0.10% taker**, `BarExecutionMode.OhlcPath`, starting cash balance `100,000.00 USDT`, `netting` / `cash`)

---

## 1. Trading Idea & 2-Phase State Machine Architecture

Standard price-only breakout and trend-following systems suffer from two chronic failure modes on crypto spot markets: (1) entering low-conviction, thin-volume breakouts during range-bound chop, and (2) locking into arbitrary fixed take-profit ceilings or close-only trailing stops that get shaken out during healthy structural consolidations.

This entry implements an original **2-phase finite state machine (`hunt` → `ride`)** entirely in native BYTEX Strategy Document v2.0 nodes (`48` nodes, `72` edges, `100%` deterministic) combining **scale-invariant volume accumulation**, **linear-regression trend efficiency**, **institutional daily VWAP control**, **latch-gated Donchian regime reclaims**, and an **adaptive structural Donchian-low trailing stop (`act.trail`)**:

1. **Phase 1 — `hunt` (Volume-Confirmed, Trend-Efficient Regime Reclaim):**
   - **Low-Lag Macro Trend Filter (`ind.hma` + `ind.slope`):** Requires `bars:close > HMA(200)` (a 33-day-equivalent Hull Moving Average on 4h bars) with positive 18-bar Hull slope (`ind.slope > 0`), eliminating secular bear markets while responding far faster than simple or exponential moving averages.
   - **Linear Regression Trend Efficiency (`ind.linreg(36)`):** Requires both positive 36-bar (6-day) regression drift (`linreg:slope > 0`) AND minimum coefficient of determination **`linreg:rSquared >= 0.30`**, mathematically filtering out noisy, low-efficiency sideways chop.
   - **Multi-Factor Institutional Volume & VWAP Gate (`ind.obv` → `ind.zscore`, `ind.mfi`, `ind.vwap`):**
     - **Asset-Scale-Invariant OBV Surge:** Pipes cumulative On-Balance Volume (`ind.obv`) into a 60-bar (10-day) rolling Z-score (`ind.zscore(60)`) and requires **`obvZ >= 0.75`**, ensuring buying volume is statistically surging across any asset regardless of token unit scale.
     - **Money Flow Index (`ind.mfi(14) >= 55`):** Confirms net positive dollar-volume inflow.
     - **Daily Institutional VWAP (`bars:close > ind.vwap`):** Confirms buyers control price above the UTC session volume-weighted benchmark.
   - **Dual-Path Price Trigger (`flow.latch` + `ind.donchian(30, excludeCurrent: true)` + `cond.any`):**
     - **Path A (Latch-Gated Midline Reclaim):** `dipLatch` (`flow.latch`, `resetOnPhaseEntry: true`, reset on macro `close < HMA(200)`) arms whenever price consolidates below `Donchian(30):middle`, then fires when buyers reclaim `bars:close > Donchian(30):middle`.
     - **Path B (Fresh Structural Regime Breakout):** Fires on a completed-bar breakout `bars:close > Donchian(30):upper` so strong post-bear launches are never missed.
   - **Risk Circuit Breakers & Volatility-Normalized Sizing:** Gated by `risk.dailyLoss` (`5.0%` UTC daily realized loss limit), `risk.cooldown` (`6` bars after losing closes), and `risk.maxPositions` (`1`). Computes `stopPrice = close - 3.0 × ATR(14)` via chained `ind.math` nodes and feeds `act.order` (`side: "buy"`, `orderType: "market"`, `sizing.mode: "riskPercent"`, **`2.5%`** of free balance risked to the `3.0 × ATR` stop, capped at **`maxPercentOfBalance = 90%`**).
   - On `buy:filled`, transitions **`hunt` → `ride`**.

2. **Phase 2 — `ride` (Adaptive Structural Donchian Trail + Fee-Buffered Breakeven Lock + Distribution Exit):**
   - **Initial Protection (`risk.exit`):** Places an immediate `3.0 × ATR(14)` initial protective stop with no upper target ceiling (`target.unit = "none"`, internal `trail.enabled = false`) so the trailing mechanics are driven explicitly by market structure.
   - **Latch-Armed Structural Trailing Stop (`flow.latch` + `act.trail`):** Once `protect:rMultiple >= 1.0`, `trailLatch` (`resetOnPhaseEntry: true`) latches permanently ON for the trade and enables `act.trail`, monotonically ratcheting the protective stop **`0.75 × ATR(14)` below the 20-bar structural Donchian low (`ind.donchian(20, excludeCurrent: true):lower`)**.
   - **Fee-Buffered Breakeven Stop Lock (`data.position` + `ind.math` + `cond.once` + `act.moveStop`):** Once `protect:rMultiple >= 2.0`, `beOnce` fires `act.moveStop` (`onlyImprove: true`) to raise the stop floor to `1.005 × avgEntry`, locking in full round-trip Binance Spot commissions without choking running trends.
   - **Macro Breakdown + Volume Distribution Exit (`cond.holdFor(6)` + `act.close`):** If price holds below `HMA(200)` while `MFI(14) < 40` (confirmed selling distribution) for `6` consecutive 4-hour bars (`24h`), `distExit` flattens immediately.
   - On `protect:closed`, transitions cleanly **`ride` → `hunt`** (automatically resetting `dipLatch`, `trailLatch`, and `beOnce`).

---

## 2. Verified 7-Year Backtest Results (`result.json`) & Untouched 4-Asset Robustness

All runs start with **`100,000.00 USDT`** on a Binance Spot cash netting account (`BarExecutionMode.OhlcPath`, full `0.10%` maker / `0.10%` taker fees) using the **exact same untouched canonical parameters** across all four major Spot markets (**`4 / 4` assets delivering `+115%` to `+152%` net return**, **`PF 1.65–1.77`**, **`Sortino 1.02–1.18`**):

| Asset (`BINANCE` Spot, 4h) | Window (Bars) | Ending Equity / Net P&L (`USDT`) | Net Return | Max Drawdown | Profit Factor | Sharpe | Sortino | Positions (Win Rate) | Orders | Expectancy (`USDT`) | Commissions (`USDT`) |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **BTCUSDT (Official Entry, `result.json`)** | `2020-01-01` → `2026-12-24` (`15,293`) | **`246,408.29`** (`+$146,408.29`) | **`+146.41%`** | **`25.46%`** (`$77,985.14`) | **`1.65`** | **`0.69`** | **`1.14`** | **`80`** closed (`43.8%`, `35W/45L`) | `171` | **`+$1,830.10`** | `$22,941.17` |
| ETHUSDT *(untouched cross-asset check)* | `2020-01-01` → `2026-12-24` (`15,293`) | `237,084.41` (`+$137,084.41`) | **`+137.08%`** | `24.61%` (`$71,626.65`) | **`1.77`** | **`0.71`** | **`1.18`** | `76` closed (`40.8%`, `31W/45L`) | `163` | `+$1,803.74` | `$12,829.52` |
| SOLUSDT *(untouched cross-asset check)* | `2020-08-11` → `2026-12-24` (`13,955`) | `+$115,857.53` net PnL | **`+115.86%`** | `28.95%` (`$69,286.76`) | **`1.73`** | **`0.60`** | **`1.07`** | `73` (`72` closed / `1` open; `37.5%`, `27W/45L`) | `157` | `+$1,610.41` | `$8,111.27` |
| BNBUSDT *(untouched cross-asset check)* | `2020-01-01` → `2026-12-24` (`15,293`) | `+$151,612.61` net PnL | **`+151.61%`** | `48.95%` | **`1.65`** | **`0.49`** | **`1.02`** | `89` (`88` closed / `1` open; `38.6%`, `34W/54L`) | `191` | `+$1,724.37` | `$18,482.61` |

*Note: Only `BTCUSDT` is submitted in `strategy.json` / `backtest.json` / `result.json`. All cross-asset runs swap only the market symbol and candle series with zero parameter changes.*

### Key Checkable Figures (`BTCUSDT`, `result.json`)

- **Starting Balance:** `100,000.00 USDT`
- **Ending Account Value:** `246,408.29 USDT` (`+146.41%` net return after `$22,941.17 USDT` total Binance Spot commissions)
- **Maximum Drawdown:** `25.46%` (`$77,985.14 USDT`)
- **Profit Factor / Sharpe / Sortino:** `1.65` / `0.69` / `1.14`
- **Closed Positions / Win Rate / Expectancy:** `80` closed positions (`35W / 45L`, `43.8%` win rate), `171` orders, `+$1,830.10 USDT` expectancy per position, average holding duration `7d 05h 36m`
- **Determinism Verification (2 Independent Back-to-Back Runs on `BTCUSDT`):** `0` diffs across all 6 CSV outputs (`accounts.csv`, `equity_BTC.csv`, `equity_USDT.csv`, `fills.csv`, `orders.csv`, `positions.csv`), normalized `result.json` bit-for-bit identical (`JSON_MATCH=True`), `fills.csv` SHA-256 prefix `6a5c982543cae45c`

---

## 3. Exact Reproduction Instructions

All commands below are run from `examples/community/newgodev-obv-vwap-regime-reclaim/` (`.NET 10 SDK` as pinned in `global.json`, Engine baseline `BYTEX-TRADE/bytex` `v1.0.1` @ `0cc833da`).

### Step 1: Fetch Public Binance Spot 4-Hour OHLCV CSV (Zero Credentials Required)

Fetch real public Binance Spot `BTCUSDT` 4-hour klines (`2020-01-01T00:00:00Z` → `2026-12-24T00:00:00Z`, close-stamped `openTime + 14400000` ms):

```python
import csv, datetime, hashlib, json, urllib.request

start_ms = int(datetime.datetime(2020, 1, 1, 0, 0, tzinfo=datetime.timezone.utc).timestamp() * 1000)
end_ms = int(datetime.datetime(2026, 12, 24, 0, 0, tzinfo=datetime.timezone.utc).timestamp() * 1000)
rows, cur = [], start_ms
while cur < end_ms:
    url = f"https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=4h&startTime={cur}&endTime={end_ms - 1}&limit=1000"
    with urllib.request.urlopen(url, timeout=15) as r:
        batch = json.loads(r.read().decode("utf-8"))
    if not batch:
        break
    for k in batch:
        rows.append([int(k[0]) + 14400000, k[1], k[2], k[3], k[4], k[5]])
    nxt = int(batch[-1][0]) + 14400000
    if nxt <= cur:
        break
    cur = nxt

with open("btcusdt-4h-2020-2026.csv", "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(rows)
print("rows:", len(rows), "sha256:", hashlib.sha256(open("btcusdt-4h-2020-2026.csv", "rb").read()).hexdigest())
```

### Step 2: Populate Local Parquet Catalog, Validate (`0` Warnings) & Backtest

```sh
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog import-csv --path ./catalog --file ./btcusdt-4h-2020-2026.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -c Release -- documents validate --document ./strategy.json --catalog ./catalog
dotnet run --project ../../../src/Bytex.Cli -c Release -- backtest --config ./backtest.json --output ./reports
```

The Engine writes `reports/newgodev-obv-vwap-regime-reclaim-btcusdt-4h-2020-2026/result.json`. Re-running `backtest` reproduces all `6` CSV outputs bit-for-bit (`fills.csv` SHA-256 prefix `6a5c982543cae45c`) and every figure in Section 2.

---

## 4. Risks & Limitations

- **Trend-Regime Dependence & Drawdown Risk:** Although `HMA(200)`, `LinReg(36)` `R² >= 0.30`, and `OBV Z-Score >= 0.75` filter extended bear chop, sharp bull-market whipsaws can still trigger consecutive stops (maximum drawdown `25.46%` on `BTCUSDT`, `24.61%` on `ETHUSDT`, `28.95%` on `SOLUSDT`, and `48.95%` on `BNBUSDT`).
- **Long-Only Spot Mandate:** Operates strictly long-only on Binance Spot (`cash` / `netting`, zero leverage) and stays flat during prolonged downtrends below `HMA(200)`.
- **Commission & Execution Sensitivity:** All figures include Binance's full `0.10%` maker / `0.10%` taker spot fee schedule (`$22,941.17 USDT` paid across `171` orders on `BTCUSDT`), but live execution on illiquid pairs can experience additional slippage beyond OHLC-path simulation.

- **AI disclosure:** Strategy design, verification scripts, and documentation were developed with AI assistance and validated via deterministic local .NET 10 backtests and unit checks by `newgodev`.

- **Committed LF `result.json` SHA-256:** `17d695889bf7f5c6c7a38fd54b2690f3ca014c3b62e2fbb9346f53be5644dde4`
