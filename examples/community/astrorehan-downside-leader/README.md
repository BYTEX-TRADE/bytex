# Downside Leader

**Does ranking two rising markets by their worst days change what gets bought?** The rank chose BTC for every entry in this replay. Replacing it with a fixed BTC choice after the same joint filter reproduced all 26 fills. Removing ETH from the filter changed the return from +12.43% to −6.38%.

## Decisions

1. At each shared UTC midnight, require positive 56-day returns in both BTCUSDT and ETHUSDT. Rank the 56 dates by the sum of the two daily simple returns, lowest first. Break ties by earlier date.
2. Keep the worst fifth, rounded down to 11 dates. Buy the asset with the higher sum of its own returns on those dates. BTC wins ties. A new flat evaluation can enter even if the winner has not changed.
3. Exit if the holding's 56-day gain disappears, the product of both gross price ratios falls to one or below, or the holding closes at least 20% below its highest midnight close since the entry signal.

For example, on 18 August 2026 BTC was up 0.80% over 56 days and ETH was up 10.73%. Their bad-day sums were −23.26 and −29.07 percentage points. The strategy bought BTC an hour later and sold on 23 October for a net 1,288.23 USDT. Skipping that trade left **−0.46%**.

The `momentum` comparison picks the stronger raw return after the joint filter. `first` always buys BTC after that filter. `firstOnly` trades BTC on its own positive return, dropping the ETH entry requirement and joint exit. All three keep the same trailing rule. The fixed choice is the more informative comparison here.

## Replay

Binance spot, BTCUSDT and ETHUSDT, completed hourly bars. Start with 10,000 USDT in a dedicated cash account. Warm up for 100 days from 23 September 2024. Trade from 1 January 2025 through 30 November 2026 UTC. Request a full exit at the final midnight on 1 December.

| Rule | Fills | Net return | Max drawdown |
| --- | ---: | ---: | ---: |
| Downside Leader | 26 | +12.43% | 11.70% |
| Joint filter, raw leader | 28 | -5.05% | 21.35% |
| Joint filter, always BTC | 26 | +12.43% | 11.70% |
| BTC alone | 40 | -6.38% | 19.12% |
| 30 bp per fill | 26 | +9.53% | 13.11% |
| Six-hour lag | 26 | +15.14% | 11.48% |
| 42 observations | 46 | -0.25% | 14.98% |
| 70 observations | 14 | +15.63% | 9.13% |

The [submitted report](result.json) closed 13 positions, paid 133.71359260 USDT in commissions and finished flat at **11242.60315790 USDT**. Drawdown uses the running peak of hourly equity. The [trade ledger](trades.csv) and [scenario totals](runs.csv) are smaller than the full report.

- Decide only on matching midnights and wait one hour. A missing execution frame expires a buy. A sale waits for liquidity. Ignore duplicate, stale and revised bars. A missed midnight extends the lookback in calendar time.
- Size the order at half the free USDT balance divided by the delayed close. Round down to 0.00001 BTC or 0.0001 ETH. The simulated tick is 0.01 USDT and the minimum purchase is 5 USDT. Hold one position at a time with no additions, leverage, shorts or cash yield.
- Market orders pay 10 bp per fill and use the engine's adverse price halfway from the close to the high on buys or the low on sells. Use OHLC path, seed 42, zero probability of an extra tick and at most 10% of bar volume. A remainder can continue on later bars. A daily trail cannot guarantee a maximum loss.

This is a historical experiment. A larger search on data through 2022 and validation in 2023–24 informed the choice of parameters. I fixed the rule before computing its 2025–26 test. Earlier studies had used some of the same data. The nearby windows are diagnostics. The omission calculation keeps other trading dates fixed and recomputes position sizes and fees.

## Reproduce from the repository root

Use Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET 10 and Python 3.11+ with the standard library. Tested on Linux with SDK 10.0.116 and Python 3.12. No API key or account is needed.

```sh
sh examples/community/astrorehan-downside-leader/verify.sh
```

[fetch.py](fetch.py) downloads 54 [Binance monthly spot ZIPs](https://github.com/binance/binance-public-data) for September 2024 through November 2026. It checks publisher and [pinned archive digests](months.sha256), normalizes millisecond and microsecond timestamps to the end of the hour, and verifies [both normalized inputs](hourly.sha256). Each symbol supplies 19,704 consecutive hours, of which the configuration reads 19,176.

[Checks.cs](Checks.cs) tests the [signal](Signal.cs) and eleven synthetic engine paths. [replay.py](replay.py) checks every primary fill and hourly mark against a separate decimal model. It runs 9 CLI cases, including a reversal of data feed order, and compares both primary reports to the saved JSON excluding only `runStarted`, `runFinished` and `elapsedSeconds`.

For only the submitted [configuration](backtest.json), use these commands in a fresh checkout instead. The catalog builder refuses to overwrite an existing catalog. The [C# plugin](DownsideLeader.cs) is loaded by type name.

```sh
ex=examples/community/astrorehan-downside-leader
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/DownsideLeader.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/base"
```

The generated report is under `obj/base/downside-leader/result.json`.
