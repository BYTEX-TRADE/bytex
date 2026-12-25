# Entry Cohorts

**Would the same asset win from many possible entry dates?** On 27 July 2026 ETH was down 2.61% from the oldest date in the window. It nevertheless beat BTC and cash from 54 of the other comparisons in the 56-date test.

## Decisions

1. Use each of the 56 prior shared UTC midnights as a hypothetical purchase date for BTCUSDT and ETHUSDT. Compare each asset's gross return from that date with one and with the other asset's gross return from the same date.
2. Count a win only if both comparisons are strictly positive for the asset. Require at least 90% of the dates, or 51 out of 56. The two markets cannot both clear that threshold.
3. Exit when fewer than half the dates still qualify, or at a midnight close at least 10% below the highest midnight close since the entry signal. Exactly 28 winning dates keep a position open unless the trail fires.

The July ETH position earned 1,807.56 USDT by 5 October. Skipping it left **−8.78%**. The rule also had a larger drawdown than a control that buys the highest positive 56-day return and exits when that return becomes nonpositive or hits the same trail. All hypothetical purchases share today's closing mark. They are not independent trials.

## Replay

Binance spot, BTCUSDT and ETHUSDT, completed hourly bars. Start with 10,000 USDT in a dedicated cash account. Warm up for 100 days from 23 September 2024. Trade from 1 January 2025 through 30 November 2026 UTC. Request a full exit at the final midnight on 1 December.

| Rule | Fills | Net return | Max drawdown |
| --- | ---: | ---: | ---: |
| Entry Cohorts | 24 | +9.30% | 27.66% |
| Single starting date | 36 | +1.97% | 16.63% |
| 30 bp per fill | 24 | +6.69% | 28.68% |
| Six-hour lag | 24 | +8.94% | 26.94% |
| 42 observations | 34 | -11.79% | 29.15% |
| 70 observations | 20 | +4.42% | 16.92% |

The [submitted report](result.json) closed 12 positions, paid 122.30187299 USDT in commissions and finished flat at **10929.74812981 USDT**. Drawdown uses the running peak of hourly equity. The [trade ledger](trades.csv) and [scenario totals](runs.csv) are smaller than the full report.

- Decide only on matching midnights and wait one hour. A missing execution frame expires a buy. A sale waits for liquidity. Ignore duplicate, stale and revised bars. A missed midnight extends the lookback in calendar time. Only a change from no candidate or a different candidate can trigger a purchase. A repeated winner stays ineligible even if the previous position has closed.
- Size the order at half the free USDT balance divided by the delayed close. Round down to 0.00001 BTC or 0.0001 ETH. The simulated tick is 0.01 USDT and the minimum purchase is 5 USDT. Hold one position at a time with no additions, leverage, shorts or cash yield.
- Market orders pay 10 bp per fill and use the engine's adverse price halfway from the close to the high on buys or the low on sells. Use OHLC path, seed 42, zero probability of an extra tick and at most 10% of bar volume. A remainder can continue on later bars. A daily trail cannot guarantee a maximum loss.

This is a historical experiment. A larger search on data through 2022 and validation in 2023–24 informed the choice of parameters. I fixed the rule before computing its 2025–26 test. Earlier studies had used some of the same data. The nearby windows are diagnostics. The omission calculation keeps other trading dates fixed and recomputes position sizes and fees.

## Reproduce from the repository root

Use Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET 10 and Python 3.11+ with the standard library. Tested on Linux with SDK 10.0.116 and Python 3.12. No API key or account is needed.

```sh
sh examples/community/astrorehan-entry-cohorts/verify.sh
```

[fetch.py](fetch.py) downloads 54 [Binance monthly spot ZIPs](https://github.com/binance/binance-public-data) for September 2024 through November 2026. It checks publisher and [pinned archive digests](months.sha256), normalizes millisecond and microsecond timestamps to the end of the hour, and verifies [both normalized inputs](hourly.sha256). Each symbol supplies 19,704 consecutive hours, of which the configuration reads 19,176.

[Checks.cs](Checks.cs) tests the [signal](Signal.cs) and eleven synthetic engine paths. [replay.py](replay.py) checks every primary fill and hourly mark against a separate decimal model. It runs 7 CLI cases, including a reversal of data feed order, and compares both primary reports to the saved JSON excluding only `runStarted`, `runFinished` and `elapsedSeconds`.

For only the submitted [configuration](backtest.json), use these commands in a fresh checkout instead. The catalog builder refuses to overwrite an existing catalog. The [C# plugin](EntryCohorts.cs) is loaded by type name.

```sh
ex=examples/community/astrorehan-entry-cohorts
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/EntryCohorts.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/base"
```

The generated report is under `obj/base/entry-cohorts/result.json`.
