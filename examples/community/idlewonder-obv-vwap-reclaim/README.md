# Rolling-VWAP Reclaim with OBV Accumulation Confirmation (ETH/USDT 1h)

## Trading idea
A reclaim of the 50-bar rolling VWAP after a dip is only acted on when volume confirms it: on-balance volume must have risen over the last 12 bars (accumulation), and price must sit above EMA(200). The stop hangs below the lower VWAP band (k=2) minus 0.5 ATR, so it adapts to volume-weighted dispersion.

## Market and timeframe
- **Instrument:** bx-market:v2/BINANCE/ETHUSDT (Binance Spot)
- **Candles:** bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider (1-hour bars)
- **Window:** 2025-07-01T00:00:00Z to 2025-12-31T23:00:00Z (4,416 hourly bars)
- **Engine commit:** 0cc833d (BYTEX-TRADE/bytex main)
- **Format:** JSON strategy document v2 (strategy.json), no plugins required

## Entry, exit and risk rules
- **Entry (long, bar close):** close crosses above rolling VWAP(50), slope(OBV, 12) > 0, close > EMA(200), risk guards OK.
- **Stop:** VWAP lower band (k=2) - 0.5 x ATR(14).
- **Target:** 2R; stop moves to breakeven after +1R.
- **Time stop:** 48 bars.
- **Guards:** cooldown 12 bars after any close, daily loss cap 2%, max 1 position.
- **Sizing:** riskPercent = 1% of equity measured against the stop distance.

All thresholds are exposed as document parameters (see parameters in strategy.json).

## Reported figures (USDT, cash account, starting balance 100,000 USDT, Engine default Binance spot fees and fills)
| Metric | Value |
| --- | --- |
| Orders / closed positions | 146 / 48 (0 open) |
| Win rate | 37.5% (18 winners, 30 losers) |
| Ending balance | 97,642.0668011 USDT |
| PnL | -2,357.9331989 (-2.36%) USDT |
| Fees paid | 8,543.5483989 USDT |
| Max drawdown | 14,308.64108044 (12.88%) USDT |
| Sharpe / Sortino / Profit factor | -0.18 / -0.26 / 0.94 |

These are the unedited figures from result.json; no parameter was fitted to this window beyond one sanity iteration of stop placement.

## Reproduce the run
1. Download public Binance 1h klines for ETHUSDT, 2025-07-01T00:00:00Z to 2025-12-31T23:59:59Z, from https://data-api.binance.vision/api/v3/klines?symbol=ETHUSDT&interval=1h (paginate with startTime, limit=1000) into ethusdt-1h-2025H2.csv with header timestamp,open,high,low,close,volume (ISO-8601 UTC timestamps). Expected: 4,416 rows, SHA-256 6ac2eda1e55f491f1bb1fcd96fa684e394821da63788d90280e1bfdde29845b8.

2. Build the local catalog:
~~~sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file ethusdt-1h-2025H2.csv --kind bars --instrument bx-market:v2/BINANCE/ETHUSDT --candle-series bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider
~~~

3. Validate and backtest from the repository root:
~~~sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/idlewonder-obv-vwap-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/idlewonder-obv-vwap-reclaim/backtest.json --output ./reports
~~~
Validation reports valid (0 warnings). The run writes reports/idlewonder-obv-vwap-reclaim-ethusdt-1h-2025h2/result.json, which matches the submitted result.json.
