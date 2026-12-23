# Trend pullback reclaim (BTCUSDT 1h)

Community strategy for the Bytex open-source trading engine hackathon,
**Community strategy** track. Participant: `mkini5700-lang`.

Drafted with AI assistance, then validated and backtested on a real local run
of the engine; every number below is copied from that run's output
(`result.json` in this directory), not estimated.

## Idea

Buy a shallow pullback inside a strong, established uptrend, and only after
momentum has actually turned back up — not while it is still falling.

- **Market / timeframe:** Binance BTCUSDT spot, 1-hour bars, long only.
- **Regime filter (all three must hold):** close above EMA(200);
  ADX(14) above 30; +DI above −DI.
- **Pullback latch:** RSI(14) must first dip below 45. The dip is latched
  (`flow.latch`), so the strategy remembers the pullback happened; the latch
  resets when the entry phase is re-entered after a position closes.
- **Entry trigger:** RSI(14) crosses back above 50 at a bar close while the
  regime filter holds and the dip latch is set. Market order, 25% of the
  free balance, one position at a time (`onlyWhenFlat`).
- **Exits (`risk.exit`):** stop 2×ATR(14) below entry, target 2.5R,
  breakeven trail after 1R, 240-bar (10-day) time stop.

Parameters (`emaPeriod`, `adxMin`, `rsiDip`, `atrMult`, `sizePct`) are
document parameters, so a reviewer can sweep them with
`parameterOverrides` without editing the graph.

## Data

Real Binance spot klines from the public archive
(`data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/`), monthly files
2023-01 through 2025-11, concatenated in order: **25,559 hourly bars**,
2023-01-01T00:00Z → 2025-11-30T23:00Z. One hour is missing in the source
archive (2023-03 has 743 of 744 bars); the gap is left as-is and noted here
rather than patched. The concatenated CSV
(`timestamp,open,high,low,close,volume`, unix-ms) has SHA-256
`a94c1f539d3d552b6d34310a7e3b89772bbbb43903ee68e01f24bec857a807bf`.
Kline data is Binance public market data; only the acquisition commands and
checksum are shared here, not the data itself.

The instrument definition used for the catalog (`btcusdt-instrument.json`
values): CurrencyPair BTCUSDT on BINANCE, price precision 2, size precision
6, price increment 0.01, size increment 0.000001, min quantity 0.00001,
min notional 5 USDT, maker/taker fee 0.001 (0.1% each side). It was added
manually because `catalog fetch-instruments` returned HTTP 451 (restricted
location) from this machine; the fee assumption matches Binance spot's
standard 0.1% taker fee.

## Reproduce

Engine commit `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET SDK 10.0.405,
Ubuntu 24.04.5 LTS x86_64. From the repository root, with this directory at
`examples/community/mkini5700-lang-trend-pullback-reclaim/`:

```sh
# 1. download and concatenate the monthly klines (2023-01 .. 2025-11)
#    from https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/
#    into btcusdt-1h.csv with header timestamp,open,high,low,close,volume
#    (unix-ms timestamps; 2025 files use microsecond timestamps, divide by 1000)

# 2. build the catalog
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog --file btcusdt-instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms

# 3. validate and backtest
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/mkini5700-lang-trend-pullback-reclaim/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/mkini5700-lang-trend-pullback-reclaim/backtest.json --output ./reports
```

`documents validate` reports: `valid (0 warnings)`.

## Result (from `result.json`, this run)

Starting balance 100,000 USDT, 0.1% fee each side, market fills at bar close
through the simulated venue.

| Metric | Value |
|---|---|
| Period | 2023-01-01 → 2025-11-30 (25,559 hourly bars) |
| Orders / positions | 105 / 35 (all closed) |
| Win rate | 31.4% (11 winners, 24 losers) |
| Final balance | 102,168.13 USDT |
| PnL | **+2,168.13 USDT (+2.17%)** |
| Fees paid | 1,780.17 USDT |
| Max drawdown | 2,387.18 USDT (2.30%) |
| Sharpe / Sortino | 0.30 / 0.48 |
| Profit factor | 1.29 |
| Expectancy | +61.95 USDT per position |
| Avg position duration | ~1 day 15 hours |

Honest read: this is a thin edge, not a money printer. +2.17% over three
years at 25% sizing with a 31% win rate is mostly the 2.5R target doing the
work, and fees (1,780 USDT) eat almost half the gross. The regime filter is
what makes it survivable at all — see the neighbours below.

## Parameter neighbours (same data, one change at a time)

| Variant | Positions | Win % | PnL % | Profit factor |
|---|---:|---:|---:|---:|
| **Defaults (EMA200, ADX>30, dip<45, 2×ATR)** | 35 | 31.4 | **+2.17** | 1.29 |
| EMA 150 | 35 | 28.6 | +1.04 | 1.14 |
| EMA 250 | 35 | 28.6 | +1.67 | 1.22 |
| ADX > 28 | 47 | 27.7 | +1.65 | 1.17 |
| ADX > 32 | 28 | 35.7 | +2.73 | 1.44 |
| Stop 1.5×ATR | 37 | 29.7 | +1.76 | 1.27 |
| Stop 2.5×ATR | 34 | 26.5 | −0.38 | 0.95 |
| RSI dip < 40 | 35 | 31.4 | +2.17 | 1.29 |
| Weak regime (EMA100, ADX>22) | 105 | 19.0 | −9.17 | 0.62 |

The last row is the point of the design: loosening the trend filter triples
the trade count and turns the strategy into a fee donation. The defaults sit
in a neighbourhood that stays positive, but the sample is only 35 trades —
treat the edge as unproven, not established.
