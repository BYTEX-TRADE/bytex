# LinReg R² Regime-Gated Z-Score Mean Reversion

## Trading Idea
Mean-reversion strategies frequently suffer large drawdowns when they buy oversold readings during strong directional trends. This strategy uses `ind.linreg(30)` R-squared (`rSquared < 0.25`) as a statistical regime gate so entries occur only in non-trending / mean-reverting conditions, then buys downside price stretches (`Z-Score(40) < -1.2` confirmed by `RSI(14) < 45`) only after price has started to turn up (the close is higher than it was two bars earlier), so it does not buy while price is still falling.

## Market & Timeframe
- **Market**: Binance Spot `BTCUSDT` (`bx-market:v2/BINANCE/BTCUSDT`)
- **Timeframe**: 1-hour bars (`bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider`)
- **Starting Balance**: `100,000 USDT` (cash account)

## Entry, Exit & Risk Rules
- **Entry (Long, only when flat)**:
  1. Non-trending regime: `LinearRegression(30).rSquared < 0.25`
  2. Statistical stretch: `ZScore(40, close) < -1.2` and `RSI(14) < 45`
  3. Turn-up confirmation: `ind.slope(close, lookback 2) > 0`
  4. Risk gates pass: `risk.cooldown` (8 bars after any close) and `risk.dailyLoss` (2,000 USDT daily cap)
- **Position Sizing**: `riskPercent = 1.0%` of equity against 20-bar structural range low (`level.range`)
- **Exits**:
  - Signal exit: `act.close` when `ZScore(40) > 0` (reversion to rolling mean)
  - Protective exit (`risk.exit`): `2.2 × ATR(14)` stop-loss, `2.0R` target, and `48`-bar time stop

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zonsequence01-ui-linreg-zscore-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zonsequence01-ui-linreg-zscore-reversion/backtest.json --output ./reports
```

## Verified Backtest Results (`result.json`)
- **Period**: `2026-01-01T00:00:00Z` → `2026-03-25T07:00:00Z` (2,000 bars)
- **Orders**: `34` | **Positions**: `9` (9 closed, 0 open) | **Win rate**: `66.7%`
- **Starting Balance**: `100,000.00 USDT` → **Ending Balance**: `101,517.10 USDT`
- **Realized / Total PnL**: `+1,517.10 USDT` (`+1.52%`) | **Total Commissions**: `1,729.50 USDT`
- **Max Drawdown**: `2,855.44 USDT` (`2.86%`) | **Sharpe**: `0.84` | **Sortino**: `1.13` | **Profit Factor**: `1.41`
- **Determinism**: Re-running produces bit-for-bit identical orders, positions, PnL, and equity curve.
