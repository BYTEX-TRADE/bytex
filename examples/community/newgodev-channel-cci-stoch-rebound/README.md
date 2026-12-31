# Regression-Channel & CCI-Stochastic Structural Rebound with Scale-Out & Supertrend Trail (3-Phase Pure Document v2.0)

- **Author:** GitHub `newgodev` · Discord `newgodev`
- **Strategy ID:** `newgodev-channel-cci-stoch-rebound`
- **Format:** Pure BYTEX Strategy Document v2.0 (`strategy.json` — zero C# plugins, zero external dependencies, `53` nodes, `76` edges, `3` phases, `5` transitions, `27` parameters)
- **Validator Status:** `bytex documents validate --document ./strategy.json --catalog ./catalog` → **`valid (0 errors, 0 warnings)`**
- **Engine Baseline:** `BYTEX-TRADE/bytex` `v1.0.1` (`main@0cc833da`)
- **Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour OHLCV bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)
- **Test Window:** `2020-01-01` → `2026-12-24` (**7 full years**, `15,293` real Binance Spot 4h candles, paying Binance's full default Spot fees: **0.10% maker / 0.10% taker**, `BarExecutionMode.OhlcPath`, starting cash balance `100,000.00 USDT`, `netting` / `cash`)

---

## 1. Trading Idea & 3-Phase State Machine Architecture

Naive mean-reversion oscillators bleed heavily during secular crypto bear markets by buying falling knives, while pure breakout entries often absorb wide drawdowns when chasing extended moves.

This entry implements an original **3-phase finite state machine (`washout` → `rebound` → `manage`)** entirely in native BYTEX Strategy Document v2.0 nodes (`53` nodes, `76` edges, `100%` deterministic) combining **linear-regression channel slope (`level.channel`)**, **confirmed pivot swing support (`level.swing`)**, **Commodity Channel Index (`ind.cci`)**, **Stochastic `%K/%D` recovery (`ind.stoch`)**, **triple-horizon Supertrend state (`ind.supertrend`)**, **partial profit-taking (`act.scaleOut`)**, and a **latch-armed Supertrend lower-band structural trail (`act.trail`)**:

1. **Phase 1 — `washout` (Structural Uptrend + Oversold Pullback Arming):**
   - **Higher-Horizon Bull Regime (`ind.supertrend(48, 3.5)` + `level.channel(120, 1.5)`):** Requires bullish 8-day-horizon Supertrend (`stMacro:direction > 0`) AND positive 20-day linear-regression channel slope (`regChan:slope > 0`), remaining flat during secular bear regimes.
   - **Oversold Mean-Reversion Washout (`level.channel` + `ind.cci(20)` + `ind.stoch(14, 3)`):** Arms only when price dips into the lower half of the 120-bar regression channel (`bars:close < regChan:mid`), Commodity Channel Index washes out to **`CCI(20) <= -75`**, and Stochastic `%K` resets to **`stoch:k <= 35`**, gated by `risk.dailyLoss (5%)`, `risk.cooldown (6 bars)`, and `risk.maxPositions (1)`.
   - Transitions **`washout` → `rebound`** (`washoutArmed:out`).

2. **Phase 2 — `rebound` (Confirmed Reversal Recovery — Zero Falling-Knife Entries):**
   - Waits up to `30` bars (`5` days via `flow.timer`) for buyers to prove the washout is complete and trend momentum has resumed:
     - **Momentum Reclaim:** **`CCI(20) > 0`** (full zero-line reclaim from `<= -75`), **`Stoch(14, 3) %K > %D`**, and **fast reversal Supertrend (`ind.supertrend(14, 2.5)`) bullish flip (`direction > 0`)**.
     - **Structural Support Confirmation:** Price strictly above the 40-day macro moving average (`bars:close > SMA(240)`), strictly above the last confirmed 3-bar pivot swing low (`bars:close > level.swing(3):low`), with macro regime (`stMacro > 0`, `regChan:slope > 0`) and risk guards still passing.
   - **Double Abort Safety:** Disarms cleanly back to `washout` if no reversal confirms within `30` bars (`reboundTimer:tick`) OR if the macro Supertrend flips bearish (`stMacroBear:out`).
   - **Volatility-Normalized Risk Sizing (`ind.math` + `act.order`):** Computes `stopPrice = close - 3.0 × ATR(14)` via chained `ind.math` nodes and submits a market buy (`sizing.mode: "riskPercent"`, **`2.5%`** of free balance risked to the `3.0 × ATR` stop, capped at **`maxPercentOfBalance = 90%`**).
   - On `buy:filled`, transitions **`rebound` → `manage`**.

3. **Phase 3 — `manage` (Breakeven Lock + 25% Profit-Harvest Scale-Out + Supertrend Structural Runner Trail):**
   - **Initial Protection (`risk.exit`):** Places an immediate `3.0 × ATR(14)` initial protective stop with no upper target ceiling (`target.unit = "none"`, internal `trail.enabled = false`).
   - **Fee-Buffered Breakeven Lock (`data.position` + `ind.math` + `cond.once` + `act.moveStop`):** Once `protect:rMultiple >= 2.0`, `beOnce` triggers `act.moveStop (onlyImprove: true)` to raise the stop floor to `1.005 × avgEntry`.
   - **25% Partial Profit Harvest (`cond.once` + `act.scaleOut`):** Once `protect:rMultiple >= 2.5`, `tpOnce` triggers `act.scaleOut (fraction: 25%)` to bank a quarter of the position into cash (`risk.exit` automatically resizes the protective stop to the remaining `75%` uncapped runner).
   - **Latch-Armed Supertrend Lower-Band Trail (`flow.latch` + `act.trail`):** Once `protect:rMultiple >= 1.25`, `trailLatch` latches ON and enables `act.trail` (explicitly gated by `stTrail:direction > 0` so the stop reference always sits cleanly beneath market price), monotonically trailing **`0.5 × ATR(14)` below the 24-bar Supertrend lower band (`stTrail:lower`)**.
   - **Macro Breakdown Safety Exit (`cond.holdFor(4)` + `act.close`):** If `bars:close < SMA(240)` and `stMacro:direction < 0` persist for `4` consecutive 4-hour bars (`16` hours), `regimeExit` flattens immediately.
   - On `protect:closed`, transitions cleanly **`manage` → `washout`** (resetting `trailLatch`, `beOnce`, `tpOnce`, and `macroBearHeld`).

---

## 2. Verified 7-Year Backtest Results (`result.json`) & Untouched 4-Asset Robustness

All runs start with **`100,000.00 USDT`** on a Binance Spot cash netting account (`BarExecutionMode.OhlcPath`, full `0.10%` maker / `0.10%` taker fees) using the **exact same untouched canonical parameters** across all four major Spot markets (**`4 / 4` profitable with `0` open positions at end**, **maximum drawdown strictly `12.43%–15.04%` across all four assets**, **Profit Factor `1.44–3.53`**, **Win Rate `43.5%–53.8%`**):

| Asset (`BINANCE` Spot, 4h) | Ending Equity (`USDT`) | Net Return | Max Drawdown | Profit Factor | Sharpe | Sortino | Positions (`Win Rate`) | Orders | Expectancy (`USDT`) | Commissions (`USDT`) | Avg Duration |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **BTCUSDT (Official Entry, `result.json`)** | **`171,857.46`** | **`+71.86%`** | **`12.43%`** (`$16,587.87`) | **`2.58`** | **`0.71`** | **`1.23`** | **`30/30`** closed (`46.7%`, `14W/16L`) | `69` | **`+$2,395.25`** | `$5,091.43` | `8d 22h 24m` |
| ETHUSDT *(untouched cross-asset check)* | `138,800.76` | **`+38.80%`** | **`13.22%`** (`$19,024.38`) | **`1.98`** | `0.48` | `0.84` | `26/26` closed (`53.8%`, `14W/12L`) | `62` | `+$1,492.34` | `$2,757.38` | `10d 11h 32m` |
| SOLUSDT *(untouched cross-asset check)* | `236,836.44` | **`+136.84%`** | **`15.04%`** (`$25,343.80`) | **`3.53`** | **`0.96`** | **`1.87`** | `28/28` closed (`50.0%`, `14W/14L`) | `67` | **`+$4,887.02`** | `$3,295.36` | `9d 13h 00m` |
| BNBUSDT *(untouched cross-asset check)* | `113,638.80` | **`+13.64%`** | **`14.43%`** (`$14,982.87`) | **`1.44`** | `0.23` | `0.37` | `23/23` closed (`43.5%`, `10W/13L`) | `53` | `+$592.99` | `$2,373.06` | `8d 11h 39m` |

*Note: Only `BTCUSDT` is submitted in `strategy.json` / `backtest.json` / `result.json` (`15,293` bars, `2020-01-01` → `2026-12-24`). All cross-asset runs swap only the market symbol and candle series with zero parameter changes.*

### Key Checkable Figures (`BTCUSDT`, `result.json`)

- **Run ID:** `newgodev-channel-cci-stoch-rebound-btcusdt-4h-2020-2026`
- **Starting Balance:** `100,000.00 USDT`
- **Ending Account Value:** `171,857.46 USDT` (`+71.86%` net return after `$5,091.43 USDT` total Binance Spot commissions; `0` faults, `0` open positions, `2.534s` runtime)
- **Maximum Drawdown:** `12.43%` (`$16,587.87 USDT`)
- **Profit Factor / Sharpe / Sortino:** `2.58` / `0.71` / `1.23`
- **Closed Positions / Win Rate / Expectancy:** `30/30` closed (`46.7%` win rate, `14W / 16L`), `69` orders (including `act.scaleOut` partial exits), `+$2,395.25 USDT` expectancy per position, average duration `8d 22h 24m`
- **Committed `result.json` LF SHA-256:** `b6e8a315740c3aee6c0be46b99c6b06485a92d97093cbc06cf897205e4211977`
- **Determinism Verification (2 Independent Back-to-Back Runs on `BTCUSDT`):** `0` diffs across all `6` CSV outputs (`accounts.csv`, `equity_BTC.csv`, `equity_USDT.csv`, `fills.csv`, `orders.csv`, `positions.csv`), normalized `result.json` bit-for-bit identical (`JSON_MATCH=True`), `fills.csv` SHA-256 prefix `7d19c2fe07cb9f2c`

---

## 3. Exact Reproduction Instructions

All commands below are run from `examples/community/newgodev-channel-cci-stoch-rebound/` (`.NET 10 SDK` as pinned in `global.json`, Engine baseline `BYTEX-TRADE/bytex` `v1.0.1` @ `0cc833da`).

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

The Engine writes `reports/newgodev-channel-cci-stoch-rebound-btcusdt-4h-2020-2026/result.json`. Re-running `backtest` reproduces all `6` CSV outputs bit-for-bit (`fills.csv` SHA-256 prefix `7d19c2fe07cb9f2c`) and every figure in Section 2.

---

## 4. Risks & Limitations

- **Selective Trade Frequency:** Because entries require a genuine multi-indicator washout (`CCI <= -75`, `Stoch %K <= 35`, `close < regChan:mid`) followed by confirmed zero-line CCI + Stochastic + fast Supertrend recovery inside a rising macro channel, the system is deliberately selective (`23–30` closed trades per asset over 7 years), prioritizing low maximum drawdown (`12.43%–15.04%`) and high Profit Factor (`1.44–3.53`) over high turnover.
- **Long-Only Spot Exposure:** Operates strictly long-only on Binance Spot (`cash` / `netting`, zero leverage) and sits flat through prolonged bear markets when `stMacro < 0` or `regChan:slope <= 0`.
- **Execution & Fee Assumptions:** All figures deduct Binance's full `0.10%` maker / `0.10%` taker spot commissions (`$5,091.43 USDT` across `69` orders on `BTCUSDT`), though live execution in thin liquidity conditions can incur additional slippage beyond OHLC-path simulation.

---

### Provenance & Verification Notes

- **AI disclosure:** Strategy design, verification scripts, and documentation were assisted by an AI coding assistant under human direction; all builds, tests, validations, and backtests were executed directly by the BYTEX Engine (`v1.0.1` @ `0cc833da`).
