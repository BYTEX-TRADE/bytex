# Evening dip retest (BTCUSDT, 21:00-23:00 UTC)

Published research found that Bitcoin tends to rise between 21:00 and 23:00 UTC. This entry turns that into a
strategy, runs it only on the years after the original study's sample ended, and charges it real costs.

**It loses money: 100,000 USDT becomes 89,618.43 USDT (-10.38%).** The pattern is still slightly positive, but one
trade earns about 0.05% before costs and pays about 0.27%. Do not trade it.

What it is good for is the test itself, which works for any time-of-day idea: a pass mark written down before looking at
the later years, the other 23 hours as a placebo, and a replay without Engine code. It also has one finding of its own:
in an uptrend, the little that is left of the effect comes [after a down day](#what-the-dip-condition-adds).

## Idea

Padyšák and Vojtko studied hourly Bitcoin prices from October 2015 to February 2022 and reported 33% a year from
buying at 21:00 and selling at 23:00 UTC ([article](https://quantpedia.com/are-there-seasonal-intraday-or-overnight-anomalies-in-bitcoin/),
[paper](https://ssrn.com/abstract=4081000)). A [2023 follow-up](https://quantpedia.com/the-seasonality-of-bitcoin/)
found the effect stronger in uptrends. Neither article mentions trading costs. The follow-up uses data to June 2023, so
the first 17 months of this backtest are new to the original study but not to the follow-up
([the split](#before-and-after-the-follow-up)).

This entry adds one condition of its own: the price must also be down on the day. The thought is that evening buyers
matter most after a day of selling inside an uptrend.

## Rules

| | |
| --- | --- |
| Market | Binance spot `BTCUSDT`, long only, no leverage |
| Candles | 1-hour for signals, 5-minute for execution |
| Entry | At 21:00 UTC, buy at market if the hourly close is below the close 24 hours earlier **and** above its 480-hour (20-day) average |
| Exit | At 23:00 UTC, sell everything at market |
| Stop | 3 x hourly ATR(24) below the actual fill price, resting at the venue from the moment of entry. There is no profit target and no trailing stop |
| Size | Calculated when the signal fires, from the 21:00 close of the 5-minute candle: the quantity that would lose 0.25% of the balance over 3 x ATR, before costs. The estimated order value is capped at 25% of the free balance |
| Other limits | One position at a time, never added to; at most one trade a day; a time stop of 30 five-minute bars closes the position if the 23:00 candle is missing (never needed in this run) |

The five numbers are document parameters: `trendHours`, `dipHours`, `stopAtr`, `riskPct`, `capPct`.

## Result

From `result.json`, in USDT:

| Figure | Value |
| --- | ---: |
| Final balance | 89,618.43 (-10.38%) |
| Maximum drawdown | 10,401.97 (10.40%) |
| Trades | 348 (107 winners, 241 losers) |
| Left by the clock / by the stop | 338 / 10 |
| Fees | 9,258.15 |
| Largest single loss | 279.90 |
| Profit factor | 0.30 |

The risk rules did their job: the worst trade cost 0.28% of the starting balance. They cannot fix an edge that is
smaller than its costs.

Size and stop use the same 3 x ATR distance but not the same price: the size starts from the signal close, the stop from
the fill, which is a little higher. That, slippage and fees are why the worst loss came to 0.30% of the balance at that
time. The median position was 13% of the free balance. 17 trades reached the cap, and the largest came to 25.02% after
slippage.

### Where the money goes

Average per trade, in basis points (1 bp = 0.01%):

| | bp |
| --- | ---: |
| Price move from 21:00 to 23:00, stop included | +5.3 |
| Fill model (market orders fill halfway to the 5-minute candle's high or low) | -7.3 |
| Fees, 0.1% each way | -20.0 |
| **Net** | **-22.0** |

| Year | Trades | Before costs | After costs |
| --- | ---: | ---: | ---: |
| 2022 (from February) | 54 | -11.6 | -41.4 |
| 2023 | 92 | +7.1 | -19.5 |
| 2024 | 80 | +7.7 | -20.7 |
| 2025 | 63 | +9.2 | -17.5 |
| 2026 (to November) | 59 | +10.4 | -14.6 |

Even with perfect fills, fees would have to be below about 0.026% each way to break even.

## Is 21:00 special?

The same rule can start at any hour, so the other 23 hours are a natural placebo. `check.py` runs all 24, before costs:

| Period | 21:00 average | t-statistic | Rank among 24 hours |
| --- | ---: | ---: | ---: |
| 2017-09 to 2022-02-03, used to choose the rule | +22.7 bp | 3.16 | 1 |
| 2022-02-04 to 2026-11, this backtest | +5.3 bp | 1.57 | 6 |

Before looking at the later years I wrote down the rule and a pass mark: t above 1.65 and a rank in the top 3.
**It fails both.** The best hour of the day became an ordinary one, and the average fell by about three quarters.

## What the dip condition adds

The dip condition is this entry's own addition to the published pattern. The 21:00 trade with and without it, before costs
and always with this entry's stop:

| 21:00 trade | 2017-09 to 2022-02-03 | 2022-02-04 to 2026-11 |
| --- | ---: | ---: |
| Every evening | +11.0 bp (1,596 trades) | +4.2 bp (1,761) |
| Uptrend only | +14.6 bp (861) | +2.2 bp (894) |
| **Uptrend and down on the day, this entry** | **+22.7 bp (311)** | **+5.3 bp (348)** |
| Uptrend and not down on the day | +10.0 bp (550) | +0.2 bp (546) |

Within an uptrend, the evenings after a down day did better in both periods, and in the later years the other evenings
earned nothing. That fits the idea behind the rule. It is not proof: I made this comparison after seeing the later years,
the later difference is about one standard error, and 5 bp does not pay for a 20 bp round trip.

## Before and after the follow-up

| This entry's trades | Trades | Average before costs | t-statistic |
| --- | ---: | ---: | ---: |
| 2022-02-04 to 2023-06, inside the follow-up's data | 93 | -4.1 bp | -0.58 |
| 2023-07 to 2026-11, after both articles | 255 | +8.7 bp | 2.29 |

The newest years are the better ones, but +8.7 bp is still less than half of the 20 bp in fees, so the entry loses money
there too. I split the dates after seeing the results, so this does not undo the failed pass mark above.

## What was tried

So the figures can be discounted fairly:

- 15 variants each on BTC and ETH, on data before 2022-02-04 only. They were the plain 21:00-23:00 trade, four
  filters on it, and five versions of the dip filter with and without the stop. This version was picked for its
  reasoning. It did not have the highest average.
- One run on the later years with hourly candles and a simpler ATR. It gave +5.8 bp, t 1.77, rank 4: also a fail.
  The table above uses the Engine's ATR and 5-minute candles.
- One follow-up on the later years, using the same hours only to time a slower trend rule. It did not help either:
  21:00 ranked 16 of 24 on BTC and last on ETH.

## Reproduce

Engine 1.0.1, commit `9a6856b`. Run from the repository root with the .NET 10 SDK and Python 3 (standard library only;
the command may be `python3` on Linux and macOS).

```sh
python examples/community/square-4-evening-dip-retest/fetch_data.py community-data
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./community-data/catalog --venue BINANCE --quote USDT
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./community-data/catalog --file community-data/BTCUSDT-1h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./community-data/catalog --file community-data/BTCUSDT-5m.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/minute/5/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- documents validate --document examples/community/square-4-evening-dip-retest/strategy.json --catalog ./community-data/catalog
dotnet run --project src/Bytex.Cli -- backtest --config examples/community/square-4-evening-dip-retest/backtest.json --output ./reports
python examples/community/square-4-evening-dip-retest/check.py community-data reports/square-4-evening-dip-retest/result.json
```

The download takes about four minutes and the backtest about one on an i5-7200U laptop. A second run gave the same
orders, fills and balances.

- **Data:** Binance's public market-data API, no key. 42,722 hourly and 512,660 five-minute candles, covering
  2022-01-15 21:00 to 2026-12-01 00:00 UTC. The first 480 hours only warm up the average. One hourly and 16 five-minute
  candles are missing at the source. The candles are not included here.
- **SHA-256:** `BTCUSDT-1h.csv` `bfcb28fa65d19dae47dc07ea315f3fa1cafe450050c965414f3501341382110a`,
  `BTCUSDT-5m.csv` `f14952ff9205c3b788382018b22590c11438f6ea5e472363827d80cb7c264120`.
- **Assumptions:** 100,000 USDT cash account, the instrument's own 0.1% taker fee, `barExecution: ohlcPath`, Engine defaults
  for everything else. No random seed is used. The instrument was fetched on 22 December 2026: price step
  0.01, quantity step 0.00001, minimum order 5 USDT. If Binance changes these, the results can differ slightly.
- **Early years:** `fetch_data.py community-data --history`, then `check.py community-data --history`. 127 hourly and
  1,699 five-minute candles are missing at the source. SHA-256: `BTCUSDT-1h-history.csv`
  `7291e985ed527776fb0a62a4851d2a2060936ae70d0106a338f490a14098b042`, `BTCUSDT-5m-history.csv`
  `8934eb8f2c179e26031d0d6c177a5682c867366fcd5b3957c3587cd0ec8c1bd2`.

### The independent check

`check.py` replays the rule from the CSV files without any Engine code. All 696 filled orders match the Engine on time,
side and price, within 0.02 USDT. `result.json` lists 697 fills, because one buy (17 January 2026) filled in two parts.

### Two things to know

- **Candle times.** Binance labels a candle with its opening time, while the Engine delivers it at the timestamp in the
  file. With one candle size that shifts everything together. With two sizes, the 1-hour close would reach the strategy
  an hour before it happened. `fetch_data.py` writes closing times to avoid that.
- **`result.json` is trimmed.** The Engine's file is about 50 MB because it has an equity point every five minutes.
  `trim_result.py` keeps the last point of each day and leaves every other value as the Engine wrote it.

## Limits

One coin and one exchange. The t-statistics treat trades as independent. The fill model is an estimate from candles, not
a recorded order book. Someone paying much lower fees could get a different answer.
