# Trend pullback reclaim — Bytex community strategy

Long-only pullback entry inside an established uptrend on BTCUSDT hourly bars.
This is an original entry for the Bytex Open-Source Trading Engine Hackathon
(community strategy track). It is not a parameter tweak of the shipped
examples: no Donchian breakout (breakout-retest), no support bounce, no plain
EMA cross — entry needs trend context, a reclaim event and an RSI stretch cap
together.

## Trading idea

Pullbacks inside uptrends often end with price reclaiming a fast average.
Buying every dip catches falling knives; buying breakouts pays up. This
strategy waits for three things on the same bar close:

1. **Trend filter** — close above EMA(100): only long pullbacks in an uptrend.
2. **Reclaim trigger** — close crosses back above EMA(20) (`cond.cross`,
   `confirm: barClose`): the pullback has actually turned, not just slowed.
3. **Stretch cap** — RSI(14) below 65 at entry: skip entries that already ran.

## Rules

| Item | Value (parameter) |
|---|---|
| Market / timeframe | BTCUSDT, 60-minute candles (`bx-market:v2/BINANCE/BTCUSDT`) |
| Entry | All three conditions above on one bar close, market buy, only when flat |
| Sizing | 20% of balance per position (`percentOfBalance`), one position at a time |
| Stop | 2% below fill (`risk.exit`, percent anchor) |
| Target | 4% above fill (2:1 reward-to-risk) |
| Time stop | 120 bars (5 days) |
| Repeat | Yes; phases return to entry after the position closes |

All numbers are document parameters (`fastPeriod`, `slowPeriod`, `rsiPeriod`,
`rsiCap`, `sizePercent`, `stopPercent`, `targetPercent`, `timeStopBars`) and
can be swept without editing the graph.

## Files

- `strategy.json` — engine version 2.0 strategy document.
- `backtest.json` — engine backtest configuration (simulated BINANCE venue,
  100,000 USDT, local catalog at `./catalog`, hourly BTCUSDT series).
- `result.json` — the Engine's JSON result from the run reported below.
- `sim.py` / `sim-result.json` — deterministic local Python simulator and its
  output. **This is not the Bytex engine** (see honesty note below).

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405.
Data: Binance public archive monthly spot klines BTCUSDT 1h, Jan–Dec 2025
(8,760 bars, 2025-01-01 00:00 UTC to 2025-12-31 23:00 UTC), from
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`
(each zip verified against its published SHA-256 CHECKSUM). Merged CSV
(timestamp converted µs→ms, first 6 columns) SHA-256:
`bd46232e5e683219230c697615baef59c18f34089ddba5a2bc34da47eb07e1bb`.
Instrument: spot BTCUSDT, price increment 0.01, size increment 0.000001,
maker/taker fee 0.1% each. Starting balance 100,000 USDT, no parameter
overrides, no seed (real archived data).

```sh
# from the bytex repo root, directory copied to examples/community/<handle>-trend-pullback-reclaim/
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/<handle>-trend-pullback-reclaim/strategy.json --catalog examples/community/<handle>-trend-pullback-reclaim/catalog
# catalog: add-instrument (definition above), then
# catalog import-csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT
#   --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/60/last/provider --timestamp-format unix_ms
cd examples/community/<handle>-trend-pullback-reclaim
dotnet run --project ../../../src/Bytex.Cli -- backtest --config backtest.json --output ./reports
```

Local logic check (Python 3, no dependencies):

```sh
python3 sim.py   # rewrites sim-result.json, prints the summary
```

## Engine backtest result (real data, 2025)

`documents validate`: **valid (0 warnings)**, with and without `--catalog`.

Engine backtest over the 8,760 hourly bars above (rerun reproduced the same
figures exactly):

| Figure | Value |
|---|---|
| Orders / fills | 257 / 163 |
| Positions | 82 (81 closed, 1 open at period end) |
| Win rate | 32.1% (26 winners, 55 losers) |
| USDT balance | 100,000.00 → 75,168.41, plus 0.21387 BTC held |
| PnL | **-6,086.27 USDT (-6.09%)**, realized -6,022.49, fees 3,129.78 |
| Max drawdown | 7,495.10 USDT (7.41%) |
| Sharpe / profit factor | -1.06 / 0.73 |

Plainly: on 2025 BTCUSDT hourly data this strategy **lost money**; fees alone
were 3.13% of starting balance across 81 round trips. It is submitted as a
runnable, reproducible original document, not as a profitable system.

## Local simulator result (synthetic data — read the caveat)

Seed 20261226, 20,000 synthetic hourly bars, 0.1% fee per side: 154 closed
trades, 61.0% wins, ending equity 143,248.33 USDT from 100,000. The synthetic
generator has positive-drift regimes, so that PnL is an artifact of the test
data — the engine run on real data above is the honest figure. `sim.py` only
checks the entry/exit logic end to end, deterministically.

## AI-use disclosure

This strategy document, simulator and README were drafted with AI assistance
(Muse) at the account owner's direction. Engine validation and the engine
backtest above were actually run (.NET SDK 10.0.405, engine commit
0cc833d) and rerun with identical figures; `result.json` is that engine
output. Synthetic data is labelled synthetic wherever it appears.

## Risk note

Backtest/sandbox only. Nothing here is financial advice; do not run any
strategy live with money you cannot afford to lose.
