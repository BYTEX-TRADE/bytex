# What survives a closer look?

[Main result and setup](README.md) · [Order handling](Reclaim.cs) · [Signal and sizing](Auction.cs)

## Changing the chart interval

Both [Bitstamp](https://www.bitstamp.net/api/) feeds use the same daily decision and six-hour closing deadline. Each runs separately on native BTC/USD bars. A bucket ends every six hours, using the final close, minimum low and sum of volumes. Intrabar stops and the simulator's 0.1% participation limit operate at the **input** frequency. Quarter-hour bars generally contain less volume. This tests execution sensitivity while holding the signal horizon fixed.

| Venue and input | Period UTC | Bars | Trades | Partial buys | Fees USD | Net USD | Max drawdown USD |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Coinbase 6h | Jan 2021–Nov 2026 | 8,640 | 23 | 0 | 4.39 | +106.40 | 47.19 |
| Bitstamp 1h | Jan 2021–Nov 2026 | 51,840 | 24 | 0 | 4.77 | +106.82 | 56.86 |
| Bitstamp 15m | Jan 2021–Nov 2026 | 207,360 | 24 | 3 | 4.04 | +49.72 | 48.75 |
| Bitstamp 1h | Jan 2018–Dec 2020 | 26,304 | 7 | 0 | 1.59 | +271.67 | 84.38 |
| Bitstamp 15m | Jan 2018–Dec 2020 | 105,216 | 7 | 2 | 1.04 | +130.16 | 36.57 |

**One trade explains most of the difference.** On 2023-10-19 the hourly run bought 0.00540581 BTC. The quarter-hour order requested the same amount and bought 0.00041444. Both paid 28,317 and exited at 41,509. Trade P&L fell from 70.94 to 5.44. Two smaller losing trades in June and October 2024 saved 8.40, leaving a net difference of 57.10.

The two Bitstamp resolutions agreed on entry times and trade prices within each period. Some stop times differ. The public candles are not exact resamplings of one another. Grouping by UTC hour gives three OHLC mismatches in the older period and seven in the recent one. Both series cover every interval. Provider-reported zero-volume bars remain in the inputs.

### Test the dependence on one winning trade

The stress calculation uses the existing quantities and timestamps. Pay the full buy limit on each filled order, reduce sale prices by 0.5%, charge 0.2% each way and round only the sum. The last column removes the largest **repriced** winner. This arithmetic cannot predict how fills would change in a real order book.

| Run | Net excluding best USD | Stressed USD | Stressed excluding best USD |
| --- | ---: | ---: | ---: |
| Coinbase 6h | +36.98 | +74.32 | +6.42 |
| Bitstamp 1h recent | +35.88 | +73.24 | +3.86 |
| Bitstamp 15m recent | +0.33 | +19.31 | **-28.73** |
| Bitstamp 1h earlier | +99.36 | +262.23 | +93.15 |
| Bitstamp 15m earlier | +59.86 | +123.92 | +54.57 |

**Passive comparison.** Buying 300 USD worth of BTC at the first Coinbase close (29,240.79), selling at the last (59,539.50) and charging 0.1% each way would have gained 309.94 with 714.59 drawdown at six-hour closes. The strategy spent 24.6% of the period invested. Its time-weighted average capital at entry cost was only 22.04 USD. A passive purchase sized to the unrounded average (22.0356) gained 22.77 with 52.49 drawdown. These are illustrative calculations with fractional quantity. The second size is known only in hindsight.

## Design choices and counterexamples

The first version tried to buy a failed three-day breakdown. The [previous revision](https://github.com/cncpyro/bytex/tree/6ddea1aaee22bb24fdd5ceddb1c730551dc9a219/examples/community/cncpyro-volume-reclaim) waited for volume to clear the former low, rejected a broken setup and capped the buy. Its execution check could inspect the same bar's low before buying at the close, and its market exit could come hours after the stop level broke. For a continuous comparison, keep the previous `backtest.json` and plugin, point `data[0].catalogPath` at this revision's prepared catalog, change `exitAt` to 1796083200 and set a distinct run ID. The earlier `closeOnly` run lost 101.87 on 72 trades, with 220.16 drawdown and a 32.98 worst loss. Requiring the execution bar's low to exceed the reclaimed floor as well still lost 79.21 on 66 trades in a diagnostic.

I used the already inspected 2021–November 2026 Coinbase BTC history to compare three ideas in a preliminary calculation. A four-week breakout with above-median volume gained about 57 USD, a recovery across a rising four-week anchor lost about 31, and the ordered volume-weighted means gained about 106 with lower drawdown. These exploratory estimates informed selection. The engine runs below use the last rule throughout. I froze the choice before testing older BTC history and ETH. Earlier prices, correlated markets and repeated bars do not provide independent forward evidence.

The design draws on [research on crypto momentum](https://www.nber.org/papers/w24877). A [developer discussion on prior inputs](https://www.quantconnect.com/forum/discussion/13172/donchianchannel-indicator-uses-previous-input-data-for-update/p1) motivated the timing check. [Research on backtest selection](https://www.davidhbailey.com/dhbpapers/backtest-prob.pdf) explains why these comparisons warrant caution. None of those sources establishes performance for this strategy.

### Seven separate restarts

Every row starts flat with 10,000 USD and empty indicators. The new rule needs 84 days of warmup each time. Changing both exposure and execution prevents attributing the difference to any single component. In 2022 all four attempted buys expired unfilled.

| Period | Earlier limit net | Current trades | Current net | Current drawdown |
| --- | ---: | ---: | ---: | ---: |
| 2021 | +12.67 | 3 | +0.16 | 12.25 |
| 2022 | -75.68 | 0 | 0.00 | 0.00 |
| 2023 | -42.20 | 3 | +71.22 | 19.51 |
| 2024 | -29.92 | 3 | +13.41 | 19.11 |
| 2025 | +29.49 | 4 | +0.41 | 26.71 |
| Jan–Jun 2026 | -2.30 | 1 | +2.47 | 5.50 |
| Jul–Nov 2026 | -14.91 | 1 | -1.91 | 4.23 |

Summed across restarts, the original market version lost 413.57 on 144 trades, the earlier limit version lost 122.85 on 71, and this version gained 85.76 on 15. Most came from 2023. The continuous run carries history across year boundaries and should be evaluated separately.

### Sensitivity and transfer runs

| Config | Change from primary run | Trades | Net USD | Drawdown USD |
| --- | --- | ---: | ---: | ---: |
| twice | 0.2% fee on each fill | 23 | +101.95 | 47.83 |
| five | 0.5% fee on each fill | 23 | +88.69 | 49.73 |
| high, low | High first or low first, each | 23 | +106.40 | 47.19 |
| closes | Close-only execution | 20 | +112.84 | 38.47 |
| unweighted | Equal weight to each close | 22 | +70.02 | 41.39 |
| shorter | Scale all lookbacks using 24 bars per week unit | 27 | +115.22 | 40.62 |
| longer | Use 32 instead of 28 | 18 | +28.95 | 33.52 |
| eth | Coinbase ETH-USD, same dates | 25 | +39.77 | 44.83 |
| early | Coinbase BTC-USD, Jan 1–Aug 9, 2018 | 0 | 0.00 | 0.00 |
| late | Coinbase BTC-USD, Aug 11, 2018–Dec 31, 2020 | 7 | +268.58 | 75.42 |

Commission overrides keep the original sizing assumptions. Coinbase lacked the 2018-08-10 06:00 UTC candle. I excluded that day and restarted on August 11. Bitstamp independently covers the full earlier period. No exchange prices are spliced or interpolated.

## Rebuild the tables

Run the [main commands](README.md#try-it) first. From the repository root in Git Bash or another POSIX shell, use the same output directory. Each data command pins full SHA-256 digests in [Program.cs](Program.cs). Each run has its own `result.json`, `orders.csv`, `fills.csv` and `positions.csv`. The two Bitstamp downloads involve 408 requests in total and can take several minutes. Raw pages are cached.

```sh
set -e
project=examples/community/cncpyro-volume-reclaim
for task in history resolution recent; do
  dotnet run --no-build --project "$project" -- "$task"
done
for run in 2021 2022 2023 2024 2025 2026H1 2026JulNov twice five high low closes unweighted shorter longer early late eth hourly quarter hourly-recent quarter-recent; do
  dotnet run --no-build --project src/Bytex.Cli -- --plugins bin/reclaim-v2/plugin backtest --config "bin/reclaim-v2/$run.json" --output bin/review
done
dotnet run --no-build --project "$project" -- compare bin/review
```

`compare` checks all 192 attempted BTC entries across the five main chart runs, entry timestamps, actual stop sizes, partial fills and flatness, then prints the cost and concentration tests.

## Eight offline execution tests

These deterministic inputs exercise the engine with synthetic prices. Once dependencies are restored, they need no internet access.

```sh
set -e
project=examples/community/cncpyro-volume-reclaim
dotnet run --project "$project" -- fixture
dotnet build src/Bytex.Cli
for run in touch miss gap thin through ratchet terminal thin-exit; do
  dotnet run --no-build --project src/Bytex.Cli -- --plugins bin/reclaim-v2/plugin backtest --config "bin/reclaim-v2/$run.json" --output bin/review
done
dotnet run --no-build --project "$project" -- verify-fixture bin/review
```

Each begins with 336 warmup bars. The first ticket has a 110 ceiling and a 97 stop. Tests cover a touch, an expired buy, a gap to 82, a 0.001 BTC partial purchase, a close through the stop at entry, a stop raised to 99, cancellation before terminal liquidation and an exit filled over two bars. See [Checks.cs](Checks.cs) for every assertion.
