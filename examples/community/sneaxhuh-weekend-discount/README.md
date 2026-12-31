# Weekend discount

**The idea was tested as written, and it loses money: -7.95% over almost six years.** It is
submitted as a reproducible negative result, not as something to trade.

## Idea

CME bitcoin futures have traditionally closed on Friday afternoon in Chicago and reopened on
Sunday evening, while spot trades all weekend with less volume. If a weekend fall is mostly thin
trading, price should drift back towards Friday's close once the week starts. This strategy buys
that fall once a week and tests the claim.

## Rules

| | |
|---|---|
| Market | BTC/USDT spot, long only, 1-hour bars |
| Entry | At the Sunday 22:00 UTC close, if price is at least 2% below the Friday 21:00 UTC close (`ind.roc` over 49 bars) |
| Target | Friday's close, as a resting limit order |
| Stop | 5 x ATR(24) below the entry bar's close, roughly one typical day's move |
| Time stop | 48 hours |
| Size | 1% of the balance at risk between entry and stop, capped at 50% of the free balance |
| Frequency | One position at a time, at most one entry a week, no averaging down, no leverage |

The numbers were chosen before the strategy was run on real prices and were not changed afterwards.

## Result

10,000 USDT start, January 2021 to November 2026, 0.1% fee per side, engine default fills
(a market buy fills halfway between the bar's close and its high).

| Run | Trades | Win rate | P&L | Max drawdown | Profit factor |
|---|---|---|---|---|---|
| **Submitted configuration** | 38 | 44.7% | **-795.34 USDT (-7.95%)** | 1,129.73 USDT (11.16%) | 0.55 |
| 2021-2023 only | 20 | 45.0% | -5.99% | 7.13% | 0.38 |
| 2024-Nov 2026 only | 18 | 44.4% | -2.09% | 5.35% | 0.75 |

Final account value: 9,204.65818787 USDT. Fees paid: 165.94 USDT, so the loss is not only fees.

### Is it just the settings?

One parameter changed at a time, full period. All of them lose.

| Change | Trades | P&L |
|---|---|---|
| `dropPct` -1 / -3 / -4 | 62 / 27 / 19 | -9.45% / -4.49% / -5.10% |
| `stopAtr` 3 / 8 | 38 / 38 | -8.66% / -5.31% |
| `holdBars` 24 / 72 | 38 / 38 | -7.79% / -8.87% |

### Is the weekend special?

The same rule was run with the entry on each other day (22:00 UTC, against the close 49 hours earlier).

| Entry day | Mon | Tue | Wed | Thu | Fri | Sat | **Sun** |
|---|---|---|---|---|---|---|---|
| P&L | +4.93% | +2.74% | -8.89% | -15.46% | -11.69% | -5.74% | **-7.95%** |

Sunday sits in the middle of the pack, so there is no sign of a weekend effect. Monday and Tuesday
are positive, but picking the best of seven days after looking is how a false edge is made, so
they are reported and not adopted.

## Related entry

`rohan911438-weekend-zscore-fade` (#2318) also buys weekend weakness, on a different rule: a 48-bar
z-score, entering at any hour of Saturday or Sunday, and leaving when it recovers or on Monday. It
was tested on 2024 and lost too. This entry asks a separate question: one fixed decision a week
against the Friday CME close, over six years, with every other weekday as a placebo.

## Limits

- 38 trades is a small sample. It fails to support the idea; it does not prove the opposite.
- The Friday reference is fixed at 21:00 UTC and ignores US daylight saving time.
- The data has 7 gaps from exchange downtime. The 49-bar lookback counts bars, so in those weeks
  it reaches slightly further back than Friday 21:00.
- Stops can fill worse than their price, so a stop-out can cost more than 1%.

## Reproduce

Run from the repository root, Engine 1.0.3 at commit `3019939`. Needs Python 3 for the download.

```sh
D=examples/community/sneaxhuh-weekend-discount
python3 $D/fetch_data.py btcusdt-1h.csv

dotnet run --project src/Bytex.Cli -- documents validate --document $D/strategy.json

# writes the SIM BTCUSDT instrument (0.1% maker and taker fee); its 10 minute bars are not used
dotnet run --project examples/Bytex.Examples -- write-sample-catalog ./catalog 10
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog --file btcusdt-1h.csv \
  --kind bars --instrument bx-market:v2/SIM/BTCUSDT \
  --candle-series bx-candle:v2/SIM/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- backtest --config $D/backtest.json --output ./reports
```

Start with an empty `./catalog`. The report lands in `reports/weekend-discount/result.json`.

**Data:** Binance public archive, `data/spot/monthly/klines/BTCUSDT/1h`, 2021-01 to 2026-11, free
and without an account. `fetch_data.py` checks every file against Binance's published SHA-256 and
moves each timestamp from the bar's open to its close, which is what the engine expects. Expected
output: 51,826 bars, 7 gaps, SHA-256
`445473e895bdc70c762c3070c46486c4d0e284524a7157078378024a145456e6`.

Every figure above comes from an actual engine run.
