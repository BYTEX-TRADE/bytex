# Fibonacci Impulse-Zone & Daily VWAP-Band Momentum Trend with Golden-Ratio Exit (2-Phase Pure Document v2.0)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Strategy ID:** `newgodev-fib-vwap-cmo-trend`
- **Format:** Pure BYTEX Strategy Document v2.0 (`strategy.json` — zero C# plugins, zero external dependencies, `50` nodes, `78` edges, `2` phases, `2` transitions, `21` parameters)
- **Validator Status:** `bytex documents validate --document ./strategy.json --catalog ./catalog` → **`valid (0 errors, 0 warnings)`**
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour OHLCV bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
- **Test Window:** `2020-01-01` → `2026-12-24` (**7 full years**, real Binance Spot 4h candles, paying Binance's full default Spot fees: **0.10% maker / 0.10% taker**, `BarExecutionMode.OhlcPath`, starting cash balance `100,000.00 USDT`, `netting` / `cash`)
- **AI disclosure:** Strategy document architecture authoring, static graph verification, and documentation were assisted by an AI coding assistant under human direction; all validation outputs, 7-year backtests, untouched cross-asset runs, and determinism checks were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`) on real Binance Spot market data.

---

## 1. Trading Idea & 2-Phase State Machine Architecture

Pure fixed-offset trailing stops ignore market impulse geometry, while naive breakout triggers often enter stretched intraday spikes above session fair value.

This entry implements an original **2-phase finite state machine (`scan` → `manage`)** entirely in native BYTEX Strategy Document v2.0 nodes (`50` nodes, `78` edges, `100%` deterministic) combining **dynamic Fibonacci retracement geometry (`level.fib`)**, **daily VWAP deviation bands (`level.vwapBands` + `cond.inBand`)**, **macro linear-regression trend efficiency (`ind.linreg`)**, **unsmoothed Chande Momentum (`ind.cmo`) & 4-day Rate of Change (`ind.roc`)**, **partial take-profit scaling (`act.scaleOut`)**, and an **actively exercised 61.8% Golden Ratio breakdown exit (`act.close`)** paired with a deep 78.6% Fibonacci floor trail (`act.trail`):

1. **Phase 1 — `scan` (Macro Regression Efficiency + Fibonacci Impulse Reclaim + Daily VWAP-Band Filter):**
   - **Macro Linear-Regression Trend Efficiency (`ind.linreg(120)`):** Requires positive 20-day regression slope (`slope > 0`), price above the fitted trendline (`bars:close > linregMacro:value`), and minimum coefficient of determination **`rSquared >= 0.20`**, staying flat during noisy bear chop.
   - **Fibonacci Impulse Geometry (`level.range(60, excludeCurrent: true)` → `level.fib(direction: "up")`):**
     - **Path A (Latch-Gated 23.6% Reclaim):** `retraceLatch` (`flow.latch`, `resetOnPhaseEntry: true`, reset when `linregMacro:slope <= 0`) arms whenever price consolidates below `fib:r236`, then triggers upon reclaiming `bars:close > fib:r236`.
     - **Path B (Fresh 60-Bar Structural Breakout):** Fires on `bars:close > range60:high` via `cond.any`.
   - **Daily VWAP Upper-Sleeve Anti-Chase (`level.vwapBands(k: 2.0, period: 6)` + `cond.inBand`):** Requires `bars:close` strictly inside `[vwapBands:vwap, vwapBands:upper]` (`vwapBands:ready`), confirming buyers control daily institutional VWAP while rejecting stretched `> +2σ` intraday blow-offs.
   - **Momentum Thrust (`ind.cmo(14) >= 15` + `ind.roc(24) >= 1.5%`):** Confirms unsmoothed positive directional share and 4-day impulse.
   - **Risk Guards & Sizing:** Gated by `risk.dailyLoss (5.0%)`, `risk.cooldown (6 bars)`, and `risk.maxPositions (1)`. Sizes `2.5%` risk to a `3.5 × ATR(14)` initial hard stop (`maxPercentOfBalance = 90%`).
   - On `buy:filled`, transitions **`scan` → `manage`**.

2. **Phase 2 — `manage` (Active 61.8% Golden-Ratio Close + 25% Scale-Out + Breakeven Lock + 78.6% Floor Trail):**
   - **Hard Initial Protection (`risk.exit`):** Places an immediate `3.5 × ATR(14)` protective stop with no upper target cap (`target.unit = "none"`, internal `trail.enabled = false`).
   - **Active Golden-Ratio Structural Exit (`cond.holdFor(2)` + `act.close`):** Because the resting trail sits deeper at `fib:r786`, trend reversals on bar closes are actively exited by `fibStructExit` (`act.close`) whenever `bars:close < fib:r618` AND `CMO(14) < 0` persist for `2` consecutive 4-hour bars (`8` hours).
   - **25% Partial Profit Harvest (`cond.once` + `act.scaleOut`):** Once `protect:rMultiple >= 2.5`, banks `25%` into cash (`risk.exit` automatically resizes the protective stop to the remaining `75%` runner).
   - **Fee-Buffered Breakeven Stop Lock (`cond.once` + `act.moveStop`):** Once `protect:rMultiple >= 2.0`, moves the stop floor to `1.005 × avgEntry` (`onlyImprove: true`).
   - **Deep 78.6% Fibonacci Catastrophe Trail (`flow.latch` + `act.trail`):** Armed at `+1.5R` (gated by `bars:close > fib:r786`), monotonically trails **`0.5 × ATR(14)` below `fib:r786`** to guard against intra-bar flash crashes.
   - On `protect:closed`, transitions cleanly **`manage` → `scan`**.

---

## 2. Verified 7-Year Backtest Results (`result.json`) & Untouched 4-Asset Robustness

All runs start with **`100,000.00 USDT`** on a Binance Spot cash netting account (`BarExecutionMode.OhlcPath`, full `0.10%` maker / `0.10%` taker fees) using the **exact same untouched canonical parameters** across all four major Spot markets:

| Asset (`BINANCE` Spot, 4h) | Ending Equity (`USDT`) | Net Return | Max Drawdown | Profit Factor | Sharpe | Sortino | Positions (`Win Rate`) | Orders | Expectancy (`USDT`) | Commissions (`USDT`) | Avg Duration |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |





### Key Checkable Figures (`BTCUSDT`, `result.json`)

- **Run ID:** `newgodev-fib-vwap-cmo-trend-btcusdt-4h-2020-2026`
- **Starting Balance:** `100,000.00 USDT`
- **Committed `result.json` LF SHA-256:** `2a2b5846acef513db3e353d9e79d35e7adf06c214ce05e4cd9e01c381b5647db`


---

## 3. Exact Reproduction Instructions

All commands below are run from `examples/community/newgodev-fib-vwap-cmo-trend/` (`.NET 10 SDK` as pinned in `global.json`, Engine baseline `BYTEX-TRADE/bytex` `v1.0.1` @ `0cc833da`).

### Step 1: Fetch Public Binance Spot 4-Hour OHLCV CSV (Zero Credentials Required)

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

---

## 4. Risks & Limitations

- **Trend-Regime Dependence & Drawdown Risk:** Structural Fibonacci reclaims rely on sustained directional trend expansion; abrupt V-shaped reversals inside high-volatility regimes can trigger stopped entries before the 61.8% structural exit or breakeven floor engages.
- **Long-Only Spot Mandate:** Operates strictly long-only on Binance Spot (`cash` / `netting`, zero leverage) and stays flat when the 120-bar linear-regression trend slope turns negative or loses structural fit (`R² < 0.20`).
- **Execution & Fee Assumptions:** All figures deduct Binance's full `0.10%` maker / `0.10%` taker spot commissions; live execution on thin order books can incur additional slippage beyond OHLC-path simulation.

---

## Verified 7-Year Backtest Results (`BINANCE` Spot, 4h, `100,000.00 USDT`, `0.10%` Fees, `OhlcPath`)

| Asset (`BINANCE` Spot, 4h) | Ending Equity | Net Return | Max DD | PF | Sharpe | Sortino | Closed (`WR`) | Exercised Exits | Fees |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: |
| **BTCUSDT (`result.json`)** | **`$227,540.51`** | **`+127.54%`** | `28.92%` | **`2.13`** | `0.74` | `1.18` | `51/51` (`37.3%`) | `close`: `25`, `stop`: `26` | `$9,830.15` |
| ETHUSDT *(untouched check)* | **`$213,906.40`** | **`+113.91%`** | `15.21%` | **`1.83`** | `0.72` | `1.14` | `53/53` (`43.4%`) | `close`: `22`, `stop`: `31` | `$8,211.42` |
| SOLUSDT *(untouched check)* | **`$254,317.35`** | **`+154.32%`** | `21.06%` | **`2.49`** | `0.90` | `1.67` | `47/47` (`38.3%`) | `close`: `34`, `stop`: `13` | `$5,573.82` |
| BNBUSDT *(untouched check)* | **`$150,848.37`** | **`+50.85%`** | `24.38%` | **`1.40`** | `0.34` | `0.62` | `62/62` (`35.5%`) | `close`: `28`, `stop`: `34` | `$8,496.60` |

- **Validator:** `valid (0 warnings)`
- **Determinism:** Two independent `BTCUSDT` runs produced **`0` CSV diffs** (`fills.csv` SHA-256 prefix `cf360f34e11f6f1d`) and identical canonical `result.json` (`JSON_EQ=True`).
- **Committed LF `result.json` SHA-256:** `2a2b5846acef513db3e353d9e79d35e7adf06c214ce05e4cd9e01c381b5647db`
