# Dual-Horizon Parabolic SAR & Directional Movement Swing-High Breakout (2-Phase Pure Document v2.0)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Strategy ID:** `newgodev-di-psar-swing-trend`
- **Format:** Pure BYTEX Strategy Document v2.0 (`strategy.json` — zero C# plugins, zero external dependencies, `48` nodes, `68` edges, `2` phases, `2` transitions, `22` parameters)
- **Validator Status:** `bytex documents validate --document ./strategy.json --catalog ./catalog` → **`valid (0 errors, 0 warnings)`**
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour OHLCV bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
- **Test Window:** `2020-01-01` → `2026-12-24` (**7 full years**, `15,293` real Binance Spot 4h candles, paying Binance's full default Spot fees: **0.10% maker / 0.10% taker**, `BarExecutionMode.OhlcPath`, starting cash balance `100,000.00 USDT`, `netting` / `cash`)
- **AI disclosure:** Strategy document architecture authoring, static graph verification, and documentation were assisted by an AI coding assistant under human direction; all validation outputs, 7-year backtests, cross-asset runs, and determinism checks were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`) on real Binance Spot OHLCV history.

---

## 1. Trading Idea & 2-Phase State Machine Architecture

Fixed-lookback channel breakouts often trigger on late-stage vertical blow-offs or flat range-bound noise, while non-accelerating trailing stops can give back substantial open profit during rapid crypto momentum reversals.

This entry implements an original **2-phase finite state machine (`scan` → `ride`)** entirely in native BYTEX Strategy Document v2.0 nodes (`48` nodes, `68` edges, `100%` deterministic) combining **Dual-Horizon Parabolic SAR (`ind.psar`)**, **Wilder Directional Movement polarity spread (`+DI − −DI` via `ind.distance` + expanding `ADX` slope)**, a **macro SMA overextension band**, **Dow-Theory confirmed pivot swing-high breakouts (`level.swing`)**, and an **accelerating Macro Parabolic SAR structural trail (`act.trail`)**:

1. **Phase 1 — `scan` (Dual-PSAR Regime + Expanding Directional Dominance + Swing-High Breakout):**
   - **Dual-Horizon Macro Regime & Overextension Band (`ind.psar`, `ind.sma(180)`, `ind.slope(18)`, `ind.distance`):**
     - Requires macro Parabolic SAR (`ind.psar(0.005, 0.08)`) strictly bullish (`direction > 0`), keeping capital out of prolonged downtrends.
     - Computes percent distance from the 30-day-equivalent `SMA(180)` (`ind.distance(bars:close, smaMacro:value, unit: "percent")`) and requires **`0% < dist <= 25%`** with rising 18-bar `SMA(180)` slope (`ind.slope > 0`), filtering both bear markets and vertically overextended blow-off tops.
   - **Wilder Directional Dominance & Trend Expansion (`ind.adx(14)`, `ind.distance`, `ind.slope(3)`):**
     - Requires `ADX(14) >= 20` AND positive 3-bar ADX slope (`adxSlope > 0` — trend strength actively expanding).
     - Computes signed directional polarity spread (`ind.distance(adx:plusDi, adx:minusDi, unit: "absolute")`) and requires **`+DI − −DI >= 8`**, confirming decisive buyer control.
   - **Dow-Theory Structural Breakout (`level.swing(5)` + `ind.psar(0.02, 0.20)` + `cond.holdFor(2)`):**
     - Requires `bars:close > level.swing(5):high` (breakout above the last confirmed 5-bar-each-side structural pivot high) with tactical `PSAR(0.02, 0.20)` bullish (`direction > 0`), persisted across `2` consecutive 4-hour closes (`8` hours) via `cond.holdFor(2)`.
   - **Risk Circuit Breakers & Volatility-Normalized Sizing:** Gated by `risk.dailyLoss (5.0%)`, `risk.cooldown (6 bars)`, and `risk.maxPositions (1)`. Computes `stopPrice = close - 3.0 × ATR(14)` via chained `ind.math` nodes and submits a market buy (`sizing.mode: "riskPercent"`, **`2.5%`** of free balance risked to the `3.0 × ATR` initial stop, capped at **`maxPercentOfBalance = 90%`**).
   - On `buy:filled`, transitions **`scan` → `ride`**.

2. **Phase 2 — `ride` (Accelerating Macro PSAR Trail + Fee-Buffered Breakeven Lock + Dual-PSAR/−DI Exit):**
   - **Initial Protection (`risk.exit`):** Places an immediate `3.0 × ATR(14)` protective stop with no upper target cap (`target.unit = "none"`, internal `trail.enabled = false`) so trailing is governed directly by the accelerating Macro Parabolic SAR.
   - **Latch-Armed Accelerating Parabolic Trail (`flow.latch` + `act.trail`):** Once `protect:rMultiple >= 1.0`, `trailLatch` latches ON and enables `act.trail` (explicitly gated by `psarSlow:direction > 0` so the stop reference always remains cleanly beneath price), monotonically trailing **`1.0 × ATR(14)` below `psarSlow(0.005, 0.08):value`**.
   - **Fee-Buffered Breakeven Stop Lock (`data.position` + `ind.math` + `cond.once` + `act.moveStop`):** Once `protect:rMultiple >= 2.0`, `beOnce` triggers `act.moveStop (onlyImprove: true)` to move the stop floor to `1.005 × avgEntry`, covering round-trip Binance Spot commissions.
   - **Dual-PSAR + Bearish Directional Dominance Exit (`cond.holdFor(3)` + `act.close`):** If `psarSlow:direction < 0` AND `diSpread < 0` (`−DI > +DI`) persist for `3` consecutive 4-hour bars (`12` hours), `reversalExit` flattens immediately.
   - On `protect:closed`, transitions cleanly **`ride` → `scan`** (resetting `signalConfirmed`, `trailLatch`, `beOnce`, and `reversalHeld`).

---

## 2. Verified 7-Year Backtest Results (`result.json`) & Untouched 4-Asset Robustness

All runs start with **`100,000.00 USDT`** on a Binance Spot cash netting account (`BarExecutionMode.OhlcPath`, full `0.10%` maker / `0.10%` taker fees) using the **exact same untouched canonical parameters** across all four major Spot markets (**`4 / 4` profitable with `0` open positions at end**):

| Asset (`BINANCE` Spot, 4h) | Ending Equity (`USDT`) | Net Return | Max Drawdown | Profit Factor | Sharpe | Sortino | Positions (`Win Rate`) | Orders | Expectancy (`USDT`) | Commissions (`USDT`) | Avg Duration |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **BTCUSDT (Official Entry, `result.json`)** | **`133,156.73`** | **`+33.16%`** | **`22.31%`** (`$33,782.87`) | **`1.20`** | `0.29` | `0.47` | **`97/97`** closed (`35.1%`, `34W/63L`) | `234` | `+$341.82` | `$15,562.37` | `5d 11h 55m` |
| ETHUSDT *(untouched cross-asset check)* | **`324,863.00`** | **`+224.86%`** | `27.29%` (`$117,432.64`) | **`1.85`** | **`0.95`** | **`1.76`** | `84/84` closed (`40.5%`, `34W/50L`) | `196` | **`+$2,676.94`** | `$20,268.24` | `6d 00h 06m` |
| SOLUSDT *(untouched cross-asset check)* | **`234,466.14`** | **`+134.47%`** | **`19.15%`** (`$43,741.82`) | **`2.47`** | **`0.75`** | **`1.60`** | `46/46` closed (`41.3%`, `19W/27L`) | `113` | **`+$2,923.18`** | `$6,458.53` | `6d 01h 55m` |
| BNBUSDT *(untouched cross-asset check)* | `161,349.31` | **`+61.35%`** | `27.77%` (`$35,066.57`) | **`1.51`** | `0.44` | `0.79` | `74/74` closed (`37.8%`, `28W/46L`) | `166` | `+$829.04` | `$10,556.10` | `4d 23h 28m` |

*Honest cross-asset note: Only `BTCUSDT` is submitted in `strategy.json` / `backtest.json` / `result.json` (`15,293` bars, `2020-01-01` → `2026-12-24`). Higher-beta trending markets (`ETHUSDT` `+224.86%` / Sharpe `0.95`, `SOLUSDT` `+134.47%` / PF `2.47`) captured the strongest parabolic expansion runs, while `BTCUSDT` stayed solidly positive (`+33.16%`, `PF 1.20` over `97` closed trades after `$15,562.37` fees) without any asset-specific parameter tuning.*

### Key Checkable Figures (`BTCUSDT`, `result.json`)

- **Run ID:** `newgodev-di-psar-swing-trend-btcusdt-4h-2020-2026`
- **Starting Balance:** `100,000.00 USDT`
- **Ending Account Value:** `133,156.73 USDT` (`+33.16%` net return after `$15,562.37 USDT` total Binance Spot commissions; `0` faults, `0` open positions, `2.458s` runtime)
- **Maximum Drawdown:** `22.31%` (`$33,782.87 USDT`)
- **Profit Factor / Sharpe / Sortino:** `1.20` / `0.29` / `0.47`
- **Closed Positions / Win Rate / Expectancy:** `97/97` closed (`35.1%` win rate, `34W / 63L`), `234` orders, `+$341.82 USDT` expectancy per position, average duration `5d 11h 55m`
- **Committed `result.json` LF SHA-256:** `e8a9fcd340169dd8a32ffb835f304294ea60b66cc273fabd1a9ce030c3913d46`
- **Determinism Verification (2 Independent Back-to-Back Runs on `BTCUSDT`):** `0` diffs across all `6` CSV outputs (`accounts.csv`, `equity_BTC.csv`, `equity_USDT.csv`, `fills.csv`, `orders.csv`, `positions.csv`), normalized `result.json` bit-for-bit identical (`JSON_MATCH=True`), `fills.csv` SHA-256 prefix `fad90178848f4e43`

---

## 3. Exact Reproduction Instructions

All commands below are run from `examples/community/newgodev-di-psar-swing-trend/` (`.NET 10 SDK` as pinned in `global.json`, Engine baseline `BYTEX-TRADE/bytex` `v1.0.1` @ `0cc833da`).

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

The Engine writes `reports/newgodev-di-psar-swing-trend-btcusdt-4h-2020-2026/result.json`. Re-running `backtest` reproduces all `6` CSV outputs bit-for-bit (`fills.csv` SHA-256 prefix `fad90178848f4e43`) and every figure in Section 2.

---

## 4. Risks & Limitations

- **Trend-Breakout Turnover & Fee Drag on Lower-Beta Regimes:** Faster 5-to-6-day swing-high breakouts generate higher trade frequency (`97` trades / `$15,562.37` commissions on `BTCUSDT`), producing more modest net Sharpe (`0.29`, `PF 1.20`) on mature lower-volatility ranges than on higher-beta trending assets (`ETHUSDT` Sharpe `0.95`, `SOLUSDT` PF `2.47`).
- **Low Win Rate / Right-Tail Dependence:** Breakout win rates sit in the `35%–41%` range across all four majors; net profitability relies on multi-week parabolic runners (`psarSlow - 1.0 × ATR` trail) outpacing stopped false breakouts.
- **Long-Only Spot Mandate & Slippage:** Operates strictly long-only on Binance Spot (`cash` / `netting`, zero leverage) and stays flat when `psarSlow < 0` or `close <= SMA(180)`; live execution on thin order books can incur additional slippage beyond OHLC-path simulation.
