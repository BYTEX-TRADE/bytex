# Rent clock

Market: `BTC/USDT` spot on Binance, long only, cash account (no leverage). Candles: 1 hour. JSON strategy document
(`strategy.json`), no plugin needed.

Most strategies close a slow trade after a fixed number of candles, whatever it is doing, or never. Here a trade pays
rent for the time it uses. The first two days are free. After that it owes profit that grows with the clock: one R per
week, where R is the distance from the entry to its stop. A trade that keeps up may stay. A trade that falls behind is
closed at that hour, even if it is still in profit.

The entry is kept plain on purpose, one fixed moment a week and one trend check, because the exit is what is being tested.

**Result: all five pass marks are met on BTC/USDT, January 2022 to November 2026.** The rules and the marks were published
before the first market run, on 24 December 2026, in [commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-rent-clock).
`strategy.json` has not changed since.

## Rules

- **Entry**: at the hourly close stamped Monday 00:00 UTC, buy at market if the close is above its 672-hour (28-day)
  average and nothing is held. At most one entry a week. A week that starts while a trade is open is skipped.
- **Stop**: 8 x ATR(168) of the hourly candles below the fill, resting at the venue, never moved. That distance is 1 R.
- **Rent**: `owed = (hours held - 48) / 168`, in R. From hour 48 on, close at the first hourly close where open profit in R
  is below `owed`. Examples: at 48 hours it owes 0 R, at 216 hours 1 R, at 384 hours 2 R.
- **Longest hold**: 672 hours (four weeks).
- **Size**: 0.5 % of the free balance at risk between the signal close and the stop, never more than 50 % of the balance.
- One position at a time. No target, no trailing stop, no adding.

The size uses the signal close, while the stop is set from the fill. Rent is judged on hourly closes, so a dip inside an
hour does not end the trade. Orders are plain market orders, which the Engine fills halfway from the close to that
candle's high (buys) or low (sells), so the cost of a fill is not flattered. Fee: 0.1 % per fill.

## Results

100,000 USDT to start. The arms share the entry, stop and size, and differ only in the exit.

| Exit, 2022-01 to 2026-11 | Return | Max drawdown | Trades | Average trade | Average hold | Net USDT per hour held |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **Rent (submitted)** | **+14.96 %** | **4.19 %** | 94 | 0.3111 R | 107 h | **1.493** |
| No rent: hold four weeks or to the stop | +11.62 % | 4.75 % | 51 | 0.4582 R | 319 h | 0.714 |
| Breakeven check: rent that never rises | +15.50 % | 4.89 % | 80 | 0.3790 R | 147 h | 1.318 |
| Fixed clock: out after 120 h | -0.83 % | 5.81 % | 125 | -0.0089 R | 95 h | -0.069 |

The fixed clock's 120 hours is the rent run's average holding time in 2018 to 2021 (126.5 h), rounded to a day, as the
published rules say. In those early years the rent run made +19.05 % with a 4.00 % drawdown in 83 trades.

| Pass mark, written before any run | Found | Met |
| --- | --- | --- |
| 1. Average trade at least 0.05 R above the fixed clock | 0.3200 R above | yes |
| 2. Net profit per hour in the market above the no-rent control | 1.493 against 0.714 USDT | yes |
| 3. Maximum drawdown no larger than without rent | 4.19 % against 4.75 % | yes |
| 4. Mark 1 has the same sign on at least 5 of the 7 entry weekdays | 7 of 7 | yes |
| 5. At least 80 closed trades | 94 | yes |

By entry day, rent above fixed clock in average R: Monday 0.320, Tuesday 0.292, Wednesday 0.233, Thursday 0.108, Friday
0.022, Saturday 0.046, Sunday 0.141.

**What it shows.** Asking how a trade is doing beats closing it by the clock alone, whichever day the week starts.

**What it does not show.**

- **The rising rent is not better than the simpler check.** Asking only "is it losing after two days?" ended with slightly
  more money and a higher average trade. The rent run had the smaller drawdown and earned more per hour held. No mark
  compared these two, and most of the gain comes from the check at 48 hours.
- **One trade made half of the profit.** The entry of 9 January 2023 returned 15.76 R, or 7,820 of the 14,960 USDT. The same
  move was caught by every arm. Without that week, rent still beats the fixed clock (0.145 R against -0.068 R) and
  the no-rent run per hour held (0.764 against 0.250 USDT).
- **It is not a way to beat holding Bitcoin.** The account held coin worth 3.1 % of equity on average. Bitcoin itself rose
  29 % over the same period, with a 67 % fall on the way.
- **It does cut winners.** This was named beforehand as the likeliest way to fail:

```text
The ten largest winners without rent, and the trade the rent run opened at the same hour:
  2023-01-09: +15.76 R in 672 h; with rent +15.76 R in 672 h
  2024-10-28: +10.44 R in 672 h; with rent +0.29 R in 115 h
  2024-02-12: +9.67 R in 672 h; with rent +1.20 R in 272 h
  2023-10-23: +5.96 R in 672 h; with rent no trade opened then
  2025-04-14: +3.40 R in 672 h; with rent -0.06 R in 48 h
  2026-04-13: +3.34 R in 672 h; with rent +1.71 R in 352 h
  2023-11-27: +3.22 R in 672 h; with rent +0.02 R in 69 h
  2025-06-30: +2.80 R in 672 h; with rent -0.81 R in 48 h
  2022-07-18: +1.86 R in 672 h; with rent +0.54 R in 171 h
  2024-09-16: +1.08 R in 672 h; with rent +0.00 R in 62 h
```

The full output is in `evidence/results/marks.txt`. Independent replay of the submitted run (`tool check`), which rebuilds
cash and coin from the fills alone:

```text
bars 43080, fills 188, start equity 100000.00, replayed end equity 114960.28 USDT, average exposure 3.1 %
PASS equity curve: 43080 points compared, largest gap 0 USDT
PASS fills inside their candle: 188 of 188
PASS no borrowing: lowest cash 75785.94 USDT, lowest coin 0 BTC
```

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root (the same lines work in PowerShell):

```sh
dotnet run --project src/Bytex.Cli -c Release -- documents validate --document examples/community/sireadell-rent-clock/strategy.json

# the data: Binance's public archive, each file checked against the SHA-256 published beside it. No account needed
dotnet run --project examples/community/sireadell-rent-clock/tool -c Release -- binance --symbol BTCUSDT --out ./data/rent-clock/binance --catalog ./data/rent-clock/catalog

# the submitted run, then an independent replay of it
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-rent-clock/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-rent-clock/tool -c Release -- check --result reports/sireadell-rent-clock/result.json --catalog ./data/rent-clock/catalog --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider

# the early years, which set the fixed clock's length
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-rent-clock/evidence/early.json
dotnet run --project examples/community/sireadell-rent-clock/tool -c Release -- marks --result ./data/rent-clock/reports/sireadell-rent-clock-early/result.json

# the controls, the other six weekdays, then the marks
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-rent-clock/evidence/arms.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning backtest --config examples/community/sireadell-rent-clock/evidence/days.json
dotnet run --project examples/community/sireadell-rent-clock/tool -c Release -- marks --reports ./data/rent-clock/reports
```

The importer should print 107 files, 78,024 candles, 28 gaps and the candle fingerprint
`6a09d9a1ef3bc52dec09229fc5e9148c18882ae2a74ee2993aa8d1b9bf85c233`. Candles are stamped at the end of their hour.

## Files

| File | What it is |
| --- | --- |
| `strategy.json` | the strategy document |
| `backtest.json`, `result.json` | the submitted run and the Engine's result of it (written without indentation, to save space) |
| `evidence/early.json` | the same document on 2018 to 2021 |
| `evidence/arms.json` | the submitted settings and the three controls |
| `evidence/days.json` | rent and fixed clock on Tuesday to Sunday. It holds a copy of `strategy.json`, because a batch can only change a weekday inside an embedded document |
| `evidence/results/` | the output of `marks` and `check` |
| `tool/` | `binance` builds the catalog, `check` replays a result, `marks` scores the trades and judges the marks |

## Limits

- **One of nine.** Nine rules were frozen together in that commit and all nine were then run. Three met their marks
  (`168-clocks`, `shuffle-test`, `rent-clock`) and six did not. With nine tries, one pass by luck is more likely than with one.
- **Not an unseen history.** BTCUSDT hourly candles of these years were used before in our entry #3844. This rule was never
  run on them before the marks were published.
- **One coin.** The marks were written for BTCUSDT only and no other coin was run.
- **Few trades.** About 20 a year, and a third of them win.
- **Gaps.** A candle that opens below the stop fills at its open, so a loss can be more than 1 R.
- Past prices do not promise future ones.
