# Keltner-Channel & Money-Flow-Index Breakout with Chandelier Exit (2-Phase Pure Document v2.0)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Strategy ID:** `newgodev-keltner-mfi-chandelier`
- **Format:** Pure BYTEX Strategy Document v2.0 (`strategy.json` — zero C# plugins, zero external dependencies, `46` nodes, `70` edges, `2` phases, `2` transitions, `23` parameters)
- **Validator Status:** `bytex documents validate --document ./strategy.json --catalog ./catalog` → **`valid (0 errors, 0 warnings)`**
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour OHLCV bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
- **Test Window:** `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (**7 full years**, `15,293` real Binance Spot 4h candles, paying Binance's full default Spot fees: **0.10% maker / 0.10% taker**, `BarExecutionMode.OhlcPath`, starting cash balance `100,000.00 USDT`, `netting` / `cash`)

---

## 1. Trading Idea & 2-Phase State Machine Architecture

Naive channel breakouts on 24/7 crypto Spot markets suffer from two chronic failure modes: entering low-volume false breaks during sideways chop, or chasing exhausted parabolic spikes far above fair value right before mean-reversion snapbacks. On the exit side, fixed take-profit targets truncate right-tail trend runs, while close-only ATR trails react slowly to sharp intrabar blow-off reversals.

This entry implements an original **2-phase finite state machine (`scan` → `manage`)** built entirely from native BYTEX Strategy Document v2.0 nodes (`46` nodes, `70` edges, `100%` deterministic), pairing a **volatility-normalized Keltner-Channel breakout sleeve**, **Money Flow Index (`MFI`) volume-weighted conviction & anti-climax gating**, **ADX directional expansion**, and **Chuck LeBeau's Chandelier Exit** (`HighestHigh(22) − 4.5 × ATR(14)`) expressed natively through `level.range` + `act.trail`:

1. **Phase 1 — `scan` (Confirmed Keltner Expansion Sleeve, Golden Dual-EMA Regime & MFI-ADX Conviction):**
   - **Golden Dual-EMA Macro Alignment (`ind.ema(50)`, `ind.ema(200)`, `ind.slope(18)`):** Requires `bars:close > EMA(200)`, `EMA(50) > EMA(200)`, and a strictly rising 18-bar `EMA(200)` percentage slope (`ind.slope > 0`), keeping capital flat through secular bear markets and macro downtrends.
   - **Volatility-Normalized Keltner Breakout Sleeve (`ind.keltner(20, 1.75, 14)` + `ind.math` + `cond.inBand`):** Rather than chasing unbounded parabolic bars, computes an ATR-scaled ceiling (`keltner:upper + 2.0 × ATR(14)`) and gates entries with `cond.inBand (inclusive: false)` so price must break strictly above `keltner:upper` while remaining inside the `+2.0 × ATR` expansion sleeve — an asset-scale-invariant and volatility-invariant anti-chase filter.
   - **Money Flow Index Conviction & Anti-Climax Band (`ind.mfi(14)`):** Requires `55 <= MFI(14) <= 85`, confirming genuine volume-weighted buying pressure while rejecting late blow-off exhaustion tops (`MFI > 85`).
   - **Directional Trend Power (`ind.adx(14)`):** Requires `ADX(14) >= 18` with bullish directional dominance (`adx:plusDi > adx:minusDi`), filtering out low-ADX range whipsaws.
   - **2-Bar Breakout Persistence (`cond.holdFor(2)`):** Requires all three alignment gates (`macroBullGate`, `keltnerReadyGate`, `flowMomentumGate`) to hold across `2` consecutive 4-hour closes (`8` hours) before triggering entry, suppressing single-bar liquidity wicks.
   - **Circuit Breakers & Volatility-Normalized Sizing:** Gated by `risk.dailyLoss` (`5.0%` UTC daily realized loss limit), `risk.cooldown` (`6` bars after losing closes), and `risk.maxPositions` (`1`). Computes `stopPrice = close − 3.0 × ATR(14)` via chained `ind.math` nodes and feeds `act.order` (`side: "buy"`, `orderType: "market"`, `sizing.mode: "riskPercent"`, **`2.5%`** of free balance risked to the `3.0 × ATR` initial stop, capped at **`maxPercentOfBalance = 90%`**).
   - On `buy:filled`, transitions **`scan` → `manage`**.

2. **Phase 2 — `manage` (Native Chuck LeBeau Chandelier Exit + Fee-Buffered Breakeven Lock + Distribution Breakdown Guard):**
   - **Initial Protective Stop (`risk.exit`):** Places an immediate `3.0 × ATR(14)` protective stop with no upper target cap (`target.unit = "none"`, internal `trail.enabled = false`) so winners remain uncapped and trailing is governed strictly by the Chandelier structure.
   - **Native Chuck LeBeau Chandelier Exit (`level.range(22, excludeCurrent: false)` + `flow.latch` + `act.trail`):** Tracks the rolling 22-bar highest high (`chandelierRange:high`) on every bar. Once open profit reaches `+1.0R` (`protect:rMultiple >= 1.0`), `trailLatch` (`resetOnPhaseEntry: true`) latches permanently ON for the trade and enables `act.trail` (`reference: chandelierRange:high`, `atr: atr:value`, `distance: 4.5 × ATR(14)`), monotonically ratcheting the resting protective stop upward to `HighestHigh(22) − 4.5 × ATR(14)` without ever loosening.
   - **Fee-Buffered Breakeven Stop Lock (`data.position` + `ind.math` + `cond.once` + `act.moveStop`):** Once `protect:rMultiple >= 2.0`, `beOnce` triggers `act.moveStop` (`onlyImprove: true`) to lock the stop floor at `1.005 × avgEntry`, covering full round-trip Spot fees without strangling trend continuation.
   - **Distribution Breakdown Fail-Safe (`cond.holdFor(4)` + `act.close`):** If price holds below `EMA(200)` with `MFI(14) < 40` for `4` consecutive 4-hour closes (`16` hours), `regimeExit` flattens the position immediately.
   - On `protect:closed`, transitions cleanly **`manage` → `scan`** (automatically resetting `breakoutConfirmed`, `trailLatch`, `beOnce`, and `regimeBreakHeld`).

---

## 2. Verified 7-Year Backtest Results (`result.json`) & Untouched 4-Asset Robustness

All runs start with **`100,000.00 USDT`** on a Binance Spot cash netting account (`BarExecutionMode.OhlcPath`, full `0.10%` maker / `0.10%` taker fees) using the **exact same untouched canonical parameters** across all four major Spot markets (**`4 / 4` assets closing flat with `0` open positions**, **`+133.06%` to `+247.59%` net return**, **ALL `4 / 4` Max Drawdown strictly below `20%` (`18.79%–19.77%`)**, **`PF 1.92–2.58`**, **`Sortino 1.48–1.73`**):

| Asset (`BINANCE` Spot, 4h) | Window (`Bars`) | Ending Equity (`USDT`) | Net Return | Max Drawdown | Profit Factor | Sharpe | Sortino | Positions (`Win Rate`) | Orders | Expectancy (`USDT`) | Commissions (`USDT`) | Avg Duration |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **BTCUSDT (Official Entry, `result.json`)** | `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (`15,293`) | **`289,082.55`** | **`+189.08%`** | **`19.75%`** (`$67,268.49`) | **`1.92`** | **`0.86`** | **`1.52`** | **`68/68`** closed (`45.6%`, `31W/37L`) | `136` | **`+$2,780.63`** | `$19,346.93` | `8d 04h 07m` |
| ETHUSDT *(untouched cross-asset check)* | `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (`15,293`) | `305,194.91` | **`+205.19%`** | **`19.28%`** (`$56,226.92`) | **`2.27`** | **`0.93`** | **`1.68`** | `62/62` closed (`43.5%`, `27W/35L`) | `124` | `+$3,309.60` | `$11,385.25` | `9d 03h 52m` |
| SOLUSDT *(untouched cross-asset check)* | `2020-08-11T08:00Z` → `2026-12-24T00:00Z` (`13,955`) | `233,058.67` | **`+133.06%`** | **`18.79%`** (`$26,340.50`) | **`2.58`** | **`0.80`** | **`1.48`** | `53/53` closed (`49.1%`, `26W/27L`) | `106` | `+$2,510.54` | `$5,062.35` | `9d 04h 05m` |
| BNBUSDT *(untouched cross-asset check)* | `2020-01-01T04:00Z` → `2026-12-24T00:00Z` (`15,293`) | `347,593.88` | **`+247.59%`** | **`19.77%`** (`$53,484.93`) | **`2.20`** | **`0.72`** | **`1.73`** | `64/64` closed (`42.2%`, `27W/37L`) | `129` | `+$3,868.65` | `$16,802.54` | `7d 06h 08m` |

*Note: Only `BTCUSDT` is submitted in `strategy.json` / `backtest.json` / `result.json`. Cross-asset runs swap only the instrument market key and candle series with zero parameter changes.*

### Key Checkable Figures (`BTCUSDT`, `result.json`)

- **Starting Balance:** `100,000.00 USDT`
- **Ending Account Value:** `289,082.55 USDT` (`+189.08%` net return after `$19,346.93 USDT` total Binance Spot commissions)
- **Maximum Drawdown:** `19.75%` (`$67,268.49 USDT`)
- **Profit Factor / Sharpe / Sortino:** `1.92` / `0.86` / `1.52`
- **Closed Positions / Win Rate / Expectancy:** `68/68` closed (`0` open), `136` orders, `45.6%` win rate (`31W / 37L`), `+$2,780.63 USDT` expectancy per position, average duration `8d 04h 07m`, `15,293` bars (`2.301s`), `0` faults
- **Committed `result.json` LF SHA-256:** `9c88f3a3bf2e2e1563d6987aa175c04303c71cbfea10ec684d566abc97383979`
- **Determinism Verification (2 Independent Back-to-Back Runs on `BTCUSDT`):** `0` diffs across all `6` CSV outputs (`accounts.csv`, `equity_BTC.csv`, `equity_USDT.csv`, `fills.csv`, `orders.csv`, `positions.csv`), normalized `result.json` bit-for-bit identical, `fills.csv` SHA-256 prefix `ee59a0189b5ffe23`

---

## 3. Exact Reproduction Instructions

All commands below are run from `examples/community/newgodev-keltner-mfi-chandelier/` (`.NET 10 SDK` as pinned in `global.json`, Engine baseline `BYTEX-TRADE/bytex` `v1.0.1` @ `0cc833da`).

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

The Engine writes `reports/newgodev-keltner-mfi-chandelier-btcusdt-4h-2020-2026/result.json`. Re-running `backtest` reproduces all `6` CSV outputs bit-for-bit (`fills.csv` SHA-256 prefix `ee59a0189b5ffe23`) and every figure in Section 2.

---

## 4. Risks & Limitations

- **Trend-Breakout Win Rate & Consolidation Exposure:** As a medium-horizon breakout strategy (`42.2%–49.1%` win rate across the four majors), net expectancy depends on asymmetric Chandelier runners outweighing stopped breakouts; extended range-bound markets can generate consecutive `3.0 × ATR` stop-outs (`18.79%–19.77%` Max Drawdown across the four tested Spot pairs).
- **Anti-Chase Sleeve Trade-Off:** Capping entries at `keltner:upper + 2.0 × ATR(14)` (`cond.inBand`) intentionally skips extreme single-candle vertical gaps; while this cuts adverse snapback entries across volatile assets, it can occasionally bypass gap-and-go news rallies.
- **Long-Only Spot Mandate & Execution Assumptions:** Operates strictly long-only on Binance Spot (`cash` / `netting`, zero leverage) and stays flat whenever `EMA(50) <= EMA(200)` or `EMA(200)` slope turns negative. All reported numbers deduct full Binance `0.10%` maker / `0.10%` taker Spot commissions (`$19,346.93 USDT` on `BTCUSDT`), though live execution in thin liquidity conditions can incur additional slippage beyond OHLC-path simulation.

---

## 5. AI Disclosure

AI coding assistants were used to help author and verify the BYTEX Strategy Document v2.0 graph (`strategy.json`), backtest configuration (`backtest.json`), and documentation (`README.md`). All indicator formulas, validator checks (`bytex documents validate`), 7-year multi-asset backtests, determinism hashes, and reported metrics were independently executed and verified against the real `BYTEX-TRADE/bytex` `v1.0.1` (`0cc833da`) engine.
