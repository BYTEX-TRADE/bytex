# Bollinger lower-band reclaim with stochastic turn

Long-only mean reversion on BTCUSDT, 1-hour bars, for ranging markets. It
does not catch the fall: it waits for price to stretch below the lower
Bollinger band and close back above it, and only buys when momentum is
already turning up and the market is not in a strong trend.

## Rules
- **Entry:** close crosses back above the lower Bollinger band (20, 1.5σ),
  **and** stochastic %K(14) crosses above %D(3) while %K < 20, **and**
  ADX(14) < 25. One position at a time.
- **Sizing:** 25% of balance per entry (`percentOfBalance`).
- **Exit:** target at the Bollinger middle band, stop 1.5 ATR(14) below
  entry, 48-bar (2-day) time stop.

## Reproduce
Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
Data is synthetic (see `generate-data.py`: regime-switching random walk,
seed 20261227, 20,000 hourly bars from 2025-01-01, start price 50,000);
it only proves the document runs and the risk rules behave — not market
data, not a profit claim.

```sh
python3 examples/community/zzy888-888-bollinger-stoch-reclaim/generate-data.py btcusdt-1h-synthetic.csv
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h-synthetic.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zzy888-888-bollinger-stoch-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zzy888-888-bollinger-stoch-reclaim/backtest.json
```

Backtest config: SIM BTCUSDT 1h bars, 100,000 USDT starting balance,
instrument fees 0.1% maker/taker (sample instrument). Note the document
needs `minute/60` bars in the catalog: feeding only the sample catalog's
`minute/1` bars produces zero orders (no automatic aggregation), which is
why the CSV import step above exists.

`documents validate` result: **valid (0 warnings)**.

## Engine result (result.json)
- Orders 141, positions 47 (all closed), fills 94, win rate 55.3%
- Final account value **97,685.66 USDT** (start 100,000, -2.31%)
- Max drawdown **2,714.61 USDT** (2.71%), fees 2,319.11 USDT
- Sharpe -0.60, profit factor 0.68

Honest note: on this synthetic data the strategy loses money after fees
(a Python rehearsal and a small parameter sweep were also negative in
every cell). The submission case rests on the reproducible document and
the risk rules, not on a profit claim.

AI assistance was used to draft this document and the data generator;
validation and backtest figures are real engine output.
