# Multi-Asset Trend-Quality & Inverse-Volatility Risk-Parity C# Plugin Strategy

**Author:** `@newgodev`  
**Strategy ID:** `newgodev-trend-quality-vol-parity` (`Newgodev.Strategies.TrendQualityVolParity.TrendQualityVolParityStrategy`)  
**Plugin ID:** `newgodev.trend-quality-vol-parity` (`IPlugin`)  
**Format:** Compiled C# BYTEX Plugin Strategy + Standalone xUnit Test Suite (`14` tests)  
**Engine Commit:** `0cc833da` (`BYTEX-TRADE/bytex` `v1.0.1`)  
**Markets & Timeframe:** Binance Spot 4-major basket (`BTCUSDT`, `ETHUSDT`, `SOLUSDT`, `BNBUSDT`), 4-hour bars (`bx-candle:v2/BINANCE/<SYMBOL>/hour/4/last/provider`)  
**Test Window:** `2020-01-01T04:00:00Z` to `2026-12-24T00:00:00Z` (**7 full years**, `59,834` total real 4h bars: `BTC/ETH/BNB` `15,293` each, `SOL` `13,955` from listing)

---

## Trading Idea & Engine Architecture

This strategy is a pure-`decimal`, multi-instrument cross-sectional trend-following portfolio engine designed to demonstrate native BYTEX C# plugin capabilities beyond single-asset indicator rules:

1. **Synchronized Multi-Instrument Bar Alignment (`OnBar`)**
   - Subscribes to four simultaneous Binance Spot 4h bar streams and buffers incoming bars by `bar.EventTime`, executing one atomic cross-sectional portfolio step once all four legs report for the bar timestamp (preventing intra-timestamp look-ahead bias and order-dependent fills).
2. **Asymmetric Entry vs. Hold Hysteresis (`PortfolioMath.ComputeTargetWeights`)**
   - **Macro trend gate:** `EMA(36)` (6d) `> EMA(180)` (30d).
   - **Fresh entry quality gate:** Requires positive 15-day lookback return (`MomentumWindow = 90` bars), Kaufman path-efficiency ratio `ER(30) >= 0.25` (filtering sideways noise), and no active post-stop cooldown.
   - **Incumbent hold hysteresis:** Once held, positions remain eligible while `EMA(36) > EMA(180)` (with a `1.25x` incumbent ranking bonus), eliminating signal-chatter whipsaw on marginal efficiency dips.
3. **Inverse-Volatility Risk Parity & Turnover Deadband (`PortfolioMath`)**
   - Ranks qualified instruments by volatility-adjusted trend quality `score = (momentum / atrPct) * ER` (`atrPct = ATR(14) / close`) and selects up to `MaxPositions = 3`.
   - Allocates weights inversely proportional to realized volatility (`u_i ∝ 1 / atrPct_i`), scales gross exposure to `TargetBarVolatility = 1.5%` (conservative `rho = 1` upper bound), enforces `MaxSingleAssetWeight = 40%` and `MaxGrossExposure = 90%`, and suppresses churn via a `12%` weight rebalance deadband.
4. **Native Protective `StopMarket` Chandelier Trails & Deadlock-Free Drawdown Brake**
   - Places reduce-only native `OrderFactory.StopMarket` orders at `close - 5.0 * ATR(14)` and ratchets stops strictly upward via `ModifyOrder` (never loosens), triggering a `6`-bar per-asset cooldown after any stop fill.
   - Tracks live portfolio equity High-Water Mark and linearly throttles gross exposure from `100%` at `8%` drawdown down to a non-zero `25%` defensive floor at `15%` drawdown (avoiding permanent zero-exposure deadlock), releasing defensive mode only after equity recovers within `5%` of HWM.
5. **Full `OnSave()` / `OnLoad()` Checkpoint Persistence**
   - Serializes HWM, defensive brake latch, per-asset close histories, Chandelier stop levels, stop order IDs, and cooldown counters as versioned UTF-8 JSON bytes through BYTEX's native `RuntimeModule.OnSave` / `OnLoad` hooks.

---

## Project Layout

| Path | Role |
| --- | --- |
| `TrendQualityVolParity.csproj` | Compiled C# BYTEX plugin class library (`net10.0`, 0 warnings) |
| `TrendQualityVolParityPlugin.cs` | `IPlugin` discovery entrypoint for `bytex --plugins` |
| `PortfolioMath.cs` | Pure-`decimal` quantitative core (ER, inverse-vol parity, drawdown brake, deadband, Chandelier stop) |
| `TrendQualityVolParityStrategy.cs` | `Strategy<TrendQualityVolParityConfig>` multi-asset execution & `OnSave`/`OnLoad` state lifecycle |
| `tests/TrendQualityVolParity.Tests.csproj` | Standalone xUnit test project |
| `tests/TrendQualityVolParityTests.cs` | 14 unit, checkpoint round-trip, and in-process `BacktestEngine` determinism tests |
| `backtest.json` | Runnable BYTEX v1.0.1 multi-instrument backtest configuration |
| `result.json` | Verified deterministic Engine output from `v1.0.1` (`0cc833da`) |

---

## Data Acquisition & Exact Reproduction

All four datasets come directly from Binance's unauthenticated public Spot klines API (`2025-01-01T00:00:00Z` to `2026-01-01T00:00:00Z`, 4h close-aligned timestamps).

### 1. Fetch & Verify the 4 Input CSVs (`2,190` rows each)

Run from `examples/community/newgodev-trend-quality-vol-parity/`:

```python
import csv, hashlib, json, urllib.request

start_ms = 1735689600000  # 2025-01-01T00:00:00Z
end_ms = 1767225600000    # 2026-01-01T00:00:00Z
step_ms = 4 * 3600 * 1000

for sym in ["BTCUSDT", "ETHUSDT", "SOLUSDT", "BNBUSDT"]:
    rows, cur = [], start_ms
    while cur < end_ms:
        url = f"https://api.binance.com/api/v3/klines?symbol={sym}&interval=4h&startTime={cur}&endTime={end_ms - 1}&limit=1000"
        with urllib.request.urlopen(url, timeout=20) as r:
            batch = json.loads(r.read().decode("utf-8"))
        if not batch:
            break
        for k in batch:
            rows.append([int(k[0]) + step_ms, k[1], k[2], k[3], k[4], k[5]])
        cur = int(batch[-1][0]) + step_ms
    fname = f"{sym.lower()}-4h-2025.csv"
    with open(fname, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)
    print(sym, len(rows), hashlib.sha256(open(fname, "rb").read()).hexdigest())
```

Expected SHA-256 checksums:
- `btcusdt-4h-2025.csv`: `4beacc65847e85ad3af3107d398c22dfe4b8731bc46ac9193c4ea41029eb4d3a`
- `ethusdt-4h-2025.csv`: `a21d82c8940ea123c84ed960c8910b2c7d7b08f360bb856240ee04f518b9aca6`
- `solusdt-4h-2025.csv`: `83a0880429c05cef847f7e73ad241dcc0a910bc9a44de2a4cc766f9227b13978`
- `bnbusdt-4h-2025.csv`: `92dcb2bd4fb5f4777866d326c472b87a3f44d0879c685d93fbf4bdac7cdd80cd`

### 2. Populate Local Parquet Catalog

```sh
dotnet run --project ../../../src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./btcusdt-4h-2025.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./ethusdt-4h-2025.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./solusdt-4h-2025.csv --kind bars --instrument bx-market:v2/BINANCE/SOLUSDT --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv --path ./catalog --file ./bnbusdt-4h-2025.csv --kind bars --instrument bx-market:v2/BINANCE/BNBUSDT --candle-series bx-candle:v2/BINANCE/BNBUSDT/hour/4/last/provider --timestamp-format unix_ms
```

### 3. Run Unit Tests, Build Plugin & Reproduce Backtest

```sh
dotnet test ./tests/TrendQualityVolParity.Tests.csproj -c Release
dotnet build ./TrendQualityVolParity.csproj -c Release -o ./plugin_out
dotnet run --project ../../../src/Bytex.Cli -- --plugins ./plugin_out backtest --config ./backtest.json --output ./reports
```

---

## Checkable Figures (`result.json`, `USDT` Settlement)

Assumptions: starting balance **`100,000.00 USDT`** (Binance Spot cash netting account), Binance default Spot fees (**0.10% maker / 0.10% taker**), `barExecution: "ohlcPath"`, zero leverage, zero parameter overrides. Verified byte-for-byte deterministic across two consecutive runs on BYTEX Engine `v1.0.1` (`0cc833da`).

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations (4h bars across 4 assets) | `8,760` (`2,190 × 4`) | bars |
| Total Orders / Fills | `148` / `114` | orders / fills |
| Fills Breakdown (`BNB / BTC / SOL / ETH`) | `35 / 30 / 25 / 24` | fills |
| Total Positions (Closed / Open) | `51` (`51` closed / `0` open) | positions |
| Win Rate | `41.18%` (`21` winners / `30` losers) | % |
| Average Holding Duration | `8.30` (`717,458.8` s) | days |
| Starting / Ending Equity | `100,000.00` / `105,825.90879320` | `USDT` |
| Net Realized PnL (after fees) | `+5,825.90879320` (`+5.83%`) | `USDT` |
| Total Commissions Paid | `2,100.88188110` | `USDT` |
| Maximum Drawdown | `18,086.38801369` (`15.14%`) | `USDT` |
| Profit Factor | `1.2200` | ratio |
| Expectancy per Trade | `+114.2335` | `USDT` |
| Average Winner / Average Loser | `+1,538.31` / `-882.62` (`1.74:1`) | `USDT` |
| Largest Winner / Largest Loser | `+7,881.41` / `-2,253.31` (`3.50:1`) | `USDT` |
| Sharpe / Sortino Ratio | `+0.35` / `+0.62` | annualized |
| Faulted Strategies | `0` | count |

### 2025 Unlevered Spot Benchmark Context (Same Exact 4 CSVs)

Across full-year 2025 on the same four Binance Spot datasets, buy-and-hold suffered severe drawdowns (`BTCUSDT -6.60%` / `34.37%` maxDD, `ETHUSDT -11.43%` / `61.80%` maxDD, `SOLUSDT -34.54%` / `66.06%` maxDD, `BNBUSDT +22.49%` / `39.80%` maxDD; equal-weight average **`-7.52%`**). Using standard 6-day/30-day trend horizons without parameter optimization, `TrendQualityVolParity` rotated into sustained uptrends across all four majors, cut tail losses via native `StopMarket` Chandelier trails (`3.50:1` largest winner-to-loser ratio), capped peak-to-trough drawdown at **`15.14%`**, and finished **`+5.83%`** net after `2,100.88 USDT` in spot taker commissions.

---

## 7-Year Full-History Multi-Asset Result (`result.json`, `2020–2026`, Unmodified Strategy)

Running the exact same unmodified C# plugin and parameters over **7 full years** (`59,834` real Binance Spot 4h bars; `100,000.00 USDT`, `0.10%` fee/leg, deterministic SHA-256 `0efbac3505e66e48` across two consecutive runs):

| Metric | 7-Year (`2020–2026`) | Prior 1-Year Standalone (`2025`) |
| --- | ---: | ---: |
| Iterations (4h bars across 4 assets) | **`59,834`** | `8,760` |
| Orders / Fills / Closed Positions | **`1,211` / `930` / `409` (`0` open)** | `148` / `114` / `51` (`0` open) |
| Positions by Asset (`BTC / BNB / ETH / SOL`) | **`110 / 109 / 98 / 92`** | — |
| Fills by Asset (`BTC / BNB / ETH / SOL`) | **`250 / 245 / 223 / 212`** | `30 / 35 / 24 / 25` |
| Win Rate | **`39.61%`** (`162` W / `247` L) | `41.18%` (`21` W / `30` L) |
| Starting → Ending Equity (`USDT`) | **`100,000.00` → `249,076.48093082`** | `100,000.00` → `105,825.90879320` |
| Net Realized PnL (after fees) | **`+149,076.48093082` (`+149.08%`)** | `+5,825.90879320` (`+5.83%`) |
| Total Commissions Paid (`USDT`) | **`23,830.06830788`** | `2,100.88188110` |
| Maximum Drawdown | **`93,723.66108860` (`30.07%`)** | `18,086.38801369` (`15.14%`) |
| Profit Factor / Sharpe / Sortino | **`1.40` / `+0.76` / `+1.21`** | `1.22` / `+0.35` / `+0.62` |
| Expectancy per Trade (`USDT`) | **`+364.49`** | `+114.23` |
| Faulted Strategies | **`0`** | `0` |

### Year-by-Year Realized PnL (`2020–2026`, `USDT`)

| Year | 2020 | 2021 | 2022 | 2023 | 2024 | 2025 | 2026 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Realized PnL (`USDT`) | `+19,112.52` | `+140,028.98` | **`-32,960.71`** | `+28,169.10` | `+14,032.78` | **`-5,994.51`** | **`-13,311.68`** |
| Trades (`Wins / Total`) | `20 / 44` | `36 / 73` | `12 / 44` | `19 / 55` | `34 / 82` | `22 / 60` | `19 / 51` |

*Honest disclosure:* The 7-year equity curve is dominated by 2021's secular bull expansion (`+140,028.98 USDT`), and the `25%` defensive floor intentionally stays lightly exposed through prolonged bear/chop regimes (`2022 -32,961`, `2025 -5,995`, `2026 -13,312`, producing a `30.07%` peak-to-trough drawdown on the higher compounded equity base). Note the standalone 2025 CSV checksums above remain preserved for reproducing the original 1-year baseline; 2020–2026 CSV SHA-256 checksums (`openTime + 14400000`, `2020-01-01T00:00Z -> 2026-12-24T00:00Z`):
- `btcusdt-4h-2020-2026.csv` (`15,293` rows): `0a7bc1420bc9b505982bf65373058d5a402cde5a3a40e3bee81feb30f2a622e8`
- `ethusdt-4h-2020-2026.csv` (`15,293` rows): `a82cae2358710e9686bde70646bce473ff2c0115ce59ce92be85119c7e55ef69`
- `solusdt-4h-2020-2026.csv` (`13,955` rows): `d1457e164aaf9f40e063e50c5e69ccad70d806024a8fd3a5afa95bf1b45e074a`
- `bnbusdt-4h-2020-2026.csv` (`15,293` rows): `6481998fea222a53f417799d2611dbdbd6cba1ef0cc5080f96e5dc474e7c8c6a`
