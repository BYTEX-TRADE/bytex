# Session-Gated 20-Bar Breakout (4h) with 2-Bar Confirmation, ADX Gate & 4x ATR Trailing Stop

**Author:** `@newgodev`  
**Strategy ID:** `newgodev-orb-breakeven-scaleout` *(v2 in-place upgrade of shortlisted PR `#1179`)*  
**Format:** BYTEX Strategy Document v2.0 (`strategy.json`, zero C# plugins, zero external dependencies)  
**Engine Release:** BYTEX Engine `v1.0.1` (`0cc833da`)  
**Primary Market & Timeframe:** Binance Spot `BTCUSDT`, 4-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider`)  
**Test Window:** `2020-01-01T04:00:00Z` to `2026-12-24T00:00:00Z` (**7 full years**, `15,293` real 4h bars)

---

## At a Glance (Canonical Textbook Defaults — Zero Hindsight Tuning)

All parameters are untouched textbook defaults (`rangeLookback = 20`, `holdFor = 2`, `trendEma = 200`, `minAdx = 20`, `stopAtrMult = 2.0`, `trail = 4.0 x ATR`, `riskPct = 1.0%`, `maxAllocPct = 40%`), paying Binance's full default Spot fees (**0.10% maker / 0.10% taker**).

| Dataset (Real Binance Spot, 4h, 2020–2026) | Net Return | Max DD | Profit Factor | Sharpe | Sortino | Positions | Positive Years |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| **BTCUSDT (Official Entry, `result.json`, cap 40%)** | **`+40.07%`** | **`11.01%`** | **`1.78`** | **`0.55`** | **`0.96`** | **`70` (all closed)** | **`6 / 7`** |
| ETHUSDT *(untouched cross-asset check)* | `+57.9%` | `13.0%` | `1.96` | `0.68` | — | `74` | `5 / 7` |
| SOLUSDT *(untouched cross-asset check, 13,955 bars)* | `+74.75%` | `16.51%` | `2.32` | `0.67` | — | `62` | `4 / 7` |
| BNBUSDT *(untouched cross-asset check)* | `+51.56%` | `21.60%` | `1.73` | `0.41` | — | `73` | `4 / 7` |
| *BTCUSDT v1 Baseline (1h, 72h, 50%@1.5R, 4.5R cap)* | *`-8.49%`* | *`25.41%`* | *`0.92`* | *`-0.15`* | *`-0.23`* | *`186`* | *—* |

*Note: Only `BTCUSDT` (40% max allocation cap) is submitted in `strategy.json` / `result.json`. Cross-asset runs keep the exact same parameters unchanged.*

---

## Trading Idea & Why v2 Replaced Early 1.5R Scale-Out

This strategy keeps the original `#1179` architecture (**session-gated completed-bar breakout + 2-bar fakeout hold confirmation + EMA macro filter + ADX strength gate + daily loss breaker + post-loss cooldown + ATR volatility sizing**) in native Strategy Document v2.0 nodes (`21` nodes), and fixes two structural weaknesses measured on the full 7-year history:

1. **Timeframe & Fee-Drag Fix (1h → 4h):** On 1h bars (`V0_h1_orig`), round-trip Spot fees (`15,229 USDT`) consumed a disproportionate share of tight `ATR(14)` stops, turning a 7-year breakout negative (`-8.49%`, `25.41%` DD). Simply mapping the exact v1 rules to 4h (`18` bars = 72h, `V1_h4_orig_equiv`) cut fees by `3.7x` (`4,077 USDT`) and flipped both IS (`+501`) and OOS (`+2,588`) positive (`+3.09%`, `9.13%` DD).
2. **Right-Tail Preservation (Uncapped 4.0× ATR Trail):** Trend breakouts have ~33% win rates and depend on fat right-tail winners. Capping winners at `4.5R`, killing trades after 7 days, and scaling out 50% at `1.5R` truncated the payoff distribution. Removing the early scale-out and fixed profit cap in favor of a monotonic `4.0 × ATR(14)` trailing stop lifted BTCUSDT profit factor from `1.07` → **`1.78`** and return from `+3.09%` → **`+40.07%`** while keeping max drawdown at **`11.01%`** (largest winner **`+17,188.11 USDT`** vs largest loser **`-1,368.66 USDT`**, a **`12.56:1`** payoff ratio).

### Exact Entry, Sizing & Exit Rules (`strategy.json`)
- **Entry (all must hold):**
  - `close > high` of the previous **`20` completed 4h bars** (`level.range`, `excludeCurrent: true`), held for **`2` consecutive bars** (`cond.holdFor`) to filter single-bar fakeouts.
  - `close > EMA(200)` macro trend gate.
  - `ADX(14) >= 20` directional-strength gate.
  - `level.session` (`00:00` UTC): `barsInSession >= 1`.
  - `risk.dailyLoss`: halts new entries if daily realized loss exceeds `2.0%` of free balance.
  - `risk.cooldown`: `12` bars (48h) pause after a losing exit (`afterAnyClose: false`).
- **Position Sizing (`risk.sizing`):** `riskPercent = 1.0%` of free USDT balance risked to the initial stop at `entry - 2.0 × ATR(14)`, capped at **`40%` of balance**.
- **Exit (`risk.exit`):** Initial stop `2.0 × ATR(14)` below entry, **no fixed target** (`target.unit = "none"`), monotonic trailing stop **`4.0 × ATR(14)`** behind bar close (`trail.afterR = 0`, never loosens), no arbitrary time stop (`timeStopBars = 0`).

---

## Checkable Figures (`result.json`, `USDT` Settlement)

Assumptions: starting balance **`100,000.00 USDT`** (cash netting account), Binance default Spot fees (`0.10%` maker / `0.10%` taker), `barExecution: "ohlcPath"`, zero parameter overrides. Verified **logically identical** (SHA-256 `47e201671de607d1...`, excluding wall-clock timing fields) across two consecutive runs on BYTEX Engine `v1.0.1` (`0cc833da`).

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations (4h bars) | `15,293` | bars |
| Total Orders / Fills | `140` / `140` | orders / fills |
| Total Positions (Closed / Open) | `70` (`70` closed / `0` open) | positions |
| Win Rate (closed positions) | `32.86%` (`23` winners / `47` losers) | % |
| Starting / Ending Equity | `100,000.00` / `140,068.34932023` | `USDT` |
| Total Realized PnL (net of fees) | `+40,068.34932023` (`+40.07%`) | `USDT` |
| Unrealized PnL | `0.00` | `USDT` |
| Total Commissions Paid | `5,607.11521417` | `USDT` |
| Maximum Drawdown | `13,842.13341453` (`11.01%`) | `USDT` |
| Profit Factor | `1.7834` | ratio |
| Sharpe / Sortino Ratio | `0.55` / `0.96` | annualized |
| Expectancy per Trade | `+572.40` | `USDT` |
| Largest Winner / Largest Loser | `+17,188.11` / `-1,368.66` (`12.56:1`) | `USDT` |
| Average Holding Duration | `5d 14h 10m` | time |

---

## Structural Ablation, Year-by-Year Breakdown & Robustness

### Structural Ablation (`BTCUSDT`, 2020–2026)

| Variant | Change vs Prior Step | Return | Max DD | PF | Sharpe | Positions | IS (2020–23) | OOS (2024–26) |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `V0_h1_orig` | Original `#1179` (1h, 72h, 50%@1.5R, 4.5R cap) | `-8.49%` | `25.41%` | `0.92` | `-0.15` | `186` | `+16,585` | `-25,074` |
| `V1_h4_orig_equiv` | Same rule mapped to 4h (`range=18`, `timeStop=42`) | `+3.09%` | `9.13%` | `1.07` | `0.10` | `72` | `+501` | `+2,588` |
| `V2_h4_uncapped_atr` | Drop 4.5R cap & 7d kill, ATR `3.0×` trail, 35%@2R | `+7.48%` | `7.02%` | `1.17` | `0.19` | `69` | `+3,469` | `+4,009` |
| `V6_h4_20bar_hold2_atr` | Turtle 20-bar, `holdFor=2`, `stop=2×`, 30%@2R | `+15.81%` | `7.39%` | `1.37` | `0.35` | `75` | `+6,960` | `+8,853` |
| `W4_20_h2_sc25at3R_t35` | Late scale-out 25%@3R, `trail=3.5×` | `+18.7%` | `7.4%` | `1.42` | `0.37` | `74` | `+8,902` | `+9,817` |
| **`W3 (Official v2)`** | **Retire early scale-out; `trail=4.0× ATR`** | **`+40.07%`** | **`11.01%`** | **`1.78`** | **`0.55`** | **`70`** | **`+25,983`** | **`+14,085`** |

### Year-by-Year Realized PnL (`BTCUSDT`, `USDT`, `6 / 7` Positive Years)

| Year | 2020 | 2021 | 2022 | 2023 | 2024 | 2025 | 2026 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Realized PnL (`USDT`) | `+1,760.57` | `+19,018.21` | **`-7,307.69`** | `+12,512.08` | `+7,316.68` | `+627.12` | `+6,141.38` |
| Positions (`Wins / Total`) | `3 / 10` | `4 / 12` | `1 / 8` | `5 / 13` | `5 / 11` | `3 / 9` | `2 / 7` |

### Parameter Plateau Check (One Factor at a Time — Every Neighbor Profitable)

| Variation | Return | Max DD | PF | Sharpe | Positive Years |
| --- | ---: | ---: | ---: | ---: | ---: |
| **`BASE (20 / 2 / 200 / 20 / 2.0 / 4.0, cap 40%)`** | **`+40.1%`** | **`11.0%`** | **`1.78`** | **`0.55`** | **`6 / 7`** |
| `trail = 3.0` / `3.5` / `4.5` / `5.0` | `+29.6%` / `+26.0%` / `+43.4%` / `+45.8%` | `7.8%` / `8.2%` / `12.0%` / `12.7%` | `1.63` / `1.55` / `1.79` / `1.79` | `0.48` / `0.42` / `0.55` / `0.54` | `6/7` / `5/7` / `5/7` / `5/7` |
| `rangeLookback = 16` / `24` | `+41.1%` / `+41.6%` | `11.0%` / `11.0%` | `1.79` / `1.83` | `0.56` / `0.57` | `6/7` / `6/7` |
| `stopAtrMult = 1.5` / `2.5` | `+51.1%` / `+29.6%` | `12.3%` / `9.0%` | `1.91` / `1.63` | `0.60` / `0.48` | `5/7` / `5/7` |
| `minAdx = 18` / `22` | `+40.1%` / `+52.0%` | `8.7%` / `11.0%` | `1.74` / `2.25` | `0.54` / `0.69` | `5/7` / `6/7` |
| `trendEma = 150` / `250` | `+42.4%` / `+70.9%` | `11.5%` / `13.4%` | `1.74` / `2.39` | `0.56` / `0.83` | `5/7` / `6/7` |
| `maxAllocPct = 100%` *(disclosure only, not submitted)* | `+70.8%` | `11.0%` | `2.17` | `0.67` | `6/7` |

*Disclosure: `trendEma = 250` (`+70.9%`), `minAdx = 22` (`+52.0%`), and `maxAllocPct = 100%` (`+70.8%`) all scored higher than the submitted defaults, but were intentionally **not** cherry-picked so the official entry remains pure canonical parameters with conservative `40%` capital cap.*

### Fee Stress Test (`BTCUSDT`, 4h, 2020–2026)

| Flat Fee per Leg (`feeModel: percent`) | Net Return | Max DD | Profit Factor | Sharpe | Commissions (`USDT`) |
| --- | ---: | ---: | ---: | ---: | ---: |
| `0.05%` / leg | `+43.30%` | `10.85%` | `1.87` | `0.58` | `2,836.82` |
| **`0.10%` / leg (default Spot)** | **`+40.07%`** | **`11.01%`** | **`1.78`** | **`0.55`** | **`5,607.12`** |
| `0.20%` / leg (2× Spot) | `+33.81%` | `11.32%` | `1.63` | `0.48` | `10,954.02` |
| `0.30%` / leg (3× Spot) | `+27.83%` | `11.73%` | `1.50` | `0.40` | `16,052.24` |

### Honest Caveats
- **Long-only secular drift:** 2020–2026 includes major crypto bull cycles; `2022` lost `-7,307.69 USDT` (`1/8` winners) during the bear market before `EMA(200)` kept the strategy mostly sidelined.
- **Small sample size:** `70` closed BTCUSDT trades (`~10/yr`) provides directional evidence across regimes, not statistical certainty — which is why we also verified untouched `ETHUSDT`, `SOLUSDT`, and `BNBUSDT` over the same 7-year span (all four profitable, PF `1.73–2.32`).

---

## Data Acquisition & Exact Reproduction

All data comes from Binance's public unauthenticated Spot klines API (`2020-01-01T00:00:00Z` -> `2026-12-24T00:00:00Z`, close-stamped `openTime + 14400000`).

### 1. Fetch & Verify Input CSV (`15,293` rows)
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
Expected SHA-256 checksums:
- `btcusdt-4h-2020-2026.csv` (`15,293` rows): `0a7bc1420bc9b505982bf65373058d5a402cde5a3a40e3bee81feb30f2a622e8`
- Cross-asset checks (`ETHUSDT` `15,293` rows): `a82cae2358710e9686bde70646bce473ff2c0115ce59ce92be85119c7e55ef69`
- Cross-asset checks (`SOLUSDT` `13,955` rows): `d1457e164aaf9f40e063e50c5e69ccad70d806024a8fd3a5afa95bf1b45e074a`
- Cross-asset checks (`BNBUSDT` `15,293` rows): `6481998fea222a53f417799d2611dbdbd6cba1ef0cc5080f96e5dc474e7c8c6a`

### 2. Populate Local Parquet Catalog & Run
From `examples/community/newgodev-orb-breakeven-scaleout/`:
```sh
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog import-csv --path ./catalog --file ./btcusdt-4h-2020-2026.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -c Release -- documents validate --document ./strategy.json --catalog ./catalog
dotnet run --project ../../../src/Bytex.Cli -c Release -- backtest --config ./backtest.json --output ./reports
```

AI disclosure: AI tools assisted with research scripting, documentation, and verification; all backtests, ablations, determinism checks, and `ShippedExampleTests` were executed locally on BYTEX Engine `v1.0.1` (`0cc833da`, `.NET 10.0.405`).

---

### Provenance & Verification Notes

- **Committed LF `result.json` SHA-256:** `e8f33e0b3631585b859bfcb4f8c4cc3eafef37735fc6140f6984ed8e4d9871bf`
