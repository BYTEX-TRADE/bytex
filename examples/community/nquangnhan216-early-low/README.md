# Early low

A C# strategy for one question: **if a week has already made its low on Monday, is the rest of it worth holding?**

It is not, on six years of BTC/USDT. The run loses 14.45%, and the weeks the rule picks do no better than the weeks it
skips. The rules were written down before any price was looked at and nothing was changed afterwards, so this is a
result about the idea and not the best of several attempts. It is here because the test is complete and can be repeated.

## The idea

A week that is going to close well above where it began has little room to make its low late, so its low tends to come
early. The strategy turns that around: when Monday's low has survived to Thursday and price is in the upper half of the
week's range, it treats the week as an up week and holds it. Monday's low is also where the idea is plainly wrong, which
makes it the stop.

## Rules

| | |
|---|---|
| Market | Binance spot BTC/USDT, long only |
| Input | One-hour candles stamped with their close. Weeks run Monday 00:00 to Monday 00:00 UTC |
| Decision | Once a week, on the candle that closes Thursday 00:00 UTC |
| Entry | Market buy when both hold: Tuesday and Wednesday did not trade below Monday's low, and the close is above the middle of the week's range so far |
| Stop | Stop-market at Monday's low, sent as soon as the entry fills |
| Exit | Market sell on the candle that ends the week, if the stop has not been hit |
| Size | The smaller of: 1% of the account divided by the distance from the close to the stop, and 98% of the account |
| Exposure | One position at most, no leverage, no adding, flat from Monday to Thursday |
| Skipped | A week whose first candle is missing (its low is unknown) or whose Thursday 00:00 candle is missing |

The 1% is measured from the close to the stop. Fees, slippage and a gap through the stop come on top of it.

## Reproduce it

You need the .NET 10 SDK and Python 3.9 or later (standard library only). Run from the repository root. The engine is
the one at commit `0cc833d`.

```sh
dotnet build examples/community/nquangnhan216-early-low/EarlyLow.csproj
python examples/community/nquangnhan216-early-low/fetch_data.py BTCUSDT 2021-01 2026-11 btcusdt-1h.csv

dotnet run --project src/Bytex.Cli -- catalog add-instrument --path ./catalog-early-low --file examples/community/nquangnhan216-early-low/btcusdt.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog-early-low --file btcusdt-1h.csv --kind bars --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms

dotnet run --project src/Bytex.Cli -- --plugins examples/community/nquangnhan216-early-low/bin/Debug/net10.0 backtest --config examples/community/nquangnhan216-early-low/backtest.json --output ./reports
python examples/community/nquangnhan216-early-low/verify.py btcusdt-1h.csv reports/early-low-btcusdt/result.json
```

**Data.** Binance's public archive at `data.binance.vision`, spot, monthly files, January 2021 to November 2026. No
account is needed. `fetch_data.py` checks every month against the SHA-256 Binance publishes with it. The CSV has 51,826
candles, 14 hours are missing from the archive itself, and its SHA-256 is

```text
445473e895bdc70c762c3070c46486c4d0e284524a7157078378024a145456e6
```

**Assumptions.** 10,000 USDT to start, 0.1% maker and taker fee, the engine's default candle fills: a market order pays
half the distance from the close to the candle's high (or low, to sell), and a stop fills at its trigger unless the
candle opened through it. No random numbers are used, so there is no seed.

## Figures to check

From [`result.json`](result.json), in USDT:

| | |
|---|---:|
| Positions | 115 |
| Orders / fills | 324 / 230 |
| Ending balance | 8,554.76277195 |
| Realized P&L | -1,445.23722805 (-14.45%) |
| Commissions | 378.40064175 |
| Maximum drawdown | 1,653.42102704 (16.20%) |
| Win rate | 37.4% |
| Closed by the stop | 21 |

A second run gives the same file apart from `runStarted`, `runFinished` and `elapsedSeconds`.

`verify.py` works the trades out again from the CSV without the engine and without the strategy's code: entry and exit
time, size and both prices of every position, and the ending balance to the last digit. It prints `OK` or the first
differences, and this table:

| Year (of exit) | Trades | Stopped | P&L |
|---|---:|---:|---:|
| 2021 | 21 | 5 | -364.79 |
| 2022 | 19 | 2 | -667.80 |
| 2023 | 19 | 2 | 210.72 |
| 2024 | 23 | 4 | 171.70 |
| 2025 | 16 | 3 | -196.79 |
| 2026 | 17 | 5 | -598.27 |

## Is it the rule or the market?

A losing rule can still be a useful filter. To see whether it is one, set `requireSignal` to `false`: the strategy then
enters **every** week with the same stop, size and exit. ETH/USDT was run with the BTC rules unchanged
(`ethusdt.json` is the instrument).

| Run | Trades | Ending balance | Max drawdown | Average return per trade, after costs |
|---|---:|---:|---:|---:|
| BTC, rule | 115 | 8,554.76 | 16.20% | -0.77% |
| BTC, every week | 308 | 5,515.71 | 50.46% | -0.70% |
| ETH, rule | 112 | 9,100.71 | 10.96% | -0.93% |
| ETH, every week | 308 | 9,075.81 | 24.67% | -0.66% |

The rule loses less in total because it trades about a third as often, not because it chooses well. The weeks it picked
returned 0.11 points less per trade than the weeks it skipped on BTC (standard error 0.53) and 0.42 points less on ETH
(standard error 0.74). Neither difference can be told from zero.

Holding BTC over the same period, before costs, returned 106%, and ETH 126%.

## What to take from it

- **Do not trade this.** There is no evidence of an edge in it.
- An early low being common in up weeks does not make it a forecast. By Thursday the part of the move that made the low
  early has already happened, and the entry pays for it.
- About 0.2% per round trip goes to fees and more to the candle fill assumption, on a holding period of three to four
  days. A rule in this shape has to clear that first.
- Changing the weekday, the hour or the range filter until the curve rises would be fitting 115 trades. Anyone who tries
  it should keep a period back that they have not looked at.
