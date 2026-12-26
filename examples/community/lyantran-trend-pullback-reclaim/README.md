# Trend pullback reclaim (lyantran)

Long-only 15-minute BTC-USDT strategy. It waits for a pullback inside an established uptrend (21-period EMA above 89-period EMA), then enters only when the 8-period EMA reclaims the 21-period EMA from below, so entries follow resumed momentum rather than chasing the first dip. It exits when the 8-period EMA crosses back below the 21-period EMA, with a 2.5% stop-loss and 6% take-profit as independent risk guards (`risk.exit`, ATR input wired).

## Files

- `strategy.json` - strategy document (schema 2.0)
- `backtest.json` - backtest config (KUCOIN, 100000 USDT starting balance)
- `result.json` - validation output, backtest output tail, and scalar summary fields extracted from the generated reports

## Reproduce

```bash
# 1. Fetch KuCoin BTC-USDT 15m candles for 2026-01-01 to 2026-12-25 UTC
#    from https://api.kucoin.com/api/v1/market/candles?type=15min&symbol=BTC-USDT
#    and write timestamp,open,high,low,close,volume CSV.
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/lyantran-trend-pullback-reclaim/strategy.json
cd examples/community/lyantran-trend-pullback-reclaim
dotnet run --project ../../../src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue KUCOIN
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv --path ./catalog --file /tmp/btcusdt-15m.csv --kind bars --instrument bx-market:v2/KUCOIN/BTC-USDT --candle-series bx-candle:v2/KUCOIN/BTC-USDT/minute/15/last/provider
dotnet run --project ../../../src/Bytex.Cli -- backtest --config backtest.json
```

## Result

See `result.json` for the exact validation and backtest output from the run that produced this submission. Past backtest performance does not guarantee future results; this is not financial advice.
