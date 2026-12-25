# Weekly Stress

**Would the recent gain survive another bad week?** The strategy requires a positive margin after adding the mean of the worst recent weekly returns. The margin on the most profitable entry was just 0.14 percentage points.

## Decisions

1. For each of BTCUSDT and ETHUSDT, use 57 synchronized UTC midnight prices. The most recent close divided by the oldest, minus one, gives the 56-day return. Within this span there are 50 overlapping seven-day returns.
2. Add the arithmetic mean of the five lowest weekly returns to the 56-day return. More generally take the lowest `floor(window / 10)` weekly observations. A negative mean reduces the score. A positive one adds to it. Enter the larger strictly positive score. BTC wins ties.
3. Exit if the holding's 56-day return becomes nonpositive or its midnight close falls at least 15% below its highest midnight close since the entry signal. A score that turns negative by itself does not trigger an exit.

On 31 July 2026 ETH had gained 8.332% over 56 days. The worst five weeks averaged roughly −8.192%. The ETH trade made 1,340.39 USDT by 17 October, against 1,354.32 USDT for the whole run. Omitting that one position left **+0.53%**. Both neighboring lookbacks in the table lost money. The overlapping weekly observations are dependent, and this score cannot bound the next loss.

The control removes the weekly adjustment, keeping the positive-return gate, same exit and order policy.

## Replay

Binance spot, BTCUSDT and ETHUSDT, completed hourly bars. Start with 10,000 USDT in a dedicated cash account. Warm up for 100 days from 23 September 2024. Trade from 1 January 2025 through 30 November 2026 UTC. Request a full exit at the final midnight on 1 December.

| Rule | Fills | Net return | Max drawdown |
| --- | ---: | ---: | ---: |
| Weekly Stress | 18 | +13.54% | 11.16% |
| No weekly adjustment | 34 | +3.25% | 17.06% |
| 30 bp per fill | 18 | +11.51% | 11.70% |
| Six-hour lag | 18 | +15.22% | 10.52% |
| 42 observations | 26 | -2.51% | 20.84% |
| 70 observations | 14 | -2.00% | 23.13% |

The [submitted report](result.json) closed 9 positions, paid 94.58829153 USDT in commissions and finished flat at **11354.32109237 USDT**. Drawdown uses the running peak of hourly equity. The [trade ledger](trades.csv) and [scenario totals](runs.csv) are smaller than the full report.

- Decide only on matching midnights and wait one hour. A missing execution frame expires a buy. A sale waits for liquidity. Ignore duplicate, stale and revised bars. A missed midnight extends the lookback in calendar time. Only a change from no candidate or a different candidate can trigger a purchase. A repeated winner stays ineligible even if the previous position has closed.
- Size the order at half the free USDT balance divided by the delayed close. Round down to 0.00001 BTC or 0.0001 ETH. The simulated tick is 0.01 USDT and the minimum purchase is 5 USDT. Hold one position at a time with no additions, leverage, shorts or cash yield.
- Market orders pay 10 bp per fill and use the engine's adverse price halfway from the close to the high on buys or the low on sells. Use OHLC path, seed 42, zero probability of an extra tick and at most 10% of bar volume. A remainder can continue on later bars. A daily trail cannot guarantee a maximum loss.

This is a historical experiment. A larger search on data through 2022 and validation in 2023–24 informed the choice of parameters. I fixed the rule before computing its 2025–26 test. Earlier studies had used some of the same data. The nearby windows are diagnostics. The omission calculation keeps other trading dates fixed and recomputes position sizes and fees.

## Reproduce from the repository root

Use Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET 10 and Python 3.11+ with the standard library. Tested on Linux with SDK 10.0.116 and Python 3.12. No API key or account is needed.

```sh
sh examples/community/astrorehan-weekly-stress/verify.sh
```

[fetch.py](fetch.py) downloads 54 [Binance monthly spot ZIPs](https://github.com/binance/binance-public-data) for September 2024 through November 2026. It checks publisher and [pinned archive digests](months.sha256), normalizes millisecond and microsecond timestamps to the end of the hour, and verifies [both normalized inputs](hourly.sha256). Each symbol supplies 19,704 consecutive hours, of which the configuration reads 19,176.

[Checks.cs](Checks.cs) tests the [signal](Signal.cs) and eleven synthetic engine paths. [replay.py](replay.py) checks every primary fill and hourly mark against a separate decimal model. It runs 7 CLI cases, including a reversal of data feed order, and compares both primary reports to the saved JSON excluding only `runStarted`, `runFinished` and `elapsedSeconds`.

For only the submitted [configuration](backtest.json), use these commands in a fresh checkout instead. The catalog builder refuses to overwrite an existing catalog. The [C# plugin](WeeklyStress.cs) is loaded by type name.

```sh
ex=examples/community/astrorehan-weekly-stress
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/WeeklyStress.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/base"
```

The generated report is under `obj/base/weekly-stress/result.json`.
