# Squeeze trend release

A long-only volatility-expansion strategy for BTC/USDT on one-hour bars. It
waits for a Bollinger-inside-Keltner squeeze (Bollinger Bands 20×2 entirely
inside Keltner Channels 20×1.5, ATR period 10) to persist for six bars, then
buys the first close that crosses above the upper Bollinger band — but only
while price is above the 200-bar EMA and ADX(14) is above 25, so releases
against the prevailing trend or in a directionless market are skipped.

## Risk rules

- Position size risks 0.5% of balance (`riskPercent`), capped at 25% of the
  free quote balance.
- Stop anchored at the Bollinger middle band minus 0.5×ATR(14); target 1.5R;
  stop trails to breakeven after 1R; time stop after 240 bars (10 days).
- One position at a time (`onlyWhenFlat`), repeat enabled.

## Backtest

Engine commit `a0e400c3438e29dd0839bca6b081491c097606b2`. Market data:
Binance spot BTCUSDT one-hour klines, 2025-01-01 to 2026-12-16 UTC
(17,137 bars), fetched from the public `data-api.binance.vision` klines
endpoint and imported into a local catalog as
`bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider` with the SIM instrument
definition from the CLI tests (0.10% maker/taker fees). The CSV used here
has SHA-256
`c966bac33d244b7d847fa51742e0c288d506ec2a74c75e6e39d0dbf165ab9717`.
Starting balance 100,000 USDT, no starting BTC.

Reproduce from the repository root:

```sh
# fetch BTCUSDT 1h klines from data-api.binance.vision into btcusdt-1h.csv
# (columns timestamp,open,high,low,close,volume; unix_ms timestamps)
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv -p ./catalog -f btcusdt-1h.csv -k bars \
  -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/mbolang30-squeeze-trend-release/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/mbolang30-squeeze-trend-release/backtest.json --output ./reports
```

`instrument.json` is the SIM BTCUSDT definition used by
`tests/Bytex.Cli.Tests/CatalogAndBacktestCommandTests.cs`.

## Result (result.json)

Figures a reviewer can check, in USDT: 13 closed positions (7 winners,
6 losers, win rate 53.8%), ending balance 100,127.53 USDT from 100,000,
realized PnL +127.53, commissions 631.04, maximum drawdown 1,439.91
(1.42%), profit factor 1.05.

Honest reading: the edge over this window is thin — the filters trade rarely
and mostly keep the strategy out of chop; commissions are five times the net
PnL. The submission is the reproducible setup and risk framing, not a claim
of a strong alpha.
