# Supertrend MFI Donchian Breakout (ETH/USDT 1h)

## Trading Idea
Structural Donchian channel breakouts in crypto frequently suffer from low-volume false breaks. This strategy requires three independent confirmations before entering long: (1) bullish `Supertrend(10, 3)` regime, (2) volume-weighted capital inflow via `MFI(14)` inside the `52–82` band (avoiding both weak-volume breaks and overbought blowoffs), and (3) a confirmed bar-close breakout above the 20-bar `Donchian` upper channel (`excludeCurrent: true`).

## Market & Timeframe
- **Instrument:** `bx-market:v2/BINANCE/ETHUSDT` (Binance Spot)
- **Candle Series:** `bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider` (1-hour bars)
- **Backtest Window:** `2025-07-01T00:00:00Z` to `2025-12-31T23:00:00Z` (4,416 hourly bars)
- **Engine Commit:** `9a6856b11a0cf7aad80eb03e0866953200437563`

## Entry & Exit Rules
- **Entry (Long, bar close):**
  1. Trend bias: `Supertrend(10, 3).direction > 0`
  2. Volume-weighted momentum band: `52 < MFI(14) < 82`
  3. Structural breakout: `Close` crosses above `Donchian(20, excludeCurrent=true).upper`
- **Position Sizing:** `riskPercent = 1.0%` of account equity based on stop distance.
- **Risk Controls & Exits:**
  - **Stop Loss:** `Supertrend.value - 0.5 * ATR(14)`
  - **Take Profit:** `3.0R`
  - **Trailing Stop:** Move stop to breakeven after `+1.2R`
  - **Time Stop:** Exit after `96` bars (4 days)
  - **Guards:** `risk.cooldown` (8 bars after any close), `risk.dailyLoss` (2.5% of free balance), `risk.maxPositions` (1)

## Reported Figures (USDT)
- **Starting Balance:** `100,000.00 USDT`
- **Ending Balance:** `116,609.67 USDT` (`+16,609.67 USDT` / `+16.61%`)
- **Fees Paid:** `2,739.05 USDT` (Binance spot taker fees)
- **Orders / Closed Positions:** `117` orders / `35` closed positions (`0` open)
- **Win Rate:** `45.7%` (16 winners, 19 losers)
- **Max Drawdown:** `9,905.35 USDT` (`7.84%`)
- **Sharpe / Sortino / Profit Factor / Expectancy:** `1.72` / `3.25` / `1.68` / `+474.56 USDT`

## Reproduce the Run
1. Download the public Binance 1h klines (`2025-07-01T00:00:00Z` to `2025-12-31T23:59:59Z`):
```sh
python3 - <<'PY'
import urllib.request, json, csv, datetime, hashlib
start_ms = int(datetime.datetime(2025,7,1,tzinfo=datetime.timezone.utc).timestamp()*1000)
end_ms = int(datetime.datetime(2025,12,31,23,59,59,tzinfo=datetime.timezone.utc).timestamp()*1000)
rows, cur = [], start_ms
while cur < end_ms:
    url = f"https://data-api.binance.vision/api/v3/klines?symbol=ETHUSDT&interval=1h&startTime={cur}&endTime={end_ms}&limit=1000"
    data = json.loads(urllib.request.urlopen(url, timeout=20).read().decode())
    if not data: break
    for k in data:
        ts = datetime.datetime.fromtimestamp(k[0]/1000, tz=datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        rows.append((ts, k[1], k[2], k[3], k[4], k[5]))
    cur = data[-1][0] + 3600*1000
    if len(data) < 1000: break
with open("ethusdt-1h-2025H2.csv", "w", newline="") as f:
    w = csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"]); w.writerows(rows)
print("rows:", len(rows), "sha256:", hashlib.sha256(open("ethusdt-1h-2025H2.csv","rb").read()).hexdigest())
PY
```
Expected SHA-256: `6ac2eda1e55f491f1bb1fcd96fa684e394821da63788d90280e1bfdde29845b8` (4,416 rows).

2. Populate the local Parquet catalog:
```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ethusdt-1h-2025H2.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider
```

3. Validate the strategy document and run the backtest from the repository root:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/idlewonder-supertrend-mfi-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/idlewonder-supertrend-mfi-breakout/backtest.json --output ./reports
```
