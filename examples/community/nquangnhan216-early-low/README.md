# Early low

A C# strategy for one question: **if a week has already made its low on Monday, is the rest of it worth holding?**

It is not, on six years of BTC/USDT. The run loses 14.45%. The hunch behind it is true: weeks that rise do set their
low on Monday far more often than weeks that fall, 61% against 10%. It is no use on Thursday: price was higher at the
end of the week in 48% of the weeks the rule picks and in 49% of the weeks it skips.

The rules were written down before any price was looked at and were not changed afterwards.

## The idea

A week that is going to close well above where it began has little room to make its low late, so its low should come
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
| Stop | Stop-market at Monday's low, sent for each part of the entry as it fills |
| Exit | Market sell on the candle that closes Monday 00:00 UTC, if the stop has not been hit. If that candle is missing, on the next one |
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

The control and the unit tests:

```sh
dotnet run --project src/Bytex.Cli -- --plugins examples/community/nquangnhan216-early-low/bin/Debug/net10.0 backtest --config examples/community/nquangnhan216-early-low/backtest-control.json --output ./reports
dotnet test examples/community/nquangnhan216-early-low/tests
```

Import the candles once, into a catalog that does not exist yet.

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
differences. It also prints the tables below.

| Year (of exit) | Trades | Stopped | P&L |
|---|---:|---:|---:|
| 2021 | 21 | 5 | -364.79 |
| 2022 | 19 | 2 | -667.80 |
| 2023 | 19 | 2 | 210.72 |
| 2024 | 23 | 4 | 171.70 |
| 2025 | 16 | 3 | -196.79 |
| 2026 | 17 | 5 | -598.27 |

## Why it loses

**The premise holds and the forecast does not.** Whole weeks only, BTC and ETH:

| | BTC | ETH |
|---|---:|---:|
| Weeks that rose with their low on Monday | 93 of 153 (61%) | 85 of 149 (57%) |
| Weeks that fell with their low on Monday | 15 of 155 (10%) | 13 of 159 (8%) |
| Price higher on Sunday night than on Thursday, weeks the rule picks | 55 of 115 (48%) | 59 of 112 (53%) |
| Price higher on Sunday night than on Thursday, weeks it skips | 95 of 193 (49%) | 94 of 196 (48%) |

The first two rows look like a signal, but they sort weeks by how they ended. The last two ask what was knowable on
Thursday, and there the difference is gone.

**Where the money goes.** Average per BTC trade, in basis points (0.01%) of the decision close:

| | |
|---|---:|
| Price move from the decision to the exit, stop included | -23.5 |
| Candle fills (half the distance to the high or the low) | -33.7 |
| Fees, 0.1% each way | -20.0 |
| **Net** | **-77.2** |

The price move is negative before anything is paid, so cheaper trading does not rescue it. With fees set to zero the
same run still loses 10.86%.

## Is it the rule or the market?

A losing rule can still be a useful filter. `backtest-control.json` sets `requireSignal` to `false`: it enters
**every** week at the same time, with the same sizing and exit, and stops at the week's low so far, which is Monday's
low in every week the rule would pick. ETH/USDT was run with the BTC rules unchanged (`ethusdt.json` is the instrument).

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

## What was run

So that the result can be discounted fairly, this is everything:

1. The rule on BTC, and the control on BTC. The rule and the control on ETH.
2. After seeing those: the rule on BTC with zero fees, and with `barExecution` set to `highFirst` and to `lowFirst`.
   The last two give the submitted figures to the last digit, so the result does not rest on which extreme of a candle
   came first.
3. The premise table and the cost table, computed from the same trades and candles.

No other weekday, hour, range filter, stop or size was tried.

## Limits

- One exchange and two coins that move together. ETH is a second look, not independent evidence.
- 115 trades are enough to show there is no large edge, not enough to rule out a small one.
- The standard errors treat trades as independent.
- The candle fill is an estimate, and here it costs more than the fees. A real order of this size would usually pay less.
- A loss can exceed 1% of the account: fees, the entry fill and a gap through the stop come on top. The unit tests
  include that case.

This is research, not a strategy to trade.

## Files

| File | |
|---|---|
| `EarlyLowStrategy.cs`, `EarlyLow.csproj` | The strategy, its settings and the plugin |
| `backtest.json`, `result.json` | The submitted run and the engine's unedited result |
| `backtest-control.json` | The same run without the signal |
| `btcusdt.json`, `ethusdt.json` | Instrument definitions |
| `fetch_data.py` | Downloads and verifies the candles |
| `verify.py` | Recomputes every trade without the engine, and prints the tables above |
| `tests/` | One or two weeks of candles per test, with the outcome worked out by hand: entry, stop, gap, sizing, missing candles, control |
