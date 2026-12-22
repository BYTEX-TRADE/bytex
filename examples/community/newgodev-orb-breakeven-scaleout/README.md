# Session-Gated 72h Breakout with ADX Filter, 1.5R Partial Scale-Out & Breakeven Trail

**Author:** `@newgodev`  
**Strategy ID:** `newgodev-orb-breakeven-scaleout`  
**Format:** BYTEX Strategy Document v2.0 (`strategy.json`)  
**Engine Commit:** `0cc833da` (`BYTEX-TRADE/bytex` `v1.0.1`)  
**Market & Timeframe:** Binance Spot `BTCUSDT`, 1-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`)  
**Test Window:** `2025-01-01T01:00:00Z` to `2025-12-01T00:00:00Z` (`8,016` real hourly bars)

---

## Trading Idea & Graph Architecture

This is a long-only trend-breakout strategy built natively with BYTEX Strategy Document v2.0 nodes (26 nodes, 40 edges) to demonstrate multi-stage trade management beyond single-indicator entries:

1. **Breakout & Regime Entry (`level.range`, `cond.holdFor`, `ind.ema`, `ind.adx`, `level.session`)**
   - Requires price (`close`) to hold above the previous **72 completed hourly bars' high** (`excludeCurrent: true`) for **2 consecutive bars** (`cond.holdFor`), filtering single-bar fakeouts.
   - Macro trend filter: `close > EMA(200)`.
   - Chop filter: `ADX(14) >= 20`.
   - UTC session maturity gate: `level.session` (`boundary: 00:00`) requires `barsInSession >= 2` so entries avoid thin midnight UTC rollover noise.
2. **Account-Level Risk & Volatility Sizing (`risk.dailyLoss`, `risk.cooldown`, `risk.sizing`)**
   - Daily realized-loss circuit breaker halts new entries if realized loss for the day exceeds **2.0% of free USDT balance**.
   - **12-bar post-loss cooldown** (`afterAnyClose: false`) prevents revenge entries after stop-outs.
   - **Volatility-normalized position sizing** (`riskPercent: 1.0%` of free balance risked to an initial stop `2.5 × ATR(14)` below close, capped at `maxPercentOfBalance: 40%`).
3. **Two-Stage Trade Management (`risk.exit`, `data.position`, `cond.once`, `act.scaleOut`)**
   - Initial protective stop at `entry - 2.5 × ATR(14)`, final profit target at **4.5R**, and **168-bar (7-day) time stop**.
   - Once `data.position:unrealizedR >= 1.5` (computed live from `risk.exit:stop`), `cond.once` triggers **`act.scaleOut` (`50%`)** once per position (reset via `risk.exit:closed`), while `risk.exit`'s built-in trail simultaneously locks the protective stop at **breakeven + 0.15%**.

---

## Data Acquisition & Exact Reproduction

All data comes from Binance's public unauthenticated spot klines endpoint (`2025-01-01T00:00:00Z` to `2025-12-01T00:00:00Z`).

### 1. Fetch & Verify Input CSV (`8,016` rows)
```python
import csv, hashlib, json, urllib.request

start_ms, end_ms = 1735689600000, 1764547200000
rows, cur = [], start_ms
while cur < end_ms:
    url = f"https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=1h&startTime={cur}&endTime={end_ms - 1}&limit=1000"
    with urllib.request.urlopen(url, timeout=15) as r:
        batch = json.loads(r.read().decode("utf-8"))
    if not batch:
        break
    for k in batch:
        rows.append([int(k[0]) + 3600000, k[1], k[2], k[3], k[4], k[5]])
    cur = int(batch[-1][0]) + 3600000

with open("btcusdt-1h-2025.csv", "w", newline="", encoding="utf-8") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(rows)
print("rows:", len(rows), "sha256:", hashlib.sha256(open("btcusdt-1h-2025.csv", "rb").read()).hexdigest())
```
Expected SHA-256 of `btcusdt-1h-2025.csv`:
`81a13cd308d570588beb788ae8da172cd3113540bb7f0bcd6efc69d31d78d09a`

### 2. Populate Local Parquet Catalog
Run from `examples/community/newgodev-orb-breakeven-scaleout/`:
```sh
dotnet run --project ../../../src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./btcusdt-1h-2025.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
```

### 3. Validate Document & Run Backtest
```sh
dotnet run --project ../../../src/Bytex.Cli -- documents validate --document ./strategy.json --catalog ./catalog
dotnet run --project ../../../src/Bytex.Cli -- backtest --config ./backtest.json --output ./reports
```

---

## Checkable Figures (`result.json`, `USDT` Settlement)

Assumptions: starting balance **`100,000.00 USDT`** (cash netting account), Binance default Spot fees (**0.10% maker / 0.10% taker**), `barExecution: "ohlcPath"`, zero parameter overrides. Verified byte-for-byte deterministic across two consecutive runs on BYTEX Engine `v1.0.1` (`0cc833da`).

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations (1h bars) | `8,016` | bars |
| Total Orders / Fills | `95` / `64` | orders / fills |
| Total Positions (Closed / Open) | `29` (`28` closed / `1` open) | positions |
| Win Rate (closed positions) | `25.00%` (`7` winners / `21` losers) | % |
| Realized PnL | `-8,754.03377325` | `USDT` |
| Unrealized PnL (end of window) | `+31.57691840` | `USDT` |
| Total PnL | `-8,722.45685485` (`-8.72%`) | `USDT` |
| Total Commissions Paid | `2,119.49022615` | `USDT` |
| Ending Free Cash / Open BTC | `54,678.12874515 USDT` / `0.40504 BTC` | `USDT` / `BTC` |
| Maximum Drawdown | `9,296.80158814` (`9.26%`) | `USDT` |
| Profit Factor | `0.4047` | ratio |
| Sharpe / Sortino Ratio | `-1.59` / `-1.95` | annualized |

### Honest Regime Notes
This configuration was **not** curve-fitted to 2025 BTCUSDT. Across 2025's alternating range-expansion and sharp mean-reversion regimes, a long-only 72h breakout paying Binance's full `0.10%` taker fee per leg incurred `2,119.49 USDT` in commissions (~24% of total drawdown) and suffered false-breakout stops (`21` losers vs `7` winners). The risk controls behaved as designed: `riskPercent` sizing (`1%` per trade, `40%` cap), `risk.dailyLoss` (`2%`), and `risk.cooldown` (`12` bars) kept peak-to-trough drawdown below `9.3%` across 11 months of live crypto volatility while `act.scaleOut` + breakeven trailing cleanly locked partial gains on sustained breakouts.
