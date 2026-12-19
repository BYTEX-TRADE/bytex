# Donchian trend rider — BTCUSDT 4h, long only

A long-only trend-following strategy document for Gate BTC_USDT on 4-hour bars.
It buys strength only inside an established uptrend and lets the channel, not a
fixed target, decide when the trend is over.

DoraHacks hackathon, **Community strategy** track. Participant: deniart865.
AI assistance was used to write and test this entry; every figure below is from
an actual engine run at commit `a0e400c3438e29dd0839bca6b081491c097606b2`.

## The idea

- **Entry:** the 4h close crosses above the highest high of the prior 30 bars
  (Donchian upper band, current bar excluded) **and** the close is above the
  200-period EMA. The EMA filter is the point of the design: breakouts against
  the long trend are skipped, which is where most channel systems bleed.
- **Exit:** the close crosses below the lowest low of the prior 15 bars. No
  profit target — winners run until the channel says the trend broke.
- **Protective stop:** 3×ATR(14) below entry, resting at the venue, as a guard
  against a gap through the channel exit. It is a catastrophe stop, not the
  primary exit.
- **Sizing:** 95% of the free USDT balance per entry, with the sizing ceiling
  also at 95%, long only, one position at a time (`onlyWhenFlat`).

All five numbers are document parameters (`entryLookback`, `exitLookback`,
`trendPeriod`, `stopAtrMult`, `sizePct`), so a reviewer can sweep them with
`parameterOverrides` without editing the graph.

## Data

Gate.io public spot candles, BTC_USDT, 4h, 2023-01-01T00:00Z to
2026-12-18T20:00Z, 8,688 bars. Fetched 2026-12-19 from the public REST endpoint
(no key):

```sh
# page through GET https://api.gateio.ws/api/v4/spot/candlesticks
#   ?currency_pair=BTC_USDT&interval=4h&from=<unix>&limit=1000
# columns written: timestamp(unix_ms),open,high,low,close,volume
sha256(btcusdt-4h-gate.csv) = 2f3ab280be23baeeba5b2cea3023bbda490bd8c3a9a8e6c6fd7e8d3f401e5113
```

The instrument definition used for the catalog (tick 0.1, size step 0.000001,
maker/taker fee 0.2% — Gate's standard spot rate) comes from
`GET https://api.gateio.ws/api/v4/spot/currency_pairs/BTC_USDT`.
`catalog fetch-instruments` does not support GATE yet (BINANCE, BYBIT, KUCOIN,
OKX only), so the definition is added with `catalog add-instrument`.

## Reproduce

From the repository root, with the CSV above saved as `btcusdt-4h-gate.csv` and
the instrument JSON from the data section saved as `gate-btcusdt.json`:

```sh
dotnet build src/Bytex.Cli -c Release
BYTEX=src/Bytex.Cli/bin/Release/net10.0/bytex
$BYTEX catalog add-instrument --path ./catalog --file gate-btcusdt.json
$BYTEX catalog import-csv --path ./catalog --file btcusdt-4h-gate.csv --kind bars \
  --instrument bx-market:v2/GATE/BTCUSDT \
  --candle-series bx-candle:v2/GATE/BTCUSDT/hour/4/last/provider \
  --timestamp-format unix_ms
$BYTEX documents validate \
  --document examples/community/deniart865-donchian-trend-rider/strategy.json \
  --catalog ./catalog
$BYTEX backtest \
  --config examples/community/deniart865-donchian-trend-rider/backtest.json
```

Validation reports `valid (0 warnings)`. The backtest writes
`reports/donchian-trend-rider/result.json`; the copy submitted here is that file.
Rerunning reproduces every figure below exactly (only the run timestamps and
elapsed time differ).

## Results (100,000 USDT start, 0.2% taker fee both sides)

| Figure | Value |
| --- | --- |
| Period | 2023-01-01 → 2026-12-18 (8,688 bars) |
| Ending balance | 188,170.78 USDT (**+88.17%**) |
| Positions | 73 closed, 0 open (201 orders) |
| Win rate | 34.2% (25 winners, 48 losers) |
| Max drawdown | 66,022.06 USDT (28.31%) |
| Commissions | 47,104.16 USDT |
| Sharpe / Sortino | 0.64 / 1.08 |
| Profit factor | 1.41 |
| Expectancy | +1,207.82 USDT per position |

Buy-and-hold over the same bars is about +111% before fees, so this does not
beat holding BTC in a bull market — what it buys is a shallower, trend-gated
ride (28% max drawdown at 95% sizing) and flat periods in downtrends. Fees are
the dominant cost: 47k USDT of commissions on 88k of profit, which is the
honest price of 0.2% taker fees at near-full size.

## Parameter sensitivity

One-parameter neighbours, same data and fees (`parameterOverrides`):

| entryLookback | exitLookback | Ending balance | Return | Positions | Max DD |
| --- | --- | --- | --- | --- | --- |
| 20 | 15 | 193,528.78 | +93.53% | 81 | 26.82% |
| 25 | 15 | 189,162.32 | +89.16% | 78 | 26.60% |
| **30** | **15** | **188,170.78** | **+88.17%** | **73** | **28.31%** |
| 35 | 15 | 198,106.36 | +98.11% | 69 | 27.35% |
| 40 | 15 | 200,245.88 | +100.25% | 65 | 26.25% |
| 30 | 10 | 161,509.00 | +61.51% | 81 | 27.62% |
| 30 | 20 | 210,776.04 | +110.78% | 65 | 24.15% |

The submitted 30/15 is deliberately not the best cell in the table; every
neighbour stays profitable, which is the robustness claim being made — not that
30/15 is optimal.

## Risks and limits

- Trend systems lose in sideways markets; 48 of 73 positions lost. The win rate
  is low by design and the edge is a few large winners.
- 95% sizing makes the 28% drawdown real money. `sizePct` scales it linearly.
- Bar-close evaluation: entries and channel exits fill on the simulated venue's
  bar path, not on tick data. Slippage beyond the bar model is not represented.
- One instrument, one venue, one regime-heavy sample (2023–2026 is mostly up).
  Nothing here is evidence the edge survives a long bear market.
