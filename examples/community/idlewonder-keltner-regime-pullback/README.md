# Keltner Regime-Filtered Pullback (BTC/USDT 1h)

## Trading Idea
Mean-reversion pullbacks inside an active uptrend avoid chasing extended breakouts while staying aligned with the dominant trend. This strategy waits for price to dip below the lower Keltner band and enter long only when price reclaims the band on a bar close while the macro trend (`Close > EMA(100)`) and trend-strength regime (`ADX(14) > 18`) remain intact.

## Market & Timeframe
- **Instrument:** `bx-market:v2/BINANCE/BTCUSDT` (Binance Spot)
- **Candle Series:** `bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider` (1-hour bars)
- **Backtest Window:** `2025-07-01T00:00:00Z` to `2025-12-31T23:00:00Z` (4,416 hourly bars)
- **Engine Commit:** `9a6856b11a0cf7aad80eb03e0866953200437563`

## Entry & Exit Rules
- **Entry (Long, bar close):**
  1. Macro trend filter: `Close > EMA(100)`
  2. Active regime filter: `ADX(14) > 18`
  3. Pullback reclaim: `Close` crosses above `Keltner(20, k=1.2, atrPeriod=14).lower`
  4. Momentum guard: `RSI(14) < 60`
- **Position Sizing:** `riskPercent = 1.0%` of account equity based on stop distance.
- **Risk Controls & Exits:**
  - **Stop Loss:** `Keltner.lower - 1.25 * ATR(14)`
  - **Take Profit:** `2.5R`
  - **Trailing Stop:** Move stop to breakeven after `+1.0R`
  - **Time Stop:** Exit after `72` bars (3 days) if neither stop nor target is hit
  - **Guards:** `risk.cooldown` (6 bars after any close), `risk.dailyLoss` (2% of free balance), `risk.maxPositions` (1)

## Reported Figures (USDT)
- **Starting Balance:** `100,000.00 USDT`
- **Ending Balance:** `95,599.43 USDT` (`-4,400.57 USDT` / `-4.40%`)
- **Fees Paid:** `2,931.11 USDT` (Binance spot taker fees)
- **Orders / Closed Positions:** `46` orders / `15` closed positions (`0` open)
- **Win Rate:** `33.3%` (5 winners, 10 losers)
- **Max Drawdown:** `5,036.96 USDT` (`5.03%`)
- **Sharpe / Sortino / Profit Factor:** `-1.03` / `-1.29` / `0.60`

## Reproduce the Run
1. Download the public Binance 1h klines (`2025-07-01T00:00:00Z` to `2025-12-31T23:59:59Z`):
```sh
python3 - <<'PY'
import urllib.request, json, csv, datetime, hashlib
start_ms = int(datetime.datetime(2025,7,1,tzinfo=datetime.timezone.utc).timestamp()*1000)
end_ms = int(datetime.datetime(2025,12,31,23,59,59,tzinfo=datetime.timezone.utc).timestamp()*1000)
rows, cur = [], start_ms
while cur < end_ms:
    url = f"https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1h&startTime={cur}&endTime={end_ms}&limit=1000"
    data = json.loads(urllib.request.urlopen(url, timeout=20).read().decode())
    if not data: break
    for k in data:
        ts = datetime.datetime.fromtimestamp(k[0]/1000, tz=datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        rows.append((ts, k[1], k[2], k[3], k[4], k[5]))
    cur = data[-1][0] + 3600*1000
    if len(data) < 1000: break
with open("btcusdt-1h-2025H2.csv", "w", newline="") as f:
    w = csv.writer(f); w.writerow(["timestamp","open","high","low","close","volume"]); w.writerows(rows)
print("rows:", len(rows), "sha256:", hashlib.sha256(open("btcusdt-1h-2025H2.csv","rb").read()).hexdigest())
PY
```
Expected SHA-256: `ba0e6760402e6966f00ad0327c6ae31ad3791191fac497bfabb784d4b18cd790` (4,416 rows).

2. Populate the local Parquet catalog:
```sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h-2025H2.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider
```

3. Validate the strategy document and run the backtest from the repository root:
```sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/idlewonder-keltner-regime-pullback/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/idlewonder-keltner-regime-pullback/backtest.json --output ./reports
```
