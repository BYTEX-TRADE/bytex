# BTC daily slow trend with ADX gate

A long-only BTCUSDT **daily** strategy document for the DoraHacks community
strategy track. Most community entries so far trade BTC on 4-hour bars; this
one deliberately trades the slow daily trend instead, so it takes only a
handful of positions over five years and spends most of its time in cash.

## Idea

A fast EMA cross whipsaws badly on daily BTC. This document only buys when
three things line up on the same daily close:

1. EMA(20) crosses above EMA(100) — a slow trend turn, not a bounce.
2. ADX(14) is above 18 — the move has measurable trend strength behind it.
3. RSI(14) is below 70 — the entry is not chasing an overbought close.

## Entry, exit, sizing, risk

- **Market / timeframe:** Binance spot BTCUSDT, 1-day bars, long only.
- **Entry:** market buy at the bar close when all three conditions above hold.
  One position at a time (`onlyWhenFlat`).
- **Sizing:** 50% of the USDT balance per position.
- **Exit:** market close when EMA(20) crosses back below EMA(100), or the
  protective exit fires first: 10% stop, 30% target, 120-bar time stop.
- **Fees:** the instrument definition used for the run carries the standard
  0.1% maker / 0.1% taker Binance spot fee.

## Data

Binance public archive monthly spot klines, BTCUSDT 1d,
2022-01-01 to 2026-11-30 (1,795 daily bars). The archive zips are not
redistributed here; `data-checksums.txt` holds the SHA-256 of each monthly
zip (`BTCUSDT-1d-YYYY-MM.zip` from
`https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1d/`).
Note: later archive files carry microsecond timestamps; they were normalised
to milliseconds before import. From this VM, Binance's live REST API returns
HTTP 451 (restricted location), so the instrument definition was added from a
local JSON file with the standard spot parameters instead of
`catalog fetch-instruments`; the bars themselves are the unmodified archive
OHLCV.

## Reproduce

Engine commit `a0e400c`, .NET SDK 10.0.405, Linux x86_64.

```sh
# download the 59 monthly zips, verify against data-checksums.txt,
# merge into btcusdt-1d.csv with header timestamp,open,high,low,close,volume
# (unix_ms), then:
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1d.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider \
  --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/Rahadian1702-btc-daily-slow-trend/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/Rahadian1702-btc-daily-slow-trend/backtest.json \
  --output ./reports
```

Validation: `BTC daily slow trend with ADX gate: valid (0 warnings)`.

## Result (100,000 USDT start, 2022-01-01 → 2026-11-30)

From `result.json`, the engine's own output for `backtest.json`:

- Orders 19, positions 6 (6 closed, 0 open), win rate 50.0% (3 / 3)
- Ending balance **132,277.42 USDT (+32.28%)**, fees 695.83 USDT
- Max drawdown 10,649.58 USDT (10.09%), profit factor 3.16, Sharpe 0.66
- Buy-and-hold over the same window was about +25% with a far deeper
  drawdown; this strategy was in cash for most of the 2022 bear market.

## Honest parameter neighbourhood

One-parameter neighbours of the submitted defaults, same data and config
(parameter overrides only). The edge is **not** robust to faster EMAs:

| Change | Positions | Ending balance (USDT) |
| --- | ---: | ---: |
| defaults (EMA 20/100, ADX > 18) | 6 | 132,277.42 |
| EMA 10/30 | 14 | 67,914.71 |
| EMA 20/50 | 8 | 101,042.49 |
| EMA 50/200 | 3 | 103,476.49 |
| ADX > 25 | 3 | 86,802.06 |
| size 25% instead of 50% (at EMA 20/50) | 8 | 101,165.42 |
| stop 6% / target 18% (at EMA 20/50) | 8 | 99,206.36 |

Six positions is a small sample; treat the headline number as fragile. The
claim here is only that the slow-cross-plus-ADX-gate document runs,
reproduces, and kept drawdown near 10% over a full bear/bull cycle.

AI disclosure: AI tools helped write the document and this README;
validation and the backtest were run for real on the commit above.
