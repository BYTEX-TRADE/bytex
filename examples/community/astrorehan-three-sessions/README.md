# Three Sessions

**Does a positive trend extend across all three parts of a UTC day?** This example ranks BTCUSDT and ETHUSDT by the weakest of three return sums. An unusually strong session cannot compensate for a losing one.

## Decisions

1. Measure the simple returns between the exact UTC boundaries 00–08, 08–16 and 16–24. Accumulate each session separately over the last 56 daily observations. Omit an incomplete day for that market. A missing boundary cannot be borrowed from yesterday.
2. Require all three sums to be strictly positive. Choose the asset with the higher minimum session sum. BTC wins ties. A flat session vetoes entry.
3. Exit when fewer than two session sums remain positive, or the holding's midnight close falls at least 20% from its highest midnight close since the entry signal. Two positive sums suffice to stay in an existing position.

On 17 August 2026 the session sums for ETH were +0.584, +9.602 and +0.598 percentage points. The position made 1,370.54 USDT by 17 October. Omitting it left **−5.32%**. The BTC entry on 22 May 2026 lost 713.12 USDT. The result also changed sign at the 70-day lookback.

The control uses the larger positive return over the entire window and exits on a nonpositive return or the same trail. This compares the full decision rules, including their different exit signals.

## Replay

Binance spot, BTCUSDT and ETHUSDT, completed hourly bars. Start with 10,000 USDT in a dedicated cash account. Warm up for 100 days from 23 September 2024. Trade from 1 January 2025 through 30 November 2026 UTC. Request a full exit at the final midnight on 1 December.

| Rule | Fills | Net return | Max drawdown |
| --- | ---: | ---: | ---: |
| Three Sessions | 20 | +8.20% | 17.32% |
| Whole-window return | 34 | +3.25% | 17.06% |
| 30 bp per fill | 20 | +6.05% | 18.15% |
| Six-hour lag | 20 | +11.24% | 14.68% |
| 42 observations | 26 | +3.88% | 16.53% |
| 70 observations | 12 | -3.75% | 16.08% |

The [submitted report](result.json) closed 10 positions, paid 102.91551972 USDT in commissions and finished flat at **10819.60445488 USDT**. Drawdown uses the running peak of hourly equity. The [trade ledger](trades.csv) and [scenario totals](runs.csv) are smaller than the full report.

- Decide only on matching midnights and wait one hour. A missing execution frame expires a buy. A sale waits for liquidity. Ignore duplicate, stale and revised bars. A missed midnight extends the lookback in calendar time. Only a change from no candidate or a different candidate can trigger a purchase. A repeated winner stays ineligible even if the previous position has closed.
- Size the order at half the free USDT balance divided by the delayed close. Round down to 0.00001 BTC or 0.0001 ETH. The simulated tick is 0.01 USDT and the minimum purchase is 5 USDT. Hold one position at a time with no additions, leverage, shorts or cash yield.
- Market orders pay 10 bp per fill and use the engine's adverse price halfway from the close to the high on buys or the low on sells. Use OHLC path, seed 42, zero probability of an extra tick and at most 10% of bar volume. A remainder can continue on later bars. A daily trail cannot guarantee a maximum loss.

This is a historical experiment. A larger search on data through 2022 and validation in 2023–24 informed the choice of parameters. I fixed the rule before computing its 2025–26 test. Earlier studies had used some of the same data. The nearby windows are diagnostics. The omission calculation keeps other trading dates fixed and recomputes position sizes and fees.

## Reproduce from the repository root

Use Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET 10 and Python 3.11+ with the standard library. Tested on Linux with SDK 10.0.116 and Python 3.12. No API key or account is needed.

```sh
sh examples/community/astrorehan-three-sessions/verify.sh
```

[fetch.py](fetch.py) downloads 54 [Binance monthly spot ZIPs](https://github.com/binance/binance-public-data) for September 2024 through November 2026. It checks publisher and [pinned archive digests](months.sha256), normalizes millisecond and microsecond timestamps to the end of the hour, and verifies [both normalized inputs](hourly.sha256). Each symbol supplies 19,704 consecutive hours, of which the configuration reads 19,176.

[Checks.cs](Checks.cs) tests the [signal](Signal.cs) and eleven synthetic engine paths. [replay.py](replay.py) checks every primary fill and hourly mark against a separate decimal model. It runs 7 CLI cases, including a reversal of data feed order, and compares both primary reports to the saved JSON excluding only `runStarted`, `runFinished` and `elapsedSeconds`.

For only the submitted [configuration](backtest.json), use these commands in a fresh checkout instead. The catalog builder refuses to overwrite an existing catalog. The [C# plugin](ThreeSessions.cs) is loaded by type name.

```sh
ex=examples/community/astrorehan-three-sessions
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/ThreeSessions.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/base"
```

The generated report is under `obj/base/three-sessions/result.json`.
