# Multi-Asset Trend-Quality & Inverse-Volatility Risk-Parity C# Plugin Strategy

**Author:** `@newgodev`  
**Strategy ID:** `newgodev-trend-quality-vol-parity` (`Newgodev.Strategies.TrendQualityVolParity.TrendQualityVolParityStrategy`)  
**Plugin ID:** `newgodev.trend-quality-vol-parity` (`IPlugin`)  
**Format:** Compiled C# BYTEX Plugin Strategy + Standalone xUnit Test Suite (`14` tests)  
**Engine Release:** BYTEX Engine `v1.0.1` (`main` `0cc833da`)  
**Markets & Timeframe:** Binance Spot 4-major basket (`BTCUSDT`, `ETHUSDT`, `SOLUSDT`, `BNBUSDT`), 4-hour bars (`bx-candle:v2/BINANCE/<SYMBOL>/hour/4/last/provider`)  
**Test Window:** `2020-01-01T04:00:00Z` to `2026-12-24T00:00:00Z` (**7 full years**, `59,834` total real 4h bars: `BTC/ETH/BNB` `15,293` each, `SOL` `13,955` from Binance listing)

---

## Trading Idea & Engine Architecture

This strategy is a pure-`decimal`, multi-instrument cross-sectional trend-following portfolio engine designed to demonstrate native BYTEX C# plugin capabilities beyond single-asset indicator rules:

1. **Synchronized Multi-Instrument Bar Alignment (`OnBar`)**
   - Subscribes to four simultaneous Binance Spot 4h bar streams and buffers incoming bars by `bar.EventTime`, executing one atomic cross-sectional portfolio step once all available legs report for the bar timestamp (preventing intra-timestamp look-ahead bias and arrival-order dependence).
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
| `backtest.json` | Runnable BYTEX v1.0.1 multi-instrument 7-year backtest configuration |
| `result.json` | Verified deterministic 7-year Engine output (`59,834` bars, `0efbac3505e66e48`) |

---

## Checkable Figures (`result.json`, `2020–2026`, `USDT` Settlement)

Assumptions: starting balance **`100,000.00 USDT`** (Binance Spot cash netting account), Binance default Spot fees (**0.10% maker / 0.10% taker**), `barExecution: "ohlcPath"`, zero leverage, zero parameter overrides. Verified logically byte-for-byte deterministic (SHA-256 `0efbac3505e66e48`, excluding wall-clock timing fields) across two consecutive runs on BYTEX Engine `v1.0.1` (`main` `0cc833da`).

| Metric | Value | Units |
| --- | ---: | --- |
| Iterations (4h bars across 4 assets) | `59,834` (`BTC/ETH/BNB` `15,293` each; `SOL` `13,955`) | bars |
| Total Orders / Fills | `1,211` / `930` | orders / fills |
| Fills Breakdown (`BTC / BNB / ETH / SOL`) | `250 / 245 / 223 / 212` | fills |
| Positions Breakdown (`BTC / BNB / ETH / SOL`) | `110 / 109 / 98 / 92` | positions |
| Total Positions (Closed / Open) | `409` (`409` closed / `0` open) | positions |
| Win Rate | `39.61%` (`162` winners / `247` losers) | % |
| Average Holding Duration | `8.47` (`731,829.8` s) | days |
| Starting / Ending Equity | `100,000.00` / `249,076.48093082` | `USDT` |
| Net Realized PnL (after fees) | `+149,076.48093082` (`+149.08%`) | `USDT` |
| Unrealized PnL | `0.00` | `USDT` |
| Total Commissions Paid | `23,830.06830788` | `USDT` |
| Maximum Drawdown | `93,723.66108860` (`30.07%`) | `USDT` |
| Profit Factor | `1.40` (`1.3988`) | ratio |
| Expectancy per Trade | `+364.49` | `USDT` |
| Average Winner / Average Loser | `+3,227.95` / `-1,513.57` (`2.13:1`) | `USDT` |
| Largest Winner / Largest Loser | `+41,558.74` / `-11,142.93` (`3.73:1`) | `USDT` |
| Sharpe / Sortino Ratio | `+0.76` / `+1.21` | annualized |
| Faulted Strategies | `0` | count |

### Year-by-Year Realized PnL (`2020–2026`, `USDT`)

| Year | 2020 | 2021 | 2022 | 2023 | 2024 | 2025 | 2026 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Realized PnL (`USDT`) | `+19,112.52` | `+140,028.98` | **`-32,960.71`** | `+28,169.10` | `+14,032.78` | **`-5,994.51`** | **`-13,311.68`** |
| Trades (`Wins / Total`) | `20 / 44` | `36 / 73` | `12 / 44` | `19 / 55` | `34 / 82` | `22 / 60` | `19 / 51` |

### Honest Regime Disclosure & Prior Standalone 2025 Benchmark Note
- **Secular cycle skew & bear-regime drawdown:** 2021's secular bull expansion contributes the majority of cumulative PnL (`+140,028.98 USDT`), and the deadlock-free `25%` defensive floor intentionally keeps light exposure during prolonged bear/chop regimes (`2022 -32,960.71`, `2025 -5,994.51`, `2026 -13,311.68`), producing a `30.07%` peak-to-trough drawdown from the compounded peak equity base.
- **Historical standalone 2025 reference (not `result.json`):** Running the exact same unmodified plugin from a fresh `100,000.00 USDT` account over calendar year `2025` alone (`8,760` bars, `2025-01-01T04:00Z -> 2026-01-01T00:00Z`) produced `+5,825.91 USDT` (`+5.83%`, `51` trades, `15.14%` maxDD, PF `1.22`, Sharpe `+0.35`) versus `-7.52%` equal-weight 4-asset buy-and-hold. Calendar `2025` inside the continuous 7-year run (`-5,994.51 USDT`) differs because the continuous run enters January 2025 with a higher compounded equity base, carry-over HWM drawdown-brake state, open positions, and fully warmed 180-bar EMAs.

---

## Data Acquisition & Exact Reproduction

All four datasets come directly from Binance's unauthenticated public Spot klines API (`2020-01-01T00:00:00Z` to `2026-12-24T00:00:00Z`, 4h close-aligned timestamps `openTime + 14400000`).

### 1. Fetch & Verify the 4 Input CSVs (`59,834` total rows)

Run from `examples/community/newgodev-trend-quality-vol-parity/`:

```python
import csv, datetime, hashlib, json, urllib.request

start_ms = int(datetime.datetime(2020, 1, 1, 0, 0, tzinfo=datetime.timezone.utc).timestamp() * 1000)
end_ms = int(datetime.datetime(2026, 12, 24, 0, 0, tzinfo=datetime.timezone.utc).timestamp() * 1000)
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
        nxt = int(batch[-1][0]) + step_ms
        if nxt <= cur:
            break
        cur = nxt
    fname = f"{sym.lower()}-4h-2020-2026.csv"
    with open(fname, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)
    print(sym, len(rows), hashlib.sha256(open(fname, "rb").read()).hexdigest())
```

Expected SHA-256 checksums:
- `btcusdt-4h-2020-2026.csv` (`15,293` rows): `0a7bc1420bc9b505982bf65373058d5a402cde5a3a40e3bee81feb30f2a622e8`
- `ethusdt-4h-2020-2026.csv` (`15,293` rows): `a82cae2358710e9686bde70646bce473ff2c0115ce59ce92be85119c7e55ef69`
- `solusdt-4h-2020-2026.csv` (`13,955` rows): `d1457e164aaf9f40e063e50c5e69ccad70d806024a8fd3a5afa95bf1b45e074a`
- `bnbusdt-4h-2020-2026.csv` (`15,293` rows): `6481998fea222a53f417799d2611dbdbd6cba1ef0cc5080f96e5dc474e7c8c6a`

### 2. Populate Local Parquet Catalog

```sh
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog import-csv --path ./catalog --file ./btcusdt-4h-2020-2026.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog import-csv --path ./catalog --file ./ethusdt-4h-2020-2026.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog import-csv --path ./catalog --file ./solusdt-4h-2020-2026.csv --kind bars --instrument bx-market:v2/BINANCE/SOLUSDT --candle-series bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider --timestamp-format unix_ms
dotnet run --project ../../../src/Bytex.Cli -c Release -- catalog import-csv --path ./catalog --file ./bnbusdt-4h-2020-2026.csv --kind bars --instrument bx-market:v2/BINANCE/BNBUSDT --candle-series bx-candle:v2/BINANCE/BNBUSDT/hour/4/last/provider --timestamp-format unix_ms
```

### 3. Run Unit Tests, Build Plugin & Reproduce Backtest

Place **only** `TrendQualityVolParity.dll` inside `./plugin_only` (so the CLI does not reload duplicate built-in adapter assemblies from the full build directory):

```sh
dotnet test ./tests/TrendQualityVolParity.Tests.csproj -c Release
dotnet build ./TrendQualityVolParity.csproj -c Release -o ./plugin_out
mkdir -p ./plugin_only && cp ./plugin_out/TrendQualityVolParity.dll ./plugin_only/
dotnet run --project ../../../src/Bytex.Cli -c Release -- --plugins ./plugin_only backtest --config ./backtest.json --output ./reports
```

AI disclosure: AI tools assisted with implementation, research scripting, documentation, and verification; all unit tests, determinism checks, and backtests were executed locally on BYTEX Engine `v1.0.1` (`main` `0cc833da`, `.NET 10.0.405`).

---

### Provenance & Verification Notes

- **Committed LF `result.json` SHA-256:** `d002001bcf01633c2644b0240261dc37eedb5003ab8c143c6f7a833e7cee5fad`
