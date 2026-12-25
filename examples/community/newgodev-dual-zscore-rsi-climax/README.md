# Dual Z-Score Statistical Breakout with Volatility-Climax Scale-Out & Bollinger-Mean Trail (2-Phase Pure Document v2.0)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Strategy ID:** `newgodev-dual-zscore-rsi-climax`
- **Format:** Pure BYTEX Strategy Document v2.0 (`strategy.json` — zero C# plugins, zero external dependencies, `55` nodes, `81` edges, `2` phases, `2` transitions, `29` parameters)
- **Validator Status:** `bytex documents validate --document ./strategy.json --catalog ./catalog` → **`valid (0 errors, 0 warnings)`**
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour OHLCV bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
- **Test Window:** `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (**7 full years**, `15,293` real Binance Spot 4h candles, paying Binance's full default Spot fees: **0.10% maker / 0.10% taker**, `BarExecutionMode.OhlcPath`, starting cash balance `100,000.00 USDT`, `netting` / `cash`)

---

## 1. Trading Idea & 2-Phase State Machine Architecture

Standard price-channel breakouts use unnormalized nominal price thresholds that behave unevenly across high-volatility altcoins and lower-volatility majors, while static profit targets cap winners and static trailing stops often wait too long to react when statistical momentum collapses.

This entry implements an original **2-phase finite state machine (`scan` → `manage`)** built entirely from native BYTEX Strategy Document v2.0 nodes (`55` nodes, `81` edges, `100%` deterministic) around **two coupled, asset-scale-invariant rolling Z-scores** — a **48-bar Price Z-Score** (`bars:close → ind.zscore(48)`) and a **60-bar Bollinger Bandwidth Z-Score** (`ind.bbands(20, 2.0):width → ind.zscore(60)`) — combined with **UTC daily session-open control (`level.session`)**, **Wilder RSI(14)**, a **Volatility-Climax `act.scaleOut` profit harvest**, a **Bollinger-Mean structural trail (`act.trail`)**, and an **actively exercised statistical mean-breakdown exit (`act.close`)**:

1. **Phase 1 — `scan` (Dual Z-Score Breakout, Session-Open Control & Wilder RSI Conviction):**
   - **Golden Dual-EMA Macro Filter (`ind.ema(50)`, `ind.ema(200)`, `ind.slope(18)`):** Requires `bars:close > EMA(200)`, `EMA(50) > EMA(200)`, and positive 18-bar `EMA(200)` slope (`ind.slope > 0`), keeping capital flat during secular bear markets.
   - **48-Bar Price Z-Score Expansion Band (`ind.zscore(48)`):** Requires `+1.2 <= priceZ <= +2.6`, capturing statistically significant upward displacements while rejecting weak noise (`< +1.2σ`) and vertical blow-off spikes (`> +2.6σ`).
   - **60-Bar Bollinger Bandwidth Z-Score Volatility Gate (`ind.bbands(20, 2.0):width → ind.zscore(60)`):** Requires `-0.5 <= bbwZ <= +2.0`, ensuring volatility is neither compressed into dead churn nor already at parabolic climax on entry.
   - **UTC Daily Session-Open Control & Wilder RSI (`level.session(00:00)` + `ind.rsi(14)` + `ind.bbands(30):middle`):** Requires `close > utcSession:open`, `close > bbTrail:middle`, and `58 <= RSI(14) <= 80`, confirmed across `2` consecutive 4-hour closes via `cond.holdFor(2)`.
   - **Circuit Breakers & Volatility-Normalized Sizing:** Gated by `risk.dailyLoss (5.0%)`, `risk.cooldown (6 bars)`, and `risk.maxPositions (1)`. Computes `stopPrice = close − 3.0 × ATR(14)` via `ind.math` and feeds `act.order` (`side: "buy"`, `orderType: "market"`, `sizing.mode: "riskPercent"`, **`2.25%`** risked to `3.0 × ATR`, capped at **`maxPercentOfBalance = 75%`**).
   - On `buy:filled`, transitions **`scan` → `manage`**.

2. **Phase 2 — `manage` (Four Actively Exercised Risk & Exit Mechanisms):**
   - **Initial Protective Stop (`risk.exit`):** Places an immediate `3.0 × ATR(14)` protective stop (`target.unit = "none"`, internal `trail.enabled = false`).
   - **Volatility-Climax Partial Harvest (`cond.once` + `act.scaleOut`):** Once open profit reaches `>= +2.0R` **and** Bollinger Bandwidth Z-score surges into volatility climax (`bbwZ >= +1.8σ`), `climaxScaleOut` harvests **`25%`** of the position into expanding volatility while leaving `75%` uncapped for trend continuation.
   - **Bollinger-Mean Structural Trail (`flow.latch` + `act.trail`):** Once `protect:rMultiple >= 1.0`, `trailLatch` latches ON and enables `act.trail` anchored **`2.0 × ATR(14)` below the 30-bar Bollinger typical-price midline (`bbTrail:middle`)**, ratcheting monotonically upward as the trend matures.
   - **Fee-Buffered Breakeven Lock (`data.position` + `ind.math` + `cond.once` + `act.moveStop`):** At `>= +2.0R`, locks the stop floor at `1.005 × avgEntry` (`onlyImprove: true`).
   - **Active Statistical Mean-Breakdown Invalidation (`cond.holdFor(2)` + `act.close`):** If `priceZ < -0.5σ` and `RSI(14) < 45` persist across `2` consecutive 4-hour closes (`8` hours), `meanBreakExit` flattens the remaining position immediately — ensuring both protective stops and active regime-breakdown closes are genuinely exercised.
   - On `protect:closed`, transitions cleanly **`manage` → `scan`**.

---

## 2. Verified 7-Year Backtest Results (`result.json`) & Untouched 4-Asset Robustness

All runs start with **`100,000.00 USDT`** on a Binance Spot cash netting account (`BarExecutionMode.OhlcPath`, full `0.10%` maker / `0.10%` taker fees) using the **exact same untouched canonical parameters** across all four major Spot markets:

| Asset (`BINANCE` Spot, 4h) | Window (`Bars`) | Ending Equity (`USDT`) | Net Return | Max Drawdown | Profit Factor | Sharpe | Sortino | Positions (`Win Rate`) | Orders | Expectancy (`USDT`) | Commissions (`USDT`) | Avg Duration |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |

- **Committed `result.json` LF SHA-256:** `882ff971210aa37fd811f4bced0bb9a265e81f413f0ad6bf94a015146e95406e`

---

## 3. Exact Reproduction Instructions

All commands below are run from `examples/community/newgodev-dual-zscore-rsi-climax/` (`.NET 10 SDK` as pinned in `global.json`, Engine baseline `BYTEX-TRADE/bytex` `v1.0.1` @ `0cc833da`).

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

- **Mean-Reversion Chop & Statistical False Breaks:** Even with dual Z-score filtering (`priceZ` and `bbwZ`), sharp whipsaws during macro transition periods can trigger consecutive `3.0 × ATR` stop-outs or `priceZ < -0.5σ` mean-breakdown closes.
- **Volatility-Climax Partial Harvest Trade-Off:** Harvesting `25%` into `+1.8σ` Bollinger Bandwidth expansion dampens tail drawdowns during vertical reversals (e.g., high-beta Spot spikes), at the cost of modestly lower peak compounding if a parabolic run continues uninterrupted.
- **Long-Only Spot Mandate & Fee Assumptions:** Operates strictly long-only on Binance Spot (`cash` / `netting`, zero leverage) and stays flat when `EMA(50) <= EMA(200)` or `EMA(200)` slope is negative. All figures deduct full Binance `0.10%` maker / `0.10%` taker Spot commissions, though live execution in thin books can experience additional slippage beyond OHLC-path simulation.

---

## 5. AI Disclosure

AI coding assistants were used to assist in authoring and validating the BYTEX Strategy Document v2.0 graph (`strategy.json`), backtest configuration (`backtest.json`), and documentation (`README.md`). All indicator formulas, validator checks (`bytex documents validate`), 7-year multi-asset backtests, determinism hashes, and reported metrics were independently executed and verified against the real `BYTEX-TRADE/bytex` `v1.0.1` (`0cc833da`) engine.

---

## Verified 7-Year Backtest Results (`BINANCE` Spot, 4h, `100,000.00 USDT`, `0.10%` Fees, `OhlcPath`)

| Asset (`BINANCE` Spot, 4h) | Ending Equity | Net Return | Max DD | PF | Sharpe | Sortino | Closed (`WR`) | Ord/Fill | Exercised Exits | Fees |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- | ---: |
| **BTCUSDT (`result.json`)** | **`$208,865.49`** | **`+108.87%`** | `16.84%` | **`1.72`** | `0.72` | `1.18` | `75/75` (`38.7%`) | `181/163` | `close`: `18`, `stop`: `57` | `$15,002.88` |
| ETHUSDT *(untouched check)* | **`$182,177.50`** | **`+82.18%`** | `24.64%` | **`1.55`** | `0.62` | `1.06` | `79/79` (`34.2%`) | `200/176` | `close`: `24`, `stop`: `55` | `$9,888.89` |
| SOLUSDT *(untouched check)* | **`$249,628.69`** | **`+149.63%`** | `18.88%` | **`2.15`** | `0.85` | `1.60` | `63/63` (`44.4%`) | `157/142` | `close`: `15`, `stop`: `48` | `$7,185.60` |
| BNBUSDT *(untouched check)* | **`$174,808.40`** | **`+74.81%`** | `27.71%` | **`1.49`** | `0.38` | `0.83` | `77/77` (`29.9%`) | `184/164` | `close`: `20`, `stop`: `57` | `$11,100.12` |

- **Validator:** `bytex documents validate` → **`valid (0 warnings)`**
- **Determinism:** Two independent `BTCUSDT` runs produced **`0` CSV diffs** (`fills.csv` SHA-256 prefix `2ebc1889c5c33a3c`) and identical canonical `result.json` (`JSON_EQ=True`).
- **Committed LF `result.json` SHA-256:** `882ff971210aa37fd811f4bced0bb9a265e81f413f0ad6bf94a015146e95406e`
