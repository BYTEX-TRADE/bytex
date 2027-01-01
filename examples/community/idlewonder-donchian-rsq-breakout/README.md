# Donchian Breakout with R-Squared Trend-Quality Filter (BTC/USDT 1h)

## Trading idea
Classic Donchian breakouts fail most often in choppy, directionless tape. This entry adds a *trend-quality* gate: a 100-bar linear regression must have a positive slope **and** an R-squared above 0.35, i.e. price is moving in an orderly line rather than whipsawing. Winners are not capped; after +1R the stop becomes a 3-ATR chandelier-style trail so trends can run.

## Market and timeframe
- **Instrument:** bx-market:v2/BINANCE/BTCUSDT (Binance Spot)
- **Candles:** bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider (1-hour bars)
- **Window:** 2025-07-01T00:00:00Z to 2025-12-31T23:00:00Z (4,416 hourly bars)
- **Engine commit:** 0cc833d (BYTEX-TRADE/bytex main)
- **Format:** JSON strategy document v2 (strategy.json), no plugins required

## Entry, exit and risk rules
- **Entry (long, bar close):** close crosses above the prior 55-bar Donchian upper band (excludeCurrent), linreg(100).slope > 0, linreg(100).rSquared > 0.35, risk guards OK.
- **Stop:** prior 20-bar Donchian lower band - 0.5 x ATR(14).
- **Target:** none (trend-following).
- **Trail:** after +1R, ATR trail at 3 x ATR(14).
- **Guards:** cooldown 4 bars after any close, daily loss cap 2% of balance, max 1 position.
- **Sizing:** riskPercent = 1% of equity measured against the stop distance.

All thresholds are exposed as document parameters (see parameters in strategy.json).

## Reported figures (USDT, cash account, starting balance 100,000 USDT, Engine default Binance spot fees and fills)
| Metric | Value |
| --- | --- |
| Orders / closed positions | 22 / 11 (0 open) |
| Win rate | 45.5% (5 winners, 6 losers) |
| Ending balance | 102,189.59846232 USDT |
| PnL | 2,189.59846232 (2.19%) USDT |
| Fees paid | 996.27708028 USDT |
| Max drawdown | 4,558.39104191 (4.27%) USDT |
| Sharpe / Sortino / Profit factor | 0.62 / 0.98 / 1.29 |

These are the unedited figures from result.json; no parameter was fitted to this window beyond one sanity iteration of stop placement.

## Reproduce the run
1. Download public Binance 1h klines for BTCUSDT, 2025-07-01T00:00:00Z to 2025-12-31T23:59:59Z, from https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1h (paginate with startTime, limit=1000) into btcusdt-1h-2025H2.csv with header timestamp,open,high,low,close,volume (ISO-8601 UTC timestamps). Expected: 4,416 rows, SHA-256 ba0e6760402e6966f00ad0327c6ae31ad3791191fac497bfabb784d4b18cd790.

2. Build the local catalog:
~~~sh
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h-2025H2.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider
~~~

3. Validate and backtest from the repository root:
~~~sh
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/idlewonder-donchian-rsq-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/idlewonder-donchian-rsq-breakout/backtest.json --output ./reports
~~~
Validation reports valid (0 warnings). The run writes reports/idlewonder-donchian-rsq-breakout-btcusdt-1h-2025h2/result.json, which matches the submitted result.json.
