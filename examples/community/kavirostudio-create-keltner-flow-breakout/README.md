# Keltner flow breakout

Long-only hourly BTC/USDT strategy as a version 2 strategy document
(`strategy.json`, no C#). Built with AI assistance and run by the author,
as the hackathon rules allow.

## Idea

A close above the upper Keltner band is a breakout, but breakouts on
1-hour crypto bars fail often when nobody is actually buying. This
strategy only takes the breakout when two confirmations agree on the
same bar:

- **Trend strength:** ADX(14) above 20 — the market is trending, not
  ranging.
- **Participation:** Money Flow Index(14) above 50 — volume-weighted
  buying pressure is positive.

Entry is a market buy of a fixed 0.05 BTC, only when flat. Exits are
mechanical and set at entry: a 1.2% stop, a 2.4% target (2R), and a
72-bar (3-day) time stop. One position at a time; no averaging down.

Parameters (`keltnerPeriod` 20, `keltnerK` 1.5, `adxMin` 20,
`mfiMin` 50, `size`, `stopPercent`, `targetPercent`) are document
parameters, so a sweep can vary them without editing the graph.

## Market and data

- Instrument: `bx-market:v2/KUCOIN/BTC-USDT`, 1-hour provider bars.
- Window: 2026-11-17T04:00Z to 2026-12-28T19:00Z, 1,000 bars.
- Source: KuCoin public candles API, no key needed:
  `https://api.kucoin.com/api/v1/market/candles?type=1hour&symbol=BTC-USDT&startAt=<unix>&endAt=<unix>`
  (response rows are `[time, open, close, high, low, volume, turnover]`;
  the CSV used here reorders them to
  `timestamp_ms;open;high;low;close;volume`).
- The exact CSV used for the submitted result has SHA-256
  `c516729cd89c6ee0fa12df70602384a17f5d9bd735fb5adb6a0337881bc2adcb`.
  It is not committed; regenerate it from the API above (the window is
  fixed, so the same bars come back) and check the hash before running.
- Engine commit: `0cc833dadc17d5e616a2109f1c7f184541184ab8`.

## Reproduce

From the repository root:

```sh
# 1. validate the document
dotnet run --project src/Bytex.Cli -- documents validate \
  --document examples/community/kavirostudio-create-keltner-flow-breakout/strategy.json

# 2. build the catalog (instrument definitions + the bars.csv described above)
cd examples/community/kavirostudio-create-keltner-flow-breakout
dotnet run --project ../../../src/Bytex.Cli -- catalog fetch-instruments \
  --path ./catalog --venue KUCOIN --quote USDT
dotnet run --project ../../../src/Bytex.Cli -- catalog import-csv \
  --path ./catalog --file bars.csv --kind bars \
  --instrument bx-market:v2/KUCOIN/BTC-USDT \
  --candle-series bx-candle:v2/KUCOIN/BTC-USDT/hour/1/last/provider \
  --timestamp-format unix_ms --no-header --separator ";" \
  --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5

# 3. run the backtest
dotnet run --project ../../../src/Bytex.Cli -- backtest \
  --config backtest.json --output ./reports
```

Starting balance 100,000 USDT, no BTC. Fees and fills are the engine's
simulated-venue defaults (taker commission on every fill).

## Result (submitted `result.json`)

Honest result: **this window loses money.** 18 positions, 4 winners /
14 losers (22.2% win rate), ending balance 99,687.18 USDT
(−312.82 USDT, −0.31%), fees 93.73 USDT, max drawdown 363.69 USDT.
The confirmations cut the trade count versus a raw Keltner breakout,
but on this 6-week window they did not cut it enough to overcome fees
and false breakouts. No parameter fitting was done against this window
beyond choosing round defaults; treat the numbers as a reproducible
baseline, not a claim of edge.
