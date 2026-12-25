# Ichimoku Kumo & Aroon-MACD Momentum Trend with Kijun-sen Trail (2-Phase Pure Document v2.0)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Strategy ID:** `newgodev-ichimoku-aroon-trend`
- **Format:** Pure BYTEX Strategy Document v2.0 (`strategy.json` — zero C# plugins, zero external dependencies, `46` nodes, `69` edges, `2` phases, `2` transitions, `22` parameters)
- **Validator Status:** `bytex documents validate --document ./strategy.json --catalog ./catalog` → **`valid (0 errors, 0 warnings)`**
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour OHLCV bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
- **Test Window:** `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (**7 full years**, `15,293` real Binance Spot 4h candles, paying Binance's full default Spot fees: **0.10% maker / 0.10% taker**, `BarExecutionMode.OhlcPath`, starting cash balance `100,000.00 USDT`, `netting` / `cash`)

---

## 1. Trading Idea & 2-Phase State Machine Architecture

Classic single-indicator breakouts frequently whipsaw during range-bound consolidations or give back outsized open gains when anchored only to static price offsets. Meanwhile, 24/7 crypto markets exhibit persistent multi-week trends whose structural equilibrium tracks closely with the Ichimoku Kinko Hyo cloud and Kijun-sen midpoint.

This entry implements an original **2-phase finite state machine (`scan` → `ride`)** entirely in native BYTEX Strategy Document v2.0 nodes (`46` nodes, `69` edges, `100%` deterministic) combining **full 5-component crypto-adapted Ichimoku alignment**, a **low-lag macro Double EMA (`DEMA`) regime floor**, **Aroon directional dominance**, **MACD + Rate-of-Change momentum thrust**, a **latch-armed Kijun-sen structural trailing stop (`act.trail`)**, and a **Kumo + Parabolic SAR breakdown exit**:

1. **Phase 1 — `scan` (Confirmed Ichimoku Kumo, Macro DEMA, Aroon & MACD Alignment):**
   - **Full 5-Component Crypto-Adapted Ichimoku (`ind.ichimoku(20, 60, 120)`):**
     - `bars:close > ichi:cloudTop` (price trading strictly above the displaced Kumo cloud).
     - `ichi:spanAAhead > ichi:spanBAhead` (bullish forward Kumo twist).
     - `bars:close > ichi:chikouReference` (Chikou Span confirmation — current close strictly above the close `60` bars / `10` days ago).
     - `ichi:conversion > ichi:base` (Tenkan-sen above Kijun-sen bullish equilibrium alignment).
   - **Low-Lag Macro Trend Floor (`ind.dema(200)` + `ind.slope(18)`):** Requires `bars:close > DEMA(200)` with positive 18-bar DEMA slope (`ind.slope > 0`), keeping capital in cash through prolonged secular bear markets without the heavy lag of simple moving averages.
   - **Directional Dominance & Momentum Thrust (`ind.aroon(25)`, `ind.macd(12, 26, 9)`, `ind.roc(18)`):**
     - **Aroon Oscillator (`aroon:value >= 40`):** Ensures recent multi-day highs dominate recent lows (`AroonUp - AroonDown >= 40`).
     - **MACD Acceleration (`macd:value > 0` and `macd:histogram > 0`):** Confirms positive trend momentum accelerating above its signal line.
     - **3-Day Rate-of-Change Thrust (`roc:value >= 1.0%`):** Rejects flat, stagnant cloud drifts.
   - **2-Bar Persistence Filter (`cond.holdFor(2)`):** Requires all three alignment pillars (`ichiBullGate`, `macroDemaGate`, `momentumGate`) to hold across `2` consecutive 4-hour closes (`8` hours) before arming entry, suppressing 1-bar news wicks.
   - **Risk Circuit Breakers & Volatility-Normalized Sizing:** Gated by `risk.dailyLoss` (`5.0%` UTC daily realized loss limit), `risk.cooldown` (`6` bars after losing closes), and `risk.maxPositions` (`1`). Computes `stopPrice = close - 3.0 × ATR(14)` via chained `ind.math` nodes and feeds `act.order` (`side: "buy"`, `orderType: "market"`, `sizing.mode: "riskPercent"`, **`2.5%`** of free balance risked to the `3.0 × ATR` initial stop, capped at **`maxPercentOfBalance = 90%`**).
   - On `buy:filled`, transitions **`scan` → `ride`**.

2. **Phase 2 — `ride` (Latch-Armed Kijun-sen Structural Trail + Breakeven Lock + Kumo-PSAR Breakdown Guard):**
   - **Initial Protection (`risk.exit`):** Places an immediate `3.0 × ATR(14)` protective stop with no upper target cap (`target.unit = "none"`, internal `trail.enabled = false`) so exit trailing is governed directly by Ichimoku equilibrium structure.
   - **Latch-Armed Kijun-sen Structural Trail (`flow.latch` + `act.trail`):** Once `protect:rMultiple >= 1.25`, `trailLatch` (`resetOnPhaseEntry: true`) latches permanently ON for the trade and enables `act.trail`, monotonically ratcheting the protective stop **`1.0 × ATR(14)` below the 60-bar Ichimoku Kijun-sen (`ichi:base`)** as the 10-day equilibrium climbs.
   - **Fee-Buffered Breakeven Stop Lock (`data.position` + `ind.math` + `cond.once` + `act.moveStop`):** Once `protect:rMultiple >= 2.0`, `beOnce` fires `act.moveStop` (`onlyImprove: true`) to move the stop floor to `1.005 × avgEntry`, covering full round-trip Spot commissions without cutting healthy trend retracements.
   - **Kumo Breakdown + Bearish Parabolic SAR Exit (`ind.psar(0.02, 0.2)` + `cond.holdFor(4)` + `act.close`):** If `bars:close < ichi:cloudBottom` while `psar:direction < 0` persists for `4` consecutive 4-hour bars (`16` hours), `cloudExit` flattens the position immediately.
   - On `protect:closed`, transitions cleanly **`ride` → `scan`** (automatically resetting `setupConfirmed`, `trailLatch`, `beOnce`, and `cloudBreakHeld`).

---

## 2. Verified 7-Year Backtest Results (`result.json`) & Untouched 4-Asset Robustness

All runs start with **`100,000.00 USDT`** on a Binance Spot cash netting account (`BarExecutionMode.OhlcPath`, full `0.10%` maker / `0.10%` taker fees) using the **exact same untouched canonical parameters** across all four major Spot markets (**`4 / 4` assets closing flat with `0` open positions**, **`+146%` to `+256%` net return**, **`PF 1.59–1.72`**, **`Sortino 1.13–1.45`**):

| Asset (`BINANCE` Spot, 4h) | Window (`Bars`) | Ending Equity (`USDT`) | Net Return | Max Drawdown | Profit Factor | Sharpe | Sortino | Positions (`Win Rate`) | Orders | Expectancy (`USDT`) | Commissions (`USDT`) | Avg Duration |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **BTCUSDT (Official Entry, `result.json`)** | `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (`15,293`) | **`356,477.15`** | **`+256.48%`** | **`21.99%`** (`$89,063.69`) | **`1.72`** | **`0.86`** | **`1.45`** | **`82/82`** closed (`40.2%`, `33W/49L`) | `164` | **`+$3,127.77`** | `$30,790.32` | `9d 10h 47m` |
| ETHUSDT *(untouched cross-asset check)* | `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (`15,293`) | `291,689.80` | **`+191.69%`** | `24.92%` (`$89,248.67`) | **`1.70`** | **`0.75`** | **`1.25`** | `79/79` closed (`41.8%`, `33W/46L`) | `159` | `+$2,426.45` | `$16,861.10` | `9d 16h 27m` |
| SOLUSDT *(untouched cross-asset check)* | `2020-08-11T08:00Z` → `2026-12-24T00:00Z` (`13,955`) | `246,366.01` | **`+146.37%`** | `25.82%` (`$68,495.72`) | **`1.62`** | **`0.67`** | **`1.19`** | `72/72` closed (`38.9%`, `28W/44L`) | `147` | `+$2,032.86` | `$10,699.98` | `8d 11h 23m` |
| BNBUSDT *(untouched cross-asset check)* | `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (`15,293`) | `286,159.65` | **`+186.16%`** | `34.09%` (`$122,432.94`) | **`1.59`** | **`0.54`** | **`1.13`** | `90/90` closed (`40.0%`, `36W/54L`) | `180` | `+$2,068.44` | `$24,116.96` | `7d 16h 51m` |

*Note: Only `BTCUSDT` is submitted in `strategy.json` / `backtest.json` / `result.json`. All cross-asset runs swap only the market symbol and candle series with zero parameter changes.*

### Key Checkable Figures (`BTCUSDT`, `result.json`)

- **Starting Balance:** `100,000.00 USDT`
- **Ending Account Value:** `356,477.15 USDT` (`+256.48%` net return after `$30,790.32 USDT` total Binance Spot commissions)
- **Maximum Drawdown:** `21.99%` (`$89,063.69 USDT`)
- **Profit Factor / Sharpe / Sortino:** `1.72` / `0.86` / `1.45`
- **Closed Positions / Win Rate / Expectancy:** `82/82` closed (`0` open), `164` orders, `40.2%` win rate (`33W / 49L`), `+$3,127.77 USDT` expectancy per position, average duration `9d 10h 47m`
- **Committed `result.json` LF SHA-256:** `608cfcd1428235eba0d73e4f687ce3ef1526fdbcf6021e43f6b2d9ad5d8eb20a`
- **Determinism Verification (2 Independent Back-to-Back Runs on `BTCUSDT`):** `0` diffs across all `6` CSV outputs (`accounts.csv`, `equity_BTC.csv`, `equity_USDT.csv`, `fills.csv`, `orders.csv`, `positions.csv`), normalized `result.json` bit-for-bit identical (`JSON_MATCH=True`), `fills.csv` SHA-256 prefix `2761abdb2c415336`

---

## 3. Exact Reproduction Instructions

All commands below are run from `examples/community/newgodev-ichimoku-aroon-trend/` (`.NET 10 SDK` as pinned in `global.json`, Engine baseline `BYTEX-TRADE/bytex` `v1.0.1` @ `0cc833da`).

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

The Engine writes `reports/newgodev-ichimoku-aroon-trend-btcusdt-4h-2020-2026/result.json`. Re-running `backtest` reproduces all `6` CSV outputs bit-for-bit (`fills.csv` SHA-256 prefix `2761abdb2c415336`) and every figure in Section 2.

---

## 4. Risks & Limitations

- **Trend-Following Win Rate & Whipsaw Exposure:** As a medium-horizon trend-following system (`~39%–42%` win rate across the four majors), profitability relies on right-tail asymmetric trend runs (`Kijun-sen - 1.0 × ATR` uncapped trail) outweighing stopped breakouts; extended sideways regimes can produce multi-trade drawdowns (`21.99%` on `BTCUSDT`, `24.92%` on `ETHUSDT`, `25.82%` on `SOLUSDT`, and `34.09%` on `BNBUSDT`).
- **Long-Only Spot Mandate:** Operates strictly long-only on Binance Spot (`cash` / `netting`, zero leverage) and stays flat when price trades inside or below the Kumo cloud and `DEMA(200)`.
- **Execution & Fee Assumptions:** All figures deduct Binance's full `0.10%` maker / `0.10%` taker spot commissions (`$30,790.32 USDT` across `164` orders on `BTCUSDT`), though live trading on thin liquidity books can incur additional slippage beyond OHLC-path simulation.

---

### Provenance & Verification Notes

- **AI disclosure:** Strategy design, verification scripts, and documentation were assisted by an AI coding assistant under human direction; all builds, tests, validations, and backtests were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`).
