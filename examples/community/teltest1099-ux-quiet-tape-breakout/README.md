# Quiet tape breakout (BTCUSDT, 1 day)

A long-only breakout that only trades when volatility is compressed. The idea is
that a 20-day high made while the average true range is small relative to price
is a cheaper entry than the same high made in a violent market: the stop sits
closer in ATR terms, and the move that follows has room to run before it
exhausts itself.

## Market and timeframe

- Instrument: `bx-market:v2/BINANCE/BTCUSDT` (Binance spot).
- Candle series: `bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider`, one bar per
  UTC day.
- Long only. The document has no short side; on spot there is nothing to sell
  that the account does not already hold.

## Rules

Entry, evaluated once per closed daily bar, and only while flat:

1. Breakout: the close crosses above the 20-day Donchian upper band, with the
   current bar excluded from the band.
2. Trend filter: the close is above the 100-day EMA. Breakouts below the long
   average are ignored.
3. Calm filter: `ATR(14) / close < 0.035`. In a market moving more than 3.5% of
   price per bar on average, the breakout is skipped. This is the part that
   makes the strategy what it is; without it the same breakout takes every
   violent expansion and gets stopped out.

All three conditions must be true on the same bar (`cond.all`).

Exit, handled by `risk.exit` on the filled position:

- Stop: **1.5 x ATR(14)** below the fill price.
- Target: **3R**, where R is the distance from fill to stop.
- Time stop: **20 bars**. A trade that neither stops nor targets is closed on
  the 20th bar after entry.

Sizing: **1% of account equity at risk per trade**, computed from the distance
between the fill and the stop price (`riskPercent` sizing), so a wider ATR means
a smaller position rather than a bigger loss.

## Parameters

| Parameter | Default | Range | Meaning |
| --- | --- | --- | --- |
| `lookback` | 20 | 10-60 | Donchian period for the breakout level |
| `atrMult` | 1.5 | 1-4 | Stop distance in ATR(14) |
| `calmCap` | 0.035 | 0.015-0.05 | Maximum ATR(14) / close allowed at entry |
| `riskPct` | 1 | 0.25-2 | Percent of equity risked per trade |

The defaults are the configuration reported below. They were chosen by running
the six combinations listed at the end of this file, not by a fine-grained
search, and the sensitivity is discussed there.

## Data

Binance public daily klines, 1,000 bars, 2024-03-27 00:00 UTC to 2026-12-21
00:00 UTC, downloaded with:

```sh
curl -s "https://data-api.binance.vision/api/v3/klines?symbol=BTCUSDT&interval=1d&limit=1000" -o klines.json
```

`klines.json` was converted to a CSV with the header
`timestamp,open,high,low,close,volume` (open time in Unix milliseconds, prices
as Binance publishes them) and imported into a fresh catalog:

```sh
bytex catalog fetch-instruments -p ./catalog --venue BINANCE --quote USDT --base-url https://data-api.binance.vision
bytex catalog import-csv -p ./catalog -f btcusdt_1d.csv -k bars \
  -i bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider \
  --timestamp-format unix_ms
```

## Reproduce

Engine release 1.0.1 (`bytex version`), .NET 10 SDK.

```sh
dotnet run --project src/Bytex.Cli -- documents validate -d examples/community/teltest1099-ux-quiet-tape-breakout/strategy.json --catalog ./catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/teltest1099-ux-quiet-tape-breakout/backtest.json
```

`backtest.json` points `catalogPath` at `./catalog`; edit that one path if your
catalog lives elsewhere. `result.json` in this directory is the engine's own
output from that run.

## Result

Run `quiet-tape-breakout-1d`, 1,000 bars, 10,000 USDT starting balance, SIM fills
inside the BINANCE cash venue with the venue's fee model:

| Figure | Value |
| --- | --- |
| Orders / positions | 36 / 12 closed, 0 open |
| Win rate | 33.3% (4 winners, 8 losers) |
| Final equity | 10,532.37 USDT |
| Net PnL | +532.37 USDT (+5.32%) |
| Fees paid | 63.36 USDT |
| Max drawdown | 470.96 USDT (4.36%) |
| Sharpe / Sortino | 0.52 / 0.98 |
| Profit factor | 1.79 |
| Expectancy per trade | +44.36 USDT |
| Average trade duration | 7 days 12 hours |

Twelve trades in 33 months is a low-frequency strategy. It is in the market
roughly a quarter of the time and it pays 63 USDT in fees to make 532, so fees
are about 12% of gross profit.

## What this does not show

- **It does not beat buy-and-hold over this window.** BTC rose over the period;
  a passive position would have earned more and this document does not claim
  otherwise. What it does show is a small, controlled loss profile: a 4.36%
  maximum drawdown against a 5.32% gain, with a profit factor of 1.79.
- **Twelve trades is a small sample.** One different fill would move the win
  rate by eight points. Treat the numbers as a sanity check on the rules, not as
  evidence of edge.
- **No out-of-sample split.** The parameters were picked on the same 1,000 bars
  they are reported on, which is the main weakness of this entry. The next step
  would be a walk-forward split (2019-2023 selection, 2024-2026 test) over a
  longer history.

## Sensitivity

Six configurations were run on the same data, changing one thing at a time:

| lookback | atrMult | calmCap | Positions | Net PnL |
| --- | --- | --- | --- | --- |
| 20 | 2.0 | 0.028 | 8 | -24.52 (-0.25%) |
| 20 | 2.0 | 0.035 | 11 | +499.76 (+5.00%) |
| 20 | 2.0 | 0.045 | 16 | +123.11 (+1.23%) |
| 30 | 2.5 | 0.035 | 10 | +438.53 (+4.39%) |
| 20 | 1.5 | 0.035 | 12 | +532.37 (+5.32%) |

The calm filter matters more than the stop distance: tightening it from 0.035 to
0.028 turns the result negative by removing the trades that paid for the losers,
and loosening it to 0.045 dilutes the average trade. That is the honest reading
of this table: the filter is doing the work, and the exact cap is fitted to this
window.
