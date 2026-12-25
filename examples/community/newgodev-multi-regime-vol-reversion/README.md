# Multi-Regime Volatility Squeeze & Expansion (3-Phase WMA / Bollinger-Keltner / CMO)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Strategy ID:** `newgodev-multi-regime-vol-reversion`
- **Format:** Pure BYTEX Strategy Document v2.0 (`strategy.json` — zero C# plugins, zero external dependencies, `38` nodes, `53` edges, `3` phases, `5` transitions, `18` parameters)
- **Validator Status:** `bytex documents validate` → **`valid (0 errors, 0 warnings)`**
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour OHLCV bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
- **Test Window:** `2020-01-01` → `2026-12-23` (**7 full years** of real Binance Spot 4h candles, paying Binance's full default Spot fees: **0.10% maker / 0.10% taker**, `BarExecutionMode.OhlcPath`, starting cash balance `100,000.00 USDT`)

---

## 1. Trading Idea & 3-Phase State Machine Architecture

Crypto spot markets alternate between low-volatility compression regimes (tight equilibrium bases) and high-volatility expansion legs. Single-phase breakout or dip systems typically either churn commissions in range-bound chop or choke off multi-week trend legs with premature fixed profit targets.

This entry implements a **3-phase finite state machine (`compress` → `armed` → `manage`)** exclusively in native BYTEX Strategy Document v2.0 nodes (`38` nodes, `100%` deterministic):

1. **Phase 1 — `compress` (Volatility Compression Regime Detection):**
   - **Bollinger-inside-Keltner Squeeze:** Detects `ind.bbands(20, 2.0)` completely enclosed inside `ind.keltner(20, 1.5, 14)` (`bbands:upper < keltner:upper` and `bbands:lower > keltner:lower`) while price sits above the non-overshooting 200-bar Linearly Weighted Moving Average (`ind.wma(200)`), confirmed over `3` consecutive 4-hour bars (`cond.holdFor(3)`).
   - **Risk Circuit Breakers:** Gated by `risk.dailyLoss` (`5.0%` UTC daily realized loss limit), `risk.cooldown` (`6` bars after any losing trade), and `risk.maxPositions` (`1`).
   - Transitions **`compress` → `armed`** (`compressArm:out`).
2. **Phase 2 — `armed` (Momentum-Confirmed Expansion Release with Double Abort):**
   - Waits up to `18` bars (`72h`, `flow.timer`) for an upside expansion bar closing strictly above `ind.bbands:upper`, confirmed by positive Chande Momentum Oscillator (`ind.cmo(14) > 20`) and a rising 18-bar `WMA(200)` slope (`ind.slope > 0`).
   - **Volatility-Normalized Risk Sizing (`ind.math` + `act.order`):** Computes the initial protective stop anchor `close - 3.0 × ATR(14)` via chained `ind.math` nodes and feeds it into `act.order` (`side: "buy"`, `orderType: "market"`, `sizing.mode: "riskPercent"`, **`2.5%`** of free balance risked to the `3.0 × ATR` initial stop, capped at **`maxPercentOfBalance = 90%`**).
   - **Double Abort Safety:** Disarms cleanly back to `compress` if no upside release fires within `18` bars (`armTimer:tick`) OR if price closes below `WMA(200)` (`cond.not`, `regimeBroken:out`).
   - On `buy:filled`, transitions **`armed` → `manage`**.
3. **Phase 3 — `manage` (Fee-Buffered Breakeven Lock + Uncapped 4.5× ATR Trail + Confirmed Bear Breakdown Exit):**
   - **`risk.exit` (`protect`):** Places an immediate `3.0 × ATR(14)` initial protective stop with no upper target cap (`target.unit = "none"`), then activates a wide monotonic **`4.5 × ATR(14)`** trailing stop once unrealized profit reaches `+1.5R`.
   - **Fee-Buffered Breakeven Stop Lock (`data.position` + `ind.math` + `cond.once` + `act.moveStop`):** Once `protect:rMultiple >= 2.0`, `cond.once` (`resetOnPhaseEntry: true`) triggers `act.moveStop` (`onlyImprove: true`) to move the stop to `1.005 × avgEntry` — locking in full round-trip Spot fees without strangling running trends.
   - **Deep Macro Regime-Flip Exit (`cond.holdFor(12)` + `act.close`):** If price holds below a falling `WMA(200)` for `12` consecutive 4-hour bars (`48h` confirmed bear breakdown), `act.close` flattens immediately.
   - On `protect:closed`, transitions cleanly **`manage` → `compress`**.

---

## 2. Verified 7-Year Backtest Results (`result.json`) & Untouched 4-Asset Robustness

All runs start with **`100,000.00 USDT`** on a Binance Spot cash netting account (`BarExecutionMode.OhlcPath`, full `0.10%` maker / `0.10%` taker fees) using the **exact same untouched canonical parameters** across all four major Spot markets (`4 / 4` full-period profitable and **`4 / 4` out-of-sample 2024–2026 profitable**):

| Asset (`BINANCE` Spot, 4h, `2020-01-01` → `2026-12-23`) | Ending Equity (`USDT`) | Net Return | Max Drawdown | Profit Factor | Sharpe | Sortino | Positions (Win Rate) | Commissions (`USDT`) | IS `2020–2023` (`USDT`) | OOS `2024–2026` (`USDT`) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **BTCUSDT (Official Entry, `result.json`)** | **`271,411.87`** | **`+171.41%`** | **`19.55%`** | **`1.920`** | **`0.794`** | **`1.333`** | **`52` (`28.8%`)** | `14,865.59` | `+$119,203` | **`+$52,209`** |
| ETHUSDT *(untouched cross-asset check)* | `121,005.36` | `+21.01%` | `23.16%` | `1.246` | `0.229` | `0.358` | `50` (`34.0%`) | `4,608.44` | `-$6,901` | **`+$27,906`** |
| SOLUSDT *(untouched cross-asset check)* | `397,287.80` | `+297.29%` | `18.54%` | `3.657` | `1.032` | `1.968` | `35` (`57.1%`) | `7,641.38` | `+$239,244` | **`+$58,043`** |
| BNBUSDT *(untouched cross-asset check)* | `226,211.83` | `+126.21%` | `41.35%` | `1.659` | `0.467` | `1.091` | `54` (`29.6%`) | `12,063.22` | `+$115,800` | **`+$10,412`** |

*Note: Only `BTCUSDT` is submitted in `strategy.json` / `backtest.json` / `result.json`. All cross-asset runs swap only the market symbol and candle series with zero parameter changes.*

### BTCUSDT Year-by-Year Attribution (`result.json`, `USDT`)

| Year | Net Realized P&L (`USDT`) | Closed Positions | Regime Split |
| :---: | ---: | ---: | --- |
| **2020** | **`+$25,602`** | `10` | In-Sample (`2020–2023`) |
| **2021** | **`+$42,702`** | `8` | In-Sample (`2020–2023`) |
| **2022** | `-$16,840` | `4` | In-Sample (`2020–2023`, crypto winter — only 4 trades taken) |
| **2023** | **`+$67,739`** | `8` | In-Sample (`2020–2023`) |
| **2024** | **`+$50,334`** | `9` | Out-of-Sample (`2024–2026`) |
| **2025** | **`+$47,315`** | `4` | Out-of-Sample (`2024–2026`) |
| **2026** | `-$45,440` | `9` | Out-of-Sample (`2024–2026`, bear market) |
| **Total (7 Years)** | **`+$171,411.87`** (`+171.41%`) | **`52`** | **IS `+$119,203` / OOS `+$52,209` (`5 / 7` positive years)** |

### Key Checkable Figures (`BTCUSDT`, `result.json`)

- **Starting Balance:** `100,000.00 USDT`
- **Ending Account Value:** `271,411.87 USDT` (`+171.41%` net return after `$14,865.59 USDT` total Spot commissions)
- **Maximum Drawdown:** `19.55%`
- **Profit Factor / Sharpe / Sortino:** `1.920` / `0.794` / `1.333`
- **Positions:** `52` (`28.8%` win rate — classic asymmetric right-tail payoff profile where uncapped `4.5× ATR` trails pay multiple times over the `3.0× ATR` initial stops)
- **Determinism Verification (2 Independent Runs, Canonical `result.json` SHA-256):** `99c6610deed433768eed4a00d4f53945ffbe02a183004457194c5a655f741714` (**bit-for-bit identical**, excluding wall-clock `runStarted`, `runFinished`, `elapsedSeconds`)

---

## 3. Exact Reproduction Instructions

All commands below are run from `examples/community/newgodev-multi-regime-vol-reversion/` (`.NET 10 SDK` as pinned in `global.json`).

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

The Engine writes `reports/newgodev-multi-regime-vol-reversion-btcusdt-4h-2020-2026/result.json`. Re-running `backtest` reproduces the exact canonical SHA-256 `99c6610deed433768eed4a00d4f53945ffbe02a183004457194c5a655f741714` (excluding wall-clock `runStarted`, `runFinished`, `elapsedSeconds`) and every figure in Section 2.

---

## 4. Risks & Limitations

- **Low Win Rate / Right-Tail Dependence:** Trend-expansion squeeze systems exhibit `~29%–34%` win rates on `BTC`/`ETH`/`BNB` and rely on infrequent multi-week expansion runners (`4.5× ATR` uncapped trail) to generate positive expectancy. Extended chop regimes (such as `2026`, `-$45,440`) can produce multi-trade losing streaks.
- **Long-Only Spot Exposure:** Remains in cash during secular bear trends below `WMA(200)` (taking only `4` trades throughout the entire `2022` crypto winter), sacrificing short-side opportunities in exchange for bounded drawdowns (`19.55%` on `BTCUSDT` vs `~77%` buy-and-hold drawdown).
- **Bar-Level Execution Assumptions:** Backtests pay Binance's full `0.10%` Spot maker/taker fee schedule under `BarExecutionMode.OhlcPath`, but 4-hour OHLC replays cannot model L2 order-book thinning or exchange-level latency during flash crashes.

---

### Provenance & Verification Notes

- **Committed LF `result.json` SHA-256:** `29a3fe68d1370ad68e4b2ee9561474450862decc5ada1828b6e1a2bcaa3716c8`
- **AI disclosure:** Strategy design, verification scripts, and documentation were assisted by an AI coding assistant under human direction; all builds, tests, validations, and backtests were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`).
