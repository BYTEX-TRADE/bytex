# Keltner-Aroon Regime Pullback (`profit44-keltner-aroon-pullback`)

An original, deterministic **BYTEX v2 strategy document** (`strategy.json`) for hourly **ETHUSDT** spot trading on **Binance**.

## Trading Idea

Trend-pullback strategies often suffer severe whipsaw losses when a market transitions into a protracted downtrend. This strategy combines four orthogonal filters before taking a long pullback entry:

1. **Macro Trend Filter (`ind.ema`, 200h):** Only permits long entries when bar close is above the 200-hour EMA, keeping the account flat during extended bear legs.
2. **Directional Regime Confirmation (`ind.aroon`, 25h & `ind.linreg`, 50h):** Requires Aroon Up >= 70, Aroon Down <= 30, and a strictly positive 50-bar linear regression slope.
3. **Exhaustion Guard (`ind.zscore`, 24h):** Rejects stretched breakouts where closing price Z-score exceeds `0.75` standard deviations.
4. **Pullback Reclaim Trigger (`ind.keltner`, 20h × 1.5 ATR):** Triggers on a confirmed bar-close cross of `bars:close` above `keltner:middle`.

## Market, Timeframe & Assumptions

- **Venue / Market:** `BINANCE` / `bx-market:v2/BINANCE/ETHUSDT` (spot cash account)
- **Candle Series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider` (1-hour bars)
- **Dataset Window:** `2026-01-01T00:00:00Z` to `2026-11-30T23:00:00Z` (8,016 hourly bars from Binance public `/api/v3/klines` API)
- **Starting Balance:** `100,000.00 USDT`
- **Engine Commit:** `a0e400c3438e29dd0839bca6b081491c097606b2` (`.NET 10.0.405`)
- **Fees & Fills:** Default Bytex Binance spot venue fee schedule and deterministic bar-close fill model.

## Position Sizing & Risk Rules

- **Sizing:** `riskPercent = 1.0%` of the free quote balance per trade (`onlyWhenFlat: true`). The sizing stop wired into `act.order` is `close - atrStopMult x ATR(14)`, the same 2.5xATR distance that `risk.exit` places from the fill, so a full stop-out loses about 1% of the balance before fees. The first entry (2026-01-17) is the exception: the uncapped 1% size exceeded the cash balance, so the order was capped at what the account could buy.
- **Protective Stop (`risk.exit`):** Anchored to entry minus `2.5 × ATR(14)`.
- **Profit Target:** `3.0R` reward-to-risk limit order.
- **Trailing Stop:** Automatically moves stop to breakeven (`0R`) once unrealized profit reaches `+1.2R`.
- **Time Stop:** Closes stalled positions after `72` hourly bars (3 days).
- **Post-Close Cooldown (`risk.cooldown`):** Waits `8` hours after any closed position before allowing a new entry.
- **Daily Loss Circuit Breaker (`risk.dailyLoss`):** Halts new entries if daily realized loss reaches `2,500 USDT` (2.5% of initial equity).

## Reproduce the Run

### 1. Acquire the public Binance ETHUSDT 1h dataset (no API key required)

```bash
python3 - <<'PY'
import urllib.request, json, csv, datetime, hashlib

start_ms = int(datetime.datetime(2026, 1, 1, 0, 0, 0, tzinfo=datetime.timezone.utc).timestamp() * 1000)
end_ms   = int(datetime.datetime(2026, 11, 30, 23, 59, 59, tzinfo=datetime.timezone.utc).timestamp() * 1000)
rows, cur = [], start_ms
while cur <= end_ms:
    url = f"https://api.binance.com/api/v3/klines?symbol=ETHUSDT&interval=1h&startTime={cur}&endTime={end_ms}&limit=1000"
    with urllib.request.urlopen(url, timeout=20) as resp:
        batch = json.loads(resp.read().decode("utf-8"))
    if not batch:
        break
    for k in batch:
        ts = datetime.datetime.fromtimestamp(k[0] / 1000.0, tz=datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        rows.append([ts, k[1], k[2], k[3], k[4], k[5]])
    cur = batch[-1][0] + 3600 * 1000
    if len(batch) < 1000:
        break

with open("binance-ethusdt-1h-2026.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(rows)

print("Bars:", len(rows), "SHA256:", hashlib.sha256(open("binance-ethusdt-1h-2026.csv", "rb").read()).hexdigest())
PY
```

Expected dataset checksum:
- **Rows:** `8016`
- **SHA-256:** `d33445d1e404a66955b4ef573527e189a2822368a896cf32ba1358f699d57a2f`

### 2. Populate the local Bytex Parquet catalog

From the repository root:

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog \
  --file ./binance-ethusdt-1h-2026.csv \
  --kind bars \
  --instrument bx-market:v2/BINANCE/ETHUSDT \
  --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider \
  --timestamp-format iso
```

### 3. Validate the strategy document (same check as CI)

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/profit44-keltner-aroon-pullback/strategy.json
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/profit44-keltner-aroon-pullback/strategy.json --catalog ./catalog
```

Expected output: `Keltner-Aroon Regime Pullback: valid (0 warnings)`.

### 4. Run the deterministic backtest

```bash
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/profit44-keltner-aroon-pullback/backtest.json --output ./reports
```

## Reported Backtest Results (`result.json`)

Over the 11-month window (`2026-01-01` to `2026-11-30`), ETHUSDT spot declined **-44.11%** (`$2,979.81` to `$1,665.49`). The regime filters kept the strategy flat through the major bear drawdowns, taking only 9 selective long setups:

| Metric | Value | Units |
| --- | --- | --- |
| Iterations | 8,016 | 1h bars |
| Total Orders | 28 | orders |
| Closed Positions | 9 (0 open) | positions |
| Starting Balance | 100,000.00 | USDT |
| Final Account Value | 93,873.23 | USDT |
| Net Realized PnL | -6,126.77 (-6.13%) | USDT |
| Total Commissions | 988.04 | USDT |
| Maximum Drawdown | 7,568.81 (7.46%) | USDT |
| Win Rate | 11.11% (1 winner, 8 losers) | % |
| Largest Winner | +1,648.52 | USDT |
| Largest Loser | -1,113.36 | USDT |
| Sharpe Ratio | -1.90 | ratio |
| Benchmark (ETHUSDT Buy & Hold) | -44.11% | % |

Rerunning the backtest produces identical figures across all metrics (`endingBalance`, `totalOrders`, `totalPositions`, `maxDrawdown`, and `trades`).

### Engine 1.0.1 rerun

`result.json` was produced on the pinned commit `a0e400c`. Current upstream `main` (`0cc833d`, Engine 1.0.1) fills candle-close market orders with an adverse half-range estimate, so the same files do not reproduce the pinned figures. On `0cc833d` the same strategy, config and catalog give 28 orders, 9 closed positions, ending balance **93,437.91 USDT** (-6.56%), fees 985.79 USDT, max drawdown 8,004.12 USDT (7.89%), Sharpe -2.21. Entry timestamps are unchanged; fill prices differ.
