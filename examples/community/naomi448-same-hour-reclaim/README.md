# Same-hour reclaim (US window)

> Status 22 Dec 2026: validated (0 warnings) and backtested on real public
> data. The result is slightly negative after fees — reported as-is below.
> No profitability claim is made.

## Idea

Most intraday crypto strategies anchor on rolling windows (EMA, Donchian,
VWAP) that drift with price. This one anchors on the clock: the reference
level is the high/low of the **same hour yesterday** (24 hourly bars back),
and entries are only allowed in a fixed weekday window, 13:00–16:00 UTC
(around the US session open; fixed UTC on purpose, so the rule does not
change with daylight saving). The hypothesis being tested is narrow: when
price reclaims yesterday's same-hour high during the US window while
momentum (CMO 14) is positive but not stretched, the move has follow-through
worth a same-day trade. It is a testable hypothesis, not a claim of edge.

## Rules (BTCUSDT spot, 1h bars, long only)

- **Entry** (all must hold on a bar close, weekdays only, 13:00–16:00 UTC):
  close crosses above the high of the bar 24 bars ago; CMO(14) > 0;
  CMO(14) < 40. One position at a time (`onlyWhenFlat`), and a 24-bar
  cooldown after any close, so at most roughly one trade per day.
- **Sizing**: `riskPercent` 0.5% of balance to the stop.
- **Exit**: stop at yesterday same-hour low minus 0.5×ATR(14); target 1.5R;
  stop trails to breakeven after 1R; 8-bar time stop (flat the same day).

## Data (public, deterministic)

Binance public archive, BTCUSDT spot 1h klines, monthly files
2023-01 … 2025-12 from `data.binance.vision`
(`data/spot/monthly/klines/BTCUSDT/1h/BTCUSDT-1h-YYYY-MM.zip`, each with a
`.CHECKSUM` file — verify SHA-256 before use). Convert to
`timestamp,open,high,low,close,volume` CSV (timestamps in unix ms; check the
unit in each file before converting), then import into a local catalog under
the SIM instrument, exactly like the shipped document examples:

```sh
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
  --file btcusdt-1h.csv --kind bars \
  --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider \
  --timestamp-format unix_ms
```

## Reproduce

Engine commit used for this draft: `9a6856b11a0cf7aad80eb03e0866953200437563`
(21 Dec 2026). From the repository root:

```sh
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/naomi448-same-hour-reclaim/strategy.json \
  --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest \
  --config examples/community/naomi448-same-hour-reclaim/backtest.json \
  --output ./reports
```

Before importing, the SIM instrument must exist in the catalog; the shipped
example creates it: `dotnet run --project examples/Bytex.Examples --
write-sample-catalog ./catalog 1` (writes the SIM BTCUSDT instrument plus one
synthetic minute bar; the hourly series imported above is the real data).

`backtest.json` pins: 100,000 USDT starting balance, `ohlcPath` bar
execution, one-tick slippage on every market order (`probSlippage: 1`,
`fillModelSeed: 42`), and a flat 0.10% fee on every fill
(`feeModel: percent, rate: 0.001`). The run writes
`reports/naomi448-same-hour-reclaim/result.json`; that file (fills, final
account value in USDT, maximum drawdown) replaces the placeholder
`result.json` here, and rerunning must reproduce it exactly.

## Result (Engine output, 22 Dec 2026)

Period 2023-01-01 → 2025-12-31, 26,303 hourly bars, 100,000 USDT start:
71 closed positions (33 winners / 38 losers, win rate 46.5%), ending balance
99,230.29 USDT, PnL −769.71 USDT (−0.77%), fees 6,337.11 USDT, max drawdown
4,136.95 USDT (4.01%), profit factor 0.95, Sharpe −0.07. Gross of fees the
strategy made about +5,567 USDT; the 0.10%-per-fill fee assumption more than
erases it at this trade frequency. Parameters were round defaults chosen
before this run and were not changed after seeing the result.

## Honest limitations

- Bar-based fills (`ohlcPath`) are an approximation; intrabar order is modelled.
- Fixed UTC window ignores US daylight saving by design.
- Parameters (CMO cap 40, 1.5R, 8-bar stop) are round defaults chosen before
  seeing results, not optimised; if they are changed after a run, that must
  be disclosed.
- AI assistance was used to draft this strategy and README; the backtest
  must be run and checked by the submitter before submission.
