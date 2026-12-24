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

### Risk rules, in plain terms

- **Half the account, never all of it.** Each position risks 50% of the
  balance, so even a full 10% stop costs about 5% of the account. The worst
  single position in the backtest lost 10.19% of its entry value
  (-5,555.10 USDT, about -5.1% of the then balance).
- **Every position has three pre-set exits.** 10% stop, 30% target, and a
  120-bar (about four month) time stop, whichever fires first, plus the
  reverse EMA cross. No position can sit open indefinitely: the longest
  held position lasted 79 days.
- **Long only, one position at a time, no leverage, no averaging down.**
  `onlyWhenFlat` blocks a second entry while a position is open, and the
  document contains no short, margin, or add-to-position logic.
- **Mostly in cash.** The strategy was in a position on 246 of 1,795 days
  (13.7% exposure). It took no position at all in 2022, so it sat out the
  -67% buy-and-hold drawdown that year instead of riding it down.
- **What can still go wrong:** a slow cross reacts late, so sharp reversals
  exit at the 10% stop (three of six positions did exactly that or worse);
  six positions is a small sample, so the win rate and profit factor are
  fragile; and faster EMA settings destroy the edge entirely (see the
  neighbourhood table below). This is a capital-preservation trend filter,
  not a return maximiser.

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
# 1. Download the 59 monthly zips (2022-01 .. 2026-11) and verify them:
for y in 2022 2023 2024 2025 2026; do for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  [ "$y$m" -gt 202611 ] && continue
  curl -O "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1d/BTCUSDT-1d-$y-$m.zip"
done; done
sha256sum -c examples/community/Rahadian1702-btc-daily-slow-trend/data-checksums.txt
# 2. Merge the CSVs inside the zips into btcusdt-1d.csv with header
#    timestamp,open,high,low,close,volume (unix_ms; normalise the
#    microsecond timestamps in later files to milliseconds, keep the
#    first five OHLCV fields). Expect 1,795 data rows.
# 3. Create the instrument file btcusdt.json (standard Binance spot
#    parameters, makerFee/takerFee 0.001), then:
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

Expected backtest output (`reports/btc-daily-slow-trend/result.json`):
ending balance 132,277.42 USDT, 6 positions, 19 orders, fees 695.83 USDT,
max drawdown 10.09%. Re-running the exact config above on 2026-12-24
reproduced these figures to the cent.

## Result (100,000 USDT start, 2022-01-01 → 2026-11-30)

From `result.json`, the engine's own output for `backtest.json`:

- Orders 19, positions 6 (6 closed, 0 open), win rate 50.0% (3 / 3)
- Ending balance **132,277.42 USDT (+32.28%)**, fees 695.83 USDT
- Max drawdown 10,649.58 USDT (10.09%), profit factor 3.16, Sharpe 0.66
- Buy-and-hold over the same window was about +25% with a far deeper
  drawdown; this strategy was in cash for most of the 2022 bear market.

Every position the engine took (from `result.json`):

| Opened | Closed | Entry | Exit | PnL (USDT) | Return |
| --- | --- | ---: | ---: | ---: | ---: |
| 2023-06-20 | 2023-08-17 | 28,307.99 | 25,477.19 | -5,094.99 | -10.19% |
| 2023-10-18 | 2023-11-09 | 28,320.00 | 36,816.00 | +14,126.59 | +29.77% |
| 2024-07-22 | 2024-08-03 | 67,532.01 | 60,778.81 | -5,555.10 | -10.19% |
| 2024-09-25 | 2024-11-11 | 63,152.01 | 82,097.61 | +15,402.38 | +29.77% |
| 2025-04-26 | 2025-07-14 | 94,628.00 | 123,016.40 | +17,694.90 | +29.77% |
| 2026-05-01 | 2026-05-29 | 78,231.13 | 73,460.78 | -4,296.35 | -6.29% |

The repeated -10.19% / +29.77% returns are the 10% stop / 30% target
firing, net of the 0.1% fees. Equity by calendar year: 2022 +0.00%
(no position), 2023 +9.03%, 2024 +9.03%, 2025 +14.88%, 2026 -3.15%
(to 2026-11-30).

## Robustness checks (same parameters, re-run 2026-12-24)

No parameter was changed for any of these runs. Each row is a fresh
engine backtest from 100,000 USDT on the same archive data, with only
the data window or the instrument fee altered as stated. Split-window
runs reset indicator warmup at the window start, so the second half
misses the July/September 2024 entries the full run took; that makes
the split rows conservative, not flattering.

| Check | Window / change | Positions | Ending balance (USDT) | Return | Max DD |
| --- | --- | ---: | ---: | ---: | ---: |
| Full run (submitted config) | 2022-01-01 → 2026-11-30 | 6 | 132,277.42 | +32.28% | 10.09% |
| First half only | 2022-01-01 → 2024-06-30 | 2 | 109,031.60 | +9.03% | 10.09% |
| Second half only | 2024-07-01 → 2026-11-30 | 2 | 111,270.81 | +11.27% | 5.50% |
| Later start | 2023-01-01 → 2026-11-30 | 6 | 138,380.96 | +38.38% | 9.32% |
| Later start | 2024-01-01 → 2026-11-30 | 4 | 121,320.33 | +21.32% | 7.71% |
| Fees doubled | maker/taker 0.2% | 6 | 131,484.89 | +31.48% | 10.19% |
| Fees 5x | maker/taker 0.5% | 6 | 129,131.22 | +29.13% | 10.46% |

For scale, buy-and-hold on the same closes returned +24.92% over the
full window with a -66.93% max drawdown; +31.54% / -66.93% in the
first half and -5.23% / -52.97% in the second half. The strategy made
money in both halves and at 5x fees, with drawdown near 10% instead of
50-67%, at the cost of far fewer trades and missing most upside in
strong uptrends. Both halves still rest on only two closed positions
each, so this is consistency evidence, not statistical proof.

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
