# Trend ADX Regime Filter (`bujiancheng-trend-adx-filter`)

## Trading Idea
Plain EMA crossover strategies suffer from whipsaw losses and fee drag during sideways consolidation. **Trend ADX Regime Filter** gates long entries by requiring both:
1. **Momentum crossover:** `EMA(13)` crosses above `EMA(34)` on bar close, **and**
2. **Trend regime confirmation:** `ADX(14) > 22` (filtering out low-trend choppy regimes).

## Market & Timeframe
- **Instrument:** `bx-market:v2/OKX/BTC-USDT` (OKX Spot)
- **Timeframe:** 1-minute bars (`bx-candle:v2/OKX/BTC-USDT/minute/1/last/provider`)

## Risk & Exit Rules
- **Position sizing:** `0.75%` equity risk per trade (`riskPercent`) anchored to the 20-bar structural range low (`level.range`, `excludeCurrent: true`).
- **Stop-loss:** 20-bar range low minus `2.0 × ATR(14)`.
- **Take-profit:** `2.5R` limit target.
- **Trailing stop:** Moves stop to breakeven (`0R`) once price reaches `+1.0R`.
- **Time stop:** Exits after `240` bars (4 hours) if neither stop nor target is hit.

## Reported Backtest Figures (`result.json`)
- **Period:** `2025-01-01T00:00:00Z` to `2025-01-03T01:59:00Z` (3,000 1m bars, deterministic seed `42`)
- **Starting Balances:** `100,000.00 USDT`, `1.00 BTC`
- **Orders / Positions:** `9` orders, `3` closed positions (`0` open)
- **Win Rate:** `66.7%` (2 winners, 1 loser)
- **Ending Account Value (USDT):** `102,353.84433056 USDT` (`+2,353.84 USDT` / `+2.35%`, fees `561.15 USDT`)
- **Maximum Drawdown:** `1,082.95141376 USDT` (`1.08%`)
- **Profit Factor:** `13.08` | **Sharpe:** `8.23`

## How to Reproduce
Run from the repository root (`dotnet` 10.0):

1. Generate the deterministic 3,000-bar dataset (seed `42`):
```bash
python3 -c '
import math, random, datetime
random.seed(42)
price = 60000.0
start = datetime.datetime(2025, 1, 1, 0, 0, 0, tzinfo=datetime.timezone.utc)
with open("/tmp/okx_btcusdt_1m_seed42.csv", "w") as f:
    f.write("timestamp,open,high,low,close,volume\n")
    for i in range(3000):
        regime = 14.0 * math.sin(i / 220.0)
        drift = regime + random.gauss(0, 38.0)
        o = price
        c = max(1000.0, o + drift)
        h = max(o, c) + abs(random.gauss(0, 22.0))
        l = min(o, c) - abs(random.gauss(0, 22.0))
        v = round(random.uniform(1.5, 25.0), 4)
        ts = (start + datetime.timedelta(minutes=i)).strftime("%Y-%m-%dT%H:%M:%SZ")
        f.write(f"{ts},{o:.2f},{h:.2f},{l:.2f},{c:.2f},{v}\n")
        price = c
'
```

2. Populate the local catalog and validate the strategy document:
```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue OKX
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file /tmp/okx_btcusdt_1m_seed42.csv --kind bars --instrument bx-market:v2/OKX/BTC-USDT --candle-series bx-candle:v2/OKX/BTC-USDT/minute/1/last/provider
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/bujiancheng-trend-adx-filter/strategy.json --catalog ./catalog
```

3. Run the backtest:
```bash
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/bujiancheng-trend-adx-filter/backtest.json --output ./reports
```
