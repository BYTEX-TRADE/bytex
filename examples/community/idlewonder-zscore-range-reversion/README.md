# Z-Score Range Reversion to the Mean (ETH/USDT 1h)

## Trading idea
In quiet, non-trending regimes ETH tends to revert to its rolling mean after 2-sigma stretches. Instead of buying the stretch (falling knife), the strategy waits for close to **reclaim** the lower Bollinger(48, 2) band, i.e. the 48-bar z-score snapping back above -2. ADX(14) < 25 restricts trading to range regimes and a 200-bar z-score above -2.5 blocks crash regimes. The target is the mean itself (Bollinger mid-line), wired as a dynamic target level.

## Market and timeframe
- **Instrument:** bx-market:v2/BINANCE/ETHUSDT (Binance Spot)
- **Candles:** bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider (1-hour bars)
- **Window:** 2025-07-01T00:00:00Z to 2025-12-31T23:00:00Z (4,416 hourly bars)
- **Engine commit:** 0cc833d (BYTEX-TRADE/bytex main)
- **Format:** JSON strategy document v2 (strategy.json), no plugins required

## Entry, exit and risk rules
- **Entry (long, bar close):** close crosses above Bollinger(48, 2).lower, ADX(14) < 25, z-score(close, 200) > -2.5, risk guards OK.
- **Stop:** Bollinger lower band - 1.5 x ATR(14).
- **Target:** Bollinger(48) middle band (dynamic level).
- **Time stop:** 36 bars.
- **Guards:** cooldown 12 bars after any close, daily loss cap 2%, max 1 position.
- **Sizing:** riskPercent = 1% of equity measured against the stop distance.

All thresholds are exposed as document parameters (see parameters in strategy.json).

## Reported figures (USDT, cash account, starting balance 100,000 USDT, Engine default Binance spot fees and fills)
| Metric | Value |
| --- | --- |
| Orders / closed positions | 36 / 12 (0 open) |
| Win rate | 33.3% (4 winners, 8 losers) |
| Ending balance | 96,357.16501687 USDT |
| PnL | -3,642.83498313 (-3.64%) USDT |
| Fees paid | 2,144.24044413 USDT |
| Max drawdown | 8,828.40641509 (8.70%) USDT |
| Sharpe / Sortino / Profit factor | -0.71 / -0.88 / 0.58 |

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
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/idlewonder-zscore-range-reversion/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/idlewonder-zscore-range-reversion/backtest.json --output ./reports
~~~
Validation reports valid (0 warnings). The run writes reports/idlewonder-zscore-range-reversion-ethusdt-1h-2025h2/result.json, which matches the submitted result.json.
