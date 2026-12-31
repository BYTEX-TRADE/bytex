# Weekend box

A long-only BTC/USDT spot strategy that makes one decision a week. It measures Saturday and Sunday (UTC) as a single
price box and, on Monday only, rests a buy stop just above that box.

**Read this first:** the rule made money on the period it was tuned on and lost money on the period held back. Both
results are below. Treat it as a reproducible experiment in calendar-anchored orders, not as a proven edge.

## Idea

Crypto trades all weekend, but with fewer participants. The hypothesis is that the weekend's high is a level set by
thin trade, and that a push through it on Monday, when weekday volume returns, carries for a day or two.

Two things separate this from a rolling-range breakout:

- **The box is a calendar object.** It is always Saturday plus Sunday, never "the last N bars".
- **The levels cannot drift.** The box is read from a *daily* candle series while decisions run on the *hourly* one.
  All through Monday the last two closed daily candles are Saturday and Sunday, so the entry, the stop and the size
  all refer to the same two numbers however late in the day the order fills.

## Rules

| | |
| --- | --- |
| Market | BTC/USDT spot, long only, no leverage |
| Candles | 1 hour (decisions) and 1 day (box, ATR, trend), UTC |
| Decision | Monday, on the hourly close at 01:00 UTC. Never at any other time. |
| Setup | Box height < 1.5 × daily ATR(14); close above the daily EMA(50); close still below the box high |
| Entry | Buy stop-market 0.05% above the box high |
| Order expiry | Cancelled at Monday 23:00 UTC if it has not filled |
| Stop | Box low, resting at the venue as a stop-market order |
| Time stop | Closed at market 48 hourly bars after the entry |
| Target | None |
| Size | 1% of the free balance at risk between entry and box low, and never more than 50% of the balance |
| Exposure | One position at a time. No averaging, no pyramiding. |

01:00 is used rather than 00:00 because Sunday's daily candle and the 23:00–00:00 hourly candle close at the same
instant. Waiting one hour means the box never depends on which of the two is processed first.

## Reproduce

Engine 1.0.1, commit `9a6856b`. Needs Python 3 (standard library only) and about 3 MB of downloads. Run from the
repository root:

```sh
P=examples/community/yipchiuwong-weekend-box
MARKET=bx-market:v2/BINANCE/BTCUSDT
CANDLES=bx-candle:v2/BINANCE/BTCUSDT

python3 $P/prepare_data.py --out weekend-box-data

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path weekend-box-data/catalog --file weekend-box-data/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path weekend-box-data/catalog --file weekend-box-data/btcusdt-1h.csv --kind bars --instrument $MARKET --candle-series $CANDLES/hour/1/last/provider --timestamp-format unix_ms
dotnet run --project src/Bytex.Cli -- catalog import-csv --path weekend-box-data/catalog --file weekend-box-data/btcusdt-1d.csv --kind bars --instrument $MARKET --candle-series $CANDLES/day/1/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- documents validate --document $P/strategy.json --catalog weekend-box-data/catalog
dotnet run --project src/Bytex.Cli -- backtest --config $P/backtest.json --output ./reports
dotnet run --project src/Bytex.Cli -- backtest --config $P/periods.json --output ./reports
```

Run the import commands once: importing into a catalog that already holds the candles is not needed for a rerun.

**Data.** Binance's public archive, `data.binance.vision`, monthly BTCUSDT 1h spot files, January 2022 to November 2026.
The script checks each of the 59 files against the SHA-256 Binance publishes for it and aggregates the daily candles
from the hourly ones. No account or key is needed. One hour is missing from the archive itself. Expected output:

```
a4d3aabeb3bbfa6c9d8ce2dd75546d84573162955addab8bbe7b7739f72c7a11 btcusdt-1h.csv 43079 rows
8cae1794e44c846dc76265334e293908801ff911ec613369a4b4511c32068618 btcusdt-1d.csv 1795 rows
```

**Assumptions.** 100,000 USDT starting cash; 0.1% maker and taker fee; every market fill slips one tick against the
order (`probSlippage` 1, seed 7); candles are walked open, nearer extreme, farther extreme, close; any open position is
closed at the end of the run.

## Results

All figures are USDT, after fees. `result.json` is the engine's output for the full run.

| | Full run | Tuning | Holdout |
| --- | ---: | ---: | ---: |
| Period | 2022-01 to 2026-11 | 2022 to 2024 | 2025-01 to 2026-11 |
| Final balance | 105,450.88516262 | 113,374.16877614 | 93,868.42353573 |
| Return | +5.45% | +13.37% | -6.13% |
| Closed trades | 56 | 38 | 17 |
| Win rate | 37.5% | 44.7% | 23.5% |
| Profit factor | 1.19 | 1.84 | 0.42 |
| Max drawdown | 9.07% | 4.99% | 6.72% |
| Fees paid | 4,460.13 | 2,795.49 | 1,381.70 |

The full run has one more trade than the two periods together because the holdout starts cold and spends its first
50 days warming up the EMA. That trade, on 2025-01-06, lost another 1,035.08.

Quick checks on the full run: 196 orders, 107 of them entries, of which 56 filled and 51 expired unfilled on Monday
night. 33 trades ended on the time stop and 23 on the protective stop. The worst trade lost 1,247.47.

### How the parameters were chosen

24 combinations were run on 2022–2024: box limit 1, 1.5, 2 and 5 ATR; trend EMA 20, 50 and 100; hold 48 and 96 hours.
The same 24 were run with the stop at the middle of the box. Submitted values are from the middle of the grid, not its
best cell.

- All 24 variants with the stop at the box low were profitable in tuning, from +7.8% to +17.8%. The submitted one
  made +13.4%.
- A 48 hour hold gave a higher profit factor than 96 hours in every pair.
- **The "quiet box" filter did not earn its place on returns.** Loosening it to 5 ATR, which is close to no filter,
  gave +13.8% against +13.4%. It stays as a risk rule, because it bounds how far away the stop can be.

One early draft (stop at mid-box, 96 hour hold) was run over the whole history before the split was made, and came out
flat. So the holdout was not completely unseen. No parameter was changed after the holdout run of the submitted version.

## Known limits

- 17 holdout trades is a small sample, but nothing in it supports the hypothesis for 2025–2026.
- `risk.exit` places the stop on the first hourly close after the fill, so a trade can be unprotected for up to an hour.
- A stop-market entry on a real book can slip by far more than one tick in a fast move.
- A loss can exceed 1% of the balance: fees, slippage and the gap from trigger to fill come on top of the planned risk.
- The strategy holds a position about 5% of the time. It is one small component, not a portfolio.

Not investment advice.
