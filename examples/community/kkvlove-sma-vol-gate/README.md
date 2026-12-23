# SMA trend shell with a fixed volatility gate (kkvlove)

Long-only daily trend following on BTC/USDT: hold while the 3-day SMA is
above the 10-day SMA, but only enter when recent volatility is calm, and
cut the position on an 8% fixed stop. The idea is drawdown control, not
return maximization: the gate keeps the strategy out of the violent
regimes where a fast/slow crossover whipsaws, at the cost of low exposure
and of missing moves that start in high volatility.

## Rules

- **Market / input:** BTC/USDT spot, daily bars (`day/1`, last price),
  evaluated on bar close. Submitted run uses the SIM venue instrument
  `bx-market:v2/SIM/BTCUSDT` fed with Binance daily bars (below).
- **Entry:** flat, SMA(3) > SMA(10), and realized volatility — population
  stdev of the last 20 daily log returns — at or below the fixed cap
  **1.15%** (`volCap = 0.0115`). Market buy of `tradeSize` (0.1 BTC).
- **Exit:** SMA(3) <= SMA(10), or a close more than **8%** below the entry
  price (`stopPct = 0.08`, fixed from entry, never trailing).
- **Sizing / risk:** fixed 0.1 BTC per position, one position at a time,
  no leverage, no shorting, no holding-period cap. Starting balances
  100,000 USDT / 0 BTC; SIM instrument fees are 0.1% maker/taker.
- **Known limitation, stated honestly:** the fixed 1.15% cap is strict.
  In diagnostics it produced **zero trades on ETH**; an adaptive
  percentile gate was evaluated and rejected for this submission (much
  larger drawdown, fragile across data sources). Headline figures here
  are BTC only and rest on 9 closed trades — small-sample fragile.

## Data

Binance public daily klines for BTCUSDT, 2020-01-01 to 2026-10-03 UTC
(2,468 bars), fetched from the public market-data endpoint
`https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1d`
in 1,000-bar pages. The CSV used for the submitted run
(`timestamp,open,high,low,close,volume`, unix-ms timestamps) has
SHA-256 `6a8c7c75d0a3d5106c0ba7ef97a998624b2d99e97b7d45cc5615dc08c2cbb11c`.
Engine commit: `a0e400c3438e29dd0839bca6b081491c097606b2`.

## Reproduce

From the repository root (needs the .NET 10 SDK):

```sh
# 1. Build the CLI, the examples (for the SIM instrument) and this strategy
dotnet build src/Bytex.Cli -c Release
dotnet build examples/Bytex.Examples -c Release
dotnet build examples/community/kkvlove-sma-vol-gate -c Release

# 2. Fetch BTC/USDT daily bars (repeat with startTime advanced by 1000 days
#    until 2026-10-03; concatenate into btc-usdt-1d.csv with the header
#    timestamp,open,high,low,close,volume)
curl "https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1d&startTime=1577836800000&limit=1000"

# 3. Prepare the catalog: SIM instrument, then import the daily bars
dotnet examples/Bytex.Examples/bin/Release/net10.0/Bytex.Examples.dll write-sample-catalog ./catalog 1
dotnet run --project src/Bytex.Cli -c Release --no-build -- catalog import-csv \
  -p ./catalog -f btc-usdt-1d.csv -k bars -i bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/day/1/last/provider \
  --timestamp-format unix_ms

# 4. Run the backtest with this strategy as a plugin
mkdir -p plugins
cp examples/community/kkvlove-sma-vol-gate/bin/Release/net10.0/Kkvlove.SmaVolGate.dll plugins/
dotnet run --project src/Bytex.Cli -c Release --no-build -- --plugins ./plugins \
  backtest --config examples/community/kkvlove-sma-vol-gate/backtest.json --output ./reports
```

The Engine writes `reports/kkvlove-sma-vol-gate/result.json`; the copy in
this directory is that file from the submitted run.

## Reported figures (check these in `result.json`, currency USDT)

- Iterations 2,468 bars; orders 18; positions 9 (9 closed, 0 open).
- Ending balance **102,103.29 USDT** from 100,000 USDT start
  (realized PnL +2,103.29 USDT, commissions 101.67 USDT).
- Max drawdown **938.85 USDT (0.92%)**; win rate 44.4% (4 winners,
  5 losers); profit factor 5.81; Sharpe 0.54.

Fixed 0.1 BTC sizing means the percentage return is not comparable to a
fully-invested equity curve; the same rules at full-equity sizing in the
author's offline model returned more with roughly ten times the drawdown.
