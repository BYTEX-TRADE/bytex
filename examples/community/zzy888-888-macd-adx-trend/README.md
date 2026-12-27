# MACD cross with ADX trend gate

Long-only trend following on BTCUSDT, 1-hour bars. The idea is to take MACD
momentum signals only when the market is actually trending, because MACD
crosses in sideways chop mostly pay fees.

## Rules
- **Entry:** MACD(12,26,9) line crosses above its signal line at bar close,
  **and** ADX(14) >= 25, **and** close above EMA(100). One position at a time.
- **Sizing:** 25% of balance per entry (`percentOfBalance`).
- **Exit:** stop 2 ATR(14) below entry, target 2R, trail to breakeven after
  1R, 72-bar (3-day) time stop.

## Reproduce
Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
Data is synthetic (see `generate-data.py`: regime-switching random walk,
seed 20261227, 20,000 hourly bars from 2025-01-01, start price 50,000);
it only proves the document runs and the risk rules behave — not market
data, not a profit claim.

```sh
python3 examples/community/zzy888-888-macd-adx-trend/generate-data.py btcusdt-1h-synthetic.csv
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 5000
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h-synthetic.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/zzy888-888-macd-adx-trend/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/zzy888-888-macd-adx-trend/backtest.json
```

Backtest config: SIM BTCUSDT 1h bars, 100,000 USDT starting balance,
instrument fees 0.1% maker/taker (sample instrument). Note the document
needs `minute/60` bars in the catalog: feeding only the sample catalog's
`minute/1` bars produces zero orders (no automatic aggregation), which is
why the CSV import step above exists.

`documents validate` result: **valid (0 warnings)**.

## Engine result (result.json)
- Orders 285, positions 95 (all closed), fills 190, win rate 38.9%
- Final account value **105,417.01 USDT** (start 100,000, +5.42%)
- Max drawdown **6,864.39 USDT** (6.22%), fees 5,035.28 USDT
- Sharpe 0.60, profit factor 1.28

AI assistance was used to draft this document and the data generator;
validation and backtest figures are real engine output.
