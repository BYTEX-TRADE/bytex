# Regression channel reclaim — BTCUSDT 4h, long only

A long-only pullback strategy document for Binance BTCUSDT on 4-hour bars. It
buys only when price reclaims the lower band of a regression channel while the
regression itself still points up — a dip inside a measured uptrend, not a
falling knife.

DoraHacks hackathon, **Community strategy** track. Participant: Waiki96.
AI assistance was used to write and test this entry; every figure below is
from an actual engine run at commit
`a0e400c3438e29dd0839bca6b081491c097606b2` (.NET SDK 10.0.405, Linux x86_64).

## The idea

- **Entry:** the 4h close crosses back above the lower band of a 60-bar,
  2-sigma regression channel (`level.channel`) **and** the 60-bar linear
  regression slope is positive **and** its r-squared is above 0.15 **and**
  CMO(14) is above −30 (momentum is bruised, not in deep washout).
- **Exit:** a protective stop 0.5×ATR(14) below the channel lower band,
  resting at the venue; a 2R target; the stop trails to breakeven after 1R;
  a 90-bar (15-day) time stop if neither level is reached.
- **Sizing:** 50% of the free USDT balance per entry, with the sizing ceiling
  also at 50%, long only, one position at a time (`onlyWhenFlat`).

All seven numbers are document parameters (`channelLookback`, `channelK`,
`r2Min`, `cmoFloor`, `stopAtrMult`, `targetR`, `sizePct`), so a reviewer can
sweep them with `parameterOverrides` without editing the graph.

## Data

Binance public spot candles, BTCUSDT, 4h, 2023-01-01T00:00Z to
2026-12-19T00:00Z, 8,689 bars (the in-progress bar was dropped). Fetched
2026-12-19 from the public data mirror (no key):

```sh
# page through GET https://data-api.binance.vision/api/v3/klines
#   ?symbol=BTCUSDT&interval=4h&startTime=<unix_ms>&limit=1000
# columns written: timestamp(unix_ms),open,high,low,close,volume
sha256(btcusdt-4h-binance.csv) = 8a08bc6b030d391ac10f7cc9e439d50fa955e921b483fd6b268862eafda21bb4
```

The instrument definition (tick, size step, maker/taker fees) comes from
`catalog fetch-instruments --venue BINANCE --quote USDT
--base-url https://data-api.binance.vision`.

## Reproduce

From the repository root, with the CSV above saved as `btcusdt-4h-binance.csv`:

```sh
dotnet build src/Bytex.Cli -c Release
BYTEX=src/Bytex.Cli/bin/Release/net10.0/bytex
$BYTEX catalog fetch-instruments --path ./catalog --venue BINANCE --quote USDT \
  --base-url https://data-api.binance.vision
$BYTEX catalog import-csv --path ./catalog --file btcusdt-4h-binance.csv \
  --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
$BYTEX documents validate \
  --document examples/community/waiki96-channel-reclaim/strategy.json \
  --catalog ./catalog
$BYTEX backtest \
  --config examples/community/waiki96-channel-reclaim/backtest.json \
  --output ./reports
```

`documents validate` reports `valid (0 warnings)`. The backtest writes
`reports/channel-reclaim/result.json`; the submitted `result.json` is that
file from the run reported below.

## Result (submitted `result.json`)

Starting balance 100,000 USDT, Binance spot fees as fetched, market fills:

| Figure | Value |
| --- | --- |
| Orders / positions (closed) | 120 / 40 (40) |
| Win rate | 42.5% (17 winners, 23 losers) |
| Ending balance | 108,093.90 USDT |
| Realized PnL | +8,093.90 USDT (+8.09%) |
| Commissions paid | 4,203.98 USDT |
| Max drawdown | 4,575.69 USDT (4.31%) |
| Sharpe / Sortino | 0.53 / 0.97 |
| Profit factor | 1.59 |
| Expectancy per position | 202.35 USDT |

## Honest caveats

- Fees are the story: 4,204 USDT of commissions ate about a third of the
  gross edge. At 50% sizing with market orders this strategy is fee-bound.
- A small one-at-a-time parameter sweep was run before choosing the defaults
  above. The entry is **not** robust to the channel shape: lookback 40 or 90,
  or k = 1.5 / 2.5, all turned the same period negative. The chosen
  60-bar / 2-sigma / r² ≥ 0.15 configuration should be read as one measured
  point, not a proven edge.
- 40 positions over four years is a small sample, and BTC spent much of the
  window in an uptrend that flatters any long-only pullback rule.
- Past backtest performance does not predict future results. This is a
  research example, not financial advice.
