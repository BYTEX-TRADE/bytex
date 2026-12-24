# Bollinger-Keltner Squeeze Breakout (ADX Filtered)

## Trading Idea
Captures volatility expansion breakouts after periods of compression ("squeeze release"). A squeeze is detected when the upper Bollinger Band (20, 2.0) compresses inside the upper Keltner Channel (20, 2.0, ATR 14) on the preceding bar (`flow.delay(1)`). When price breaks and closes above the upper Bollinger Band while ADX(14) > 22 and `+DI > -DI`, the strategy enters long.

## Market & Timeframe
- **Market**: Binance Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`)
- **Timeframe**: 1-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`)
- **Starting Balance**: `100,000 USDT` (cash account)

## Entry, Exit & Risk Rules
- **Entry (Long, only when flat)**:
  1. Previous bar was in volatility compression (`BB.upper < KC.upper` delayed 1 bar via `flow.delay`)
  2. Current bar closes above `BB.upper` (`cond.cross` confirmed at `barClose`)
  3. `ADX(14) > 22` and `+DI > -DI`
  4. Risk gates pass: `risk.cooldown` (6 bars after stop-out) and `risk.dailyLoss` (2,000 USDT daily cap)
- **Position Sizing**: `riskPercent = 1.0%` of equity sized against the Bollinger middle band / ATR
- **Exit (`risk.exit`)**:
  - Stop-loss: `3.0 × ATR(14)` below entry
  - Take-profit: `2.5R`
  - Breakeven trail: activated after `+1.0R`
  - Time stop: `240` bars (10 days)

## Reproducible Dataset

- **Source**: Binance Spot public REST API (`/api/v3/klines`, no API key required)
- **Instrument**: `bx-market:v2/BINANCE/BTCUSDT` (BTC/USDT Spot)
- **Candle Series**: `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` (1-hour bars)
- **Window**: `2026-01-01T00:00:00Z` to `2026-03-25T07:00:00Z` (2,000 bars)
- **CSV SHA-256**: `605e66bc16949e6ad036b27ef662b3fd34c48557d181654139b013a985c1f3a9`

### Fetch & Import into Local Parquet Catalog

```bash
python3 - <<'PY'
import urllib.request, json, csv, hashlib, datetime
start_ms = int(datetime.datetime(2026, 1, 1, 0, 0, tzinfo=datetime.timezone.utc).timestamp() * 1000)
rows, cur = [], start_ms
for _ in range(2):
    url = f"https://api.binance.com/api/v3/klines?symbol=BTCUSDT&interval=1h&startTime={cur}&limit=1000"
    with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "bytex-backtest-repro/1.0"}), timeout=20) as r:
        data = json.loads(r.read().decode())
    for k in data:
        ts = datetime.datetime.fromtimestamp(k[0]/1000, tz=datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        rows.append((ts, k[1], k[2], k[3], k[4], k[5]))
    cur = data[-1][0] + 3600_000
with open("binance-btcusdt-1h-2026q1.csv", "w", newline="") as f:
    w = csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"]); w.writerows(rows)
print("sha256:", hashlib.sha256(open("binance-btcusdt-1h-2026q1.csv","rb").read()).hexdigest())
PY

dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file binance-btcusdt-1h-2026q1.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format iso
```

## Validate & Reproduce

```bash
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zonsequence01-ui-bb-kc-squeeze-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zonsequence01-ui-bb-kc-squeeze-breakout/backtest.json --output ./reports
```

## Verified Backtest Results (`result.json`)
- **Period**: `2026-01-01T00:00:00Z` → `2026-03-25T07:00:00Z` (2,000 bars)
- **Orders**: `31` | **Positions**: `10` (9 closed, 1 open) | **Win rate**: `33.3%` (closed positions)
- **Starting Balance**: `100,000.00 USDT` → **Ending Equity**: `104,625.30 USDT` (cash `62,261.38 USDT` plus `0.59729 BTC` still held in the open position)
- **Realized / Total PnL**: `+4,625.30 USDT` (`+4.63%`) | **Total Commissions**: `1,173.03 USDT`
- **Max Drawdown**: `5,186.25 USDT` (`4.92%`) | **Sharpe**: `1.47` | **Sortino**: `2.61` | **Profit Factor**: `2.05`
- **Determinism**: Re-running produces bit-for-bit identical orders, positions, PnL, and equity curve.
