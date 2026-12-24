# Ichimoku Cloud + CMO Impulse & Parabolic SAR Trail

## Trading Idea
Combines macro trend structure with momentum confirmation and an adaptive trend-flip exit. Enters long only when price is above the current Ichimoku Cloud (`close > cloudTop`), Tenkan-sen is above Kijun-sen (`conversion > base`), Chande Momentum Oscillator (`CMO(14) > +20`) shows bullish impulse, and Parabolic SAR (`0.02, 0.2`) is bullish. Exits on Parabolic SAR bearish flip or via ATR-based protective brackets.

## Market & Timeframe
- **Market**: Binance Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`)
- **Timeframe**: 1-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`)
- **Starting Balance**: `100,000 USDT` (cash account)

## Entry, Exit & Risk Rules
- **Entry (Long, only when flat)**:
  1. `close > Ichimoku(9,26,52).cloudTop` and `conversion > base`
  2. `CMO(14) > 20`
  3. `ParabolicSAR(0.02, 0.2).direction > 0`
  4. Risk gates pass: `risk.cooldown` (6 bars after stop-out) and `risk.dailyLoss` (2,000 USDT daily cap)
- **Position Sizing**: `riskPercent = 1.0%` of equity against `Ichimoku.cloudBottom` / ATR
- **Exits**:
  - Adaptive trend exit: `act.close` when `ParabolicSAR.direction < 0`
  - Protective exit (`risk.exit`): `2.5 × ATR(14)` stop-loss, `3.0R` target, breakeven trail after `+1.2R`, and `96`-bar time stop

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zonsequence01-ui-ichimoku-cmo-momentum/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zonsequence01-ui-ichimoku-cmo-momentum/backtest.json --output ./reports
```

## Verified Backtest Results (`result.json`)
- **Period**: `2026-01-01T00:00:00Z` → `2026-03-25T07:00:00Z` (2,000 bars, during a ~20% BTC spot drawdown)
- **Orders**: `117` | **Positions**: `31` (30 closed, 1 open) | **Win rate**: `20.0%`
- **Starting Balance**: `100,000.00 USDT` → **Total PnL**: `+4,875.27 USDT` (`+4.88%`, realized `+4,910.40 USDT`, unrealized `-35.13 USDT`)
- **Total Commissions**: `2,955.38 USDT`
- **Max Drawdown**: `3,797.26 USDT` (`3.69%`) | **Sharpe**: `0.97` | **Sortino**: `3.90` | **Profit Factor**: `1.50` | **Expectancy**: `+165.48 USDT`
- **Determinism**: Re-running produces bit-for-bit identical orders, positions, PnL, and equity curve.
