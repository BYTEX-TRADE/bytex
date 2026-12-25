# Gold Switch

**Does waiting for a BTC-to-gold price ratio to enter an outer quartile improve a switch between spot markets?** In this sample the slower rule earned 6.29%. The simpler relative-return control earned 22.85% with a shallower drawdown.

## Decisions

1. Use the ratio of BTCUSDT to PAXGUSDT at each shared UTC midnight. Count how many of the previous 56 ratios are strictly lower. This is BTC's support count. PAXG gets the complement, including ties. Comparing cross products avoids rounding the ratio.
2. At least 42 supporting dates and a positive 56-day return in USDT qualify an asset. Hold cash if neither qualifies. A switch requires a sale and a later fresh signal from cash.
3. Sell if support falls below 14 dates, the holding's USDT return over the window becomes nonpositive, or its midnight close falls at least 15% from its highest midnight close since the entry signal.

On 20 September 2025 the ratio beat 12 prior observations. PAXG had 44 votes and a 10.20% USDT gain. The position closed on 12 December for 800.40 USDT net. Omitting that one position left **−1.44%**. Across all 12 positions PAXG contributed +950.73 USDT and BTC contributed −321.68 USDT.

The control buys the larger positive 56-day return, skipping ties, and sells if the holding loses its lead, loses its absolute gain or hits the same trail. One of its orders needed more than one fill. PAXG is a token with liquidity and issuer risks. See the [issuer's terms](https://www.paxos.com/terms-and-conditions/pax-gold-terms-conditions).

## Replay

Binance spot, BTCUSDT and PAXGUSDT, completed hourly bars. Start with 10,000 USDT in a dedicated cash account. Warm up for 100 days from 23 September 2024. Trade from 1 January 2025 through 30 November 2026 UTC. Request a full exit at the final midnight on 1 December.

| Rule | Fills | Net return | Max drawdown |
| --- | ---: | ---: | ---: |
| Gold Switch | 24 | +6.29% | 18.71% |
| Direct relative return | 25 | +22.85% | 14.34% |
| 30 bp per fill | 24 | +3.76% | 19.21% |
| Six-hour lag | 24 | +9.87% | 16.45% |
| 42 observations | 38 | +23.02% | 13.77% |
| 70 observations | 22 | -6.15% | 24.63% |

The [submitted report](result.json) closed 12 positions, paid 125.18470806 USDT in commissions and finished flat at **10629.04651064 USDT**. Drawdown uses the running peak of hourly equity. The [trade ledger](trades.csv) and [scenario totals](runs.csv) are smaller than the full report.

- Decide only on matching midnights and wait one hour. A missing execution frame expires a buy. A sale waits for liquidity. Ignore duplicate, stale and revised bars. A missed midnight extends the lookback in calendar time. Only a change from no candidate or a different candidate can trigger a purchase. A repeated winner stays ineligible even if the previous position has closed.
- Size the order at half the free USDT balance divided by the delayed close. Round down to 0.00001 BTC or 0.0001 PAXG. The simulated tick is 0.01 USDT and the minimum purchase is 5 USDT. Hold one position at a time with no additions, leverage, shorts or cash yield.
- Market orders pay 10 bp per fill and use the engine's adverse price halfway from the close to the high on buys or the low on sells. Use OHLC path, seed 42, zero probability of an extra tick and at most 10% of bar volume. A remainder can continue on later bars. A daily trail cannot guarantee a maximum loss.

This is a historical experiment. A larger search on data through 2022 and validation in 2023–24 informed the choice of parameters. I fixed the rule before computing its 2025–26 test. Earlier studies had used some of the same data. The nearby windows are diagnostics. The omission calculation keeps other trading dates fixed and recomputes position sizes and fees.

## Reproduce from the repository root

Use Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`, .NET 10 and Python 3.11+ with the standard library. Tested on Linux with SDK 10.0.116 and Python 3.12. No API key or account is needed.

```sh
sh examples/community/astrorehan-gold-switch/verify.sh
```

[fetch.py](fetch.py) downloads 54 [Binance monthly spot ZIPs](https://github.com/binance/binance-public-data) for September 2024 through November 2026. It checks publisher and [pinned archive digests](months.sha256), normalizes millisecond and microsecond timestamps to the end of the hour, and verifies [both normalized inputs](hourly.sha256). Each symbol supplies 19,704 consecutive hours, of which the configuration reads 19,176.

[Checks.cs](Checks.cs) tests the [signal](Signal.cs) and eleven synthetic engine paths. [replay.py](replay.py) checks every primary fill and hourly mark against a separate decimal model. It runs 7 CLI cases, including a reversal of data feed order, and compares both primary reports to the saved JSON excluding only `runStarted`, `runFinished` and `elapsedSeconds`.

For only the submitted [configuration](backtest.json), use these commands in a fresh checkout instead. The catalog builder refuses to overwrite an existing catalog. The [C# plugin](GoldSwitch.cs) is loaded by type name.

```sh
ex=examples/community/astrorehan-gold-switch
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/GoldSwitch.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/base"
```

The generated report is under `obj/base/gold-switch/result.json`.
