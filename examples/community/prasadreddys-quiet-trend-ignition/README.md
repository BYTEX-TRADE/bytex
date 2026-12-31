# Quiet trend ignition

Long-only community strategy for BTCUSDT on 60-minute bars, as an Engine v2
strategy document (`strategy.json`). No C# needed.

## Idea

Most breakouts fail because they fire into a flat or falling trend, or after
momentum is already stretched. This strategy only takes a short-range
breakout when the trend is already up and momentum is warm but not hot:

- Trend: EMA(20) above EMA(50).
- Momentum: RSI(14) strictly between 50 and 65. Below 50 there is no push;
  above 65 the move is crowded and the stop distance grows.
- Trigger: close crosses above the high of the prior 12 bars, current bar
  excluded so a bar cannot move its own trigger.

## Risk rules

- Stop: prior 12-bar low minus 0.5 x ATR(14).
- Target: 2.5R, where R is entry minus stop.
- Time stop: 72 bars. No trailing stop.
- Sizing: risk 0.75% of balance to the stop, notional capped at 25% of
  balance. One position at a time (`onlyWhenFlat`).

## Reproduce

From the repository root, with this directory at
`examples/community/prasadreddys-quiet-trend-ignition/`.
The dataset is synthetic and fully reproducible: `generate_dataset.py`
in this directory (regime-switching geometric random walk, seed
20261227, 20,000 hourly bars from unix_ms 1700000000000, start price
50000.00, volume 1, prices at 2 decimals, CRLF) writes a CSV whose
sha256 is
`0adfa917856f92d2ce459d17dfe74b8ca6294c6e2f3bc7b1f0c2ac3aef044730`.
`instrument.json` in this directory is the SIM BTCUSDT instrument
definition used for the catalog (maker and taker fee 0.001 each).

```sh
python3 examples/community/prasadreddys-quiet-trend-ignition/generate_dataset.py bars-60m.csv
sha256sum bars-60m.csv
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file examples/community/prasadreddys-quiet-trend-ignition/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file bars-60m.csv --kind bars --instrument bx-market:v2/SIM/BTCUSDT --candle-series bx-candle:v2/SIM/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/prasadreddys-quiet-trend-ignition/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/prasadreddys-quiet-trend-ignition/backtest.json --output ./reports
```

The config expects that catalog at `./catalog` and uses 100,000 USDT
starting balance. Period covered: 2023-11-14T22:13:20Z to
2026-02-25T05:13:20Z. Reviewer check figures from `result.json`:
429 orders, 124 positions (123 closed, 1 open), ending USDT cash
93,667.11 plus 0.57613 BTC open, max drawdown 8,589.37 USDT (8.13%).

## Engine result (synthetic data, run 27 Dec 2026)

Engine commit 0cc833dadc17d5e616a2109f1c7f184541184ab8, .NET 10.0.405.
Catalog: synthetic seed 20261227, 20,000 hourly SIM BTCUSDT bars,
sha256 0adfa917856f92d2ce459d17dfe74b8ca6294c6e2f3bc7b1f0c2ac3aef044730.
Validate: `Quiet trend ignition: valid (0 warnings)`.
Backtest run twice, exit 0 both, all figures identical:
20,000 iterations, 429 orders, 124 positions (123 closed, 1 open),
win rate 49.6%, PnL +4,495.23 USDT (+4.50%), fees 6,123.35 USDT,
max drawdown 8,589.37 USDT (8.13%), Sharpe 0.31, profit factor 1.16.
Full output in `result.json`. Synthetic data only; this checks the
logic end to end and is not a profitability claim.

## Cross-check figures (Python mirror, synthetic data)

An independent Python mirror of these rules (seed 20261227, 20,000 synthetic
60-minute bars, 0.10% fee and 5 bps slippage per side, stop checked before
target) produced: 136 trades, 46.32% win rate, +4.90% net, profit factor
1.13, max drawdown 11,691.11 USDT (mark-to-market) on 100,000 USDT.
Neighbouring parameters mostly stay positive, but RSI cap 60
and EMA 12/34 flip negative, so treat the settings as fragile.

AI assistance was used to draft this strategy, mirror and README.
The engine validation and backtest above were actually run locally
on 27 Dec 2026, twice, with identical figures.
