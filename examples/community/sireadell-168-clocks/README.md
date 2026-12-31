# 168 clocks

Market: `BTC/USDT` spot on Binance, long only, cash account (no leverage). `ETH/USDT` is the second market. Candles:
1 hour. C# strategy, loaded with `--plugins`.

Take a plain weekly trend rule: hold the coin when this week's close is above the average of the last ten weekly
closes. It hides a choice nobody mentions: **which hour ends the week?** Monday 00:00 UTC is a habit, and there are
167 other hours that are just as good. This strategy runs the rule at all 168 of them side by side. Each hour of the
week is a clock with one vote, and the holding is the share of clocks that say yes.

It does not claim to know a better hour. It removes the hour as a source of luck, and the entry measures how much luck
there was to remove.

**Result: all five pass marks are met on BTC/USDT, and on ETH/USDT.** The rules, code, settings and marks were published
before the first market run, on 24 December 2026, in
[commit 7860b66](https://github.com/Sireadell/bytex/tree/7860b665238cf7a347fb478a7b392eae44239194/examples/community/sireadell-168-clocks).
Since then only this page and the output files have changed.

## The idea

Two people run the same weekly rule on the same coin. One checks on Sunday night, the other on Wednesday at noon. After
some years their accounts differ, and neither did anything wrong. Hoffstein, Sibears and Faber (2018) named this
*rebalance timing luck* for portfolios that are rebalanced once a year. A single published backtest of a weekly rule is
one draw from that spread, and a reader cannot tell if it was a lucky one.

There are two uses for 168 clocks:

1. **As a strategy.** Votes come in one hour at a time, so the holding moves in small steps and no single close decides
   everything. The cost is that it is slower to be fully in and fully out.
2. **As a measurement.** The same code runs each clock alone. The spread of those 168 results is the part of a weekly
   backtest that is only the choice of hour.

## Rules

One decision at each hourly close. Time comes from the candle's stamp, never from the machine's clock. Candles are
stamped at the end of their hour, so the candle covering Sunday 23:00 to 24:00 belongs to clock 0, Monday 00:00 UTC.

| Part | Rule |
| --- | --- |
| Clock | hour of the UTC week, 0 (Monday 00:00) to 167 (Sunday 23:00). Only the clock of this hour decides now; the other 167 keep their last vote |
| Vote | yes when the close is above the average of that clock's own last `weeks` (10) closes, each a week apart. The present close is not part of the average. With fewer than ten earlier weeks the vote is no |
| Missing candle | the clock keeps its vote for one more week. After two missed in a row its vote is no. No candle is made up |
| Target holding | share of yes votes x `maxExposure` (95 %) x equity, where equity is USDT plus coin at the close |
| Entry and exit | when the holding is `band` (2 %) of equity or more away from its target, one market-to-limit order for the gap goes to the next candle's open. When the target is 0, everything is sold whatever the band |
| Stop | one resting sell stop for the whole holding, `stopFraction` (20 %) below the best hourly close of the last 168 hours, counted from when the holding began. It is moved when its size changes or its price moves more than 0.1 % |
| After a stop | all 168 votes become no. Each clock may say yes again only at its own next hour, so the target grows by at most 1/168 of the maximum an hour |
| Restart | every clock's closes, votes and times, and the stop's window, are saved by `OnSave` and restored by `OnLoad` |

With the defaults a step is four clocks: 4/168 of 95 % is 2.26 % of equity, and three would be 1.70 %, inside the band.

### Risk limits

- No borrowing: at most 95 % of equity is in the coin when an order is sized.
- The stop limits a fall inside an hour. It is cut to the remaining coin before a sale and never lifted while coin stays.
- Coming back after a stop takes at least a full week to reach the maximum.
- Coin bought at an open has no stop of its own until that candle closes. A fall in that same hour is met at its close.

### Settings

None was found by searching data. Ten weeks, 95 %, 2 %, 20 % and 168 hours are round numbers fixed in the design before
any data was read. No sweep over them was made, and none should be used to pick others.

### Controls, in the same code

| `mode` | What it does |
| --- | --- |
| `ensemble` | the submitted rule, all 168 clocks |
| `single` | clock number `clock` (0 to 167) runs the whole account, same band and stop |
| `team` | the clocks whose number leaves remainder `clock` when divided by `teams`. `teams` = 2 gives the 84 even and the 84 odd clocks |
| `hold` | always 95 %, same band, no votes and no stop |

`hold` is invested from the second candle; the clocks need ten weeks of closes first.

## Pass marks, written before any run

Judged on BTC/USDT over the whole period, 0.1 % per fill in every run:

1. **There is luck to remove.** Rank the 168 single clocks by final equity. The gap between the 95th and the 5th
   percentile is at least 20 % of the median.
2. **The team removes it.** The gap in final equity between the even and the odd half team is less than a quarter of the
   gap in mark 1.
3. **It does not cost much return.** The ensemble's yearly return is no more than 1.0 percentage point below the median
   single clock.
4. **It does not fall further.** The ensemble's maximum drawdown is at or below the median of the 168.
5. **It is not eaten by fees.** The ensemble's total fees are no more than 1.5 times the median single clock.

ETH/USDT is reported in the same table, whatever it shows. Beating `hold` is reported and is not a mark.

Percentiles are read in a straight line between neighbours: position (n - 1) x p in the sorted list, counted from zero.
The yearly return is compound, over years of 365.25 days between the first and the last candle. Each figure of the
median clock is the median of that figure alone, so it need not come from one clock.

How hard these are:

- Mark 3 is easy, almost by construction: a mix of 168 clocks should land near the middle of them.
- Marks 1, 4 and 5 are where the idea can really fail. If the single clocks all end close together, the hour never
  mattered. If the ensemble falls further, being slow to leave cost more than it saved.
- Mark 2 is one pair, and the even and odd clocks are only an hour apart. Two clocks picked at random could pass it by
  chance. So the tool also prints the spread of 24 teams of 7 clocks and of 7 teams of 24. If averaging works, it shrinks
  from row to row. This table is not a mark.

## Results

BTC/USDT, whole period, 100,000 USDT to start. All cells are printed by `tool marks`.

| Run | Final USDT | Yearly % | Max drawdown % | Fees USDT | Fills |
| --- | ---: | ---: | ---: | ---: | ---: |
| **Ensemble (submitted)** | 877,084 | 27.58 | 49.57 | 32,328 | 2,843 |
| Hold | 450,024 | 18.38 | 79.33 | 167 | 21 |
| Even half team | 890,391 | 27.80 | 49.69 | 33,536 | 2,814 |
| Odd half team | 865,842 | 27.40 | 50.08 | 32,155 | 2,789 |
| Singles, 5th percentile | 556,635 | 21.24 | 49.37 | 25,595 | 83 |
| Singles, median | 849,784 | 27.13 | 58.13 | 32,481 | 87 |
| Singles, 95th percentile | 1,496,543 | 35.46 | 62.28 | 46,560 | 91 |

| Mark | Measured | Limit | Passed |
| --- | ---: | ---: | --- |
| 1. Spread of the single clocks, USDT | 939,907.84 | at least 169,956.70 | yes |
| 2. Even against odd half, USDT | 24,549.59 | under 234,976.96 | yes |
| 3. Yearly return, % | 27.58 | at least 26.13 | yes |
| 4. Maximum drawdown, % | 49.57 | at most 58.13 | yes |
| 5. Fees, USDT | 32,327.80 | at most 48,721.87 | yes |

| Clocks in a team | Teams | Gap between the 95th and 5th percentile, USDT |
| ---: | ---: | ---: |
| 1 | 168 | 939,908 |
| 7 | 24 | 144,611 |
| 24 | 7 | 67,903 |

Worst clock 108: 497,827 USDT. Best clock 57: 1,939,487 USDT. 87 of 168 clocks ended below the ensemble.

**What it shows.** The hour mattered a great deal: over nearly nine years the best single clock ended with almost four
times the money of the worst, with the same rule on the same coin. Averaging removed most of that. Two teams of 84 clocks
that share no clock ended within 3 % of each other. The ensemble also fell less than the median single clock.

**What it does not show.** The gain over `hold` is the weekly trend rule's, on two coins that rose strongly. A fall of
half the account is still large. And about half of the single clocks (81 of 168) ended with more money than the ensemble,
as an average must allow.

ETH/USDT, the same settings:

| Run | Final USDT | Yearly % | Max drawdown % | Fees USDT | Fills |
| --- | ---: | ---: | ---: | ---: | ---: |
| **Ensemble (submitted)** | 717,806 | 24.75 | 52.75 | 37,646 | 2,738 |
| Hold | 263,791 | 11.50 | 93.13 | 241 | 39 |
| Even half team | 703,720 | 24.47 | 52.95 | 37,087 | 2,661 |
| Odd half team | 690,549 | 24.21 | 52.85 | 36,412 | 2,647 |
| Singles, 5th percentile | 396,845 | 16.72 | 54.06 | 24,292 | 101 |
| Singles, median | 669,710 | 23.78 | 60.93 | 36,251 | 107 |
| Singles, 95th percentile | 1,045,641 | 30.12 | 69.16 | 50,844 | 113 |

| Mark | Measured | Limit | Passed |
| --- | ---: | ---: | --- |
| 1. Spread of the single clocks, USDT | 648,796.14 | at least 133,941.97 | yes |
| 2. Even against odd half, USDT | 13,171.77 | under 162,199.03 | yes |
| 3. Yearly return, % | 24.75 | at least 22.78 | yes |
| 4. Maximum drawdown, % | 52.75 | at most 60.93 | yes |
| 5. Fees, USDT | 37,646.28 | at most 54,376.80 | yes |

| Clocks in a team | Teams | Gap between the 95th and 5th percentile, USDT |
| ---: | ---: | ---: |
| 1 | 168 | 648,796 |
| 7 | 24 | 161,472 |
| 24 | 7 | 40,492 |

Worst clock 74: 321,706 USDT. Best clock 113: 1,407,938 USDT. 100 of 168 clocks ended below the ensemble.

All five marks are met on ETH as well, though it was not part of the judgement.

Independent replay of the submitted run (`tool check`):

```text
bars 78024, fills 2843, start equity 100000.00, replayed end equity 877083.59 USDT, average exposure 47.1 %
PASS equity curve: 78024 points compared, largest gap 0 USDT
PASS fills inside their candle: 2843 of 2843
PASS no borrowing: lowest cash 3321.26 USDT, lowest coin 0 BTC
```

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root (the same lines work in PowerShell):

```sh
# build the strategy into a plugin folder, and run the tests
dotnet build examples/community/sireadell-168-clocks/strategy -c Release -o ./data/168-clocks/plugins/168-clocks
dotnet test examples/community/sireadell-168-clocks/tests -c Release

# the data: Binance's public archive, each file checked against the SHA-256 published beside it. No account needed
dotnet run --project examples/community/sireadell-168-clocks/tool -c Release -- binance --symbol BTCUSDT --out ./data/168-clocks/binance --catalog ./data/168-clocks/catalog

# the submitted run, then an independent replay of it
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/168-clocks/plugins backtest --config examples/community/sireadell-168-clocks/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-168-clocks/tool -c Release -- check --result reports/sireadell-168-clocks/result.json --catalog ./data/168-clocks/catalog --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider
```

The data is January 2018 to November 2026. For BTCUSDT the importer should print 107 files, 78,024 candles, 28 gaps and
the candle fingerprint `6a09d9a1ef3bc52dec09229fc5e9148c18882ae2a74ee2993aa8d1b9bf85c233`. For ETHUSDT:
`7e2075658384fe87c67a20d002259309ecc00da24b4ea7925a0efed84ef29379`, with the same 107 files, 78,024 candles and 28
gaps.

The controls and the marks, 203 runs in five batches:

```sh
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/168-clocks/plugins backtest --config examples/community/sireadell-168-clocks/evidence/btc-teams.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/168-clocks/plugins backtest --config examples/community/sireadell-168-clocks/evidence/btc-singles-1.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/168-clocks/plugins backtest --config examples/community/sireadell-168-clocks/evidence/btc-singles-2.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/168-clocks/plugins backtest --config examples/community/sireadell-168-clocks/evidence/btc-singles-3.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/168-clocks/plugins backtest --config examples/community/sireadell-168-clocks/evidence/btc-singles-4.json
dotnet run --project examples/community/sireadell-168-clocks/tool -c Release -- marks --reports ./data/168-clocks/reports/btc --table ./data/168-clocks/btc-runs.csv
```

For ETH, import with `--symbol ETHUSDT` and the same two folders, then use the `eth-` files and `--reports
./data/168-clocks/reports/eth`. `marks` ends with exit code 0 when all five marks pass and 1 when one fails.

Each run writes an equity point per candle, so one `result.json` is about 8 MB: allow several gigabytes of disk for one
market. A batch keeps its results in memory until it ends, which is why the singles are in four files. Lower
`maxParallel` (2) on a small machine.

## Files

| File | What it is |
| --- | --- |
| `strategy/` | the strategy (`ClocksStrategy.cs`), its settings, the arithmetic with no engine in it (`ClockRule.cs`) and the plugin class |
| `backtest.json` | the submitted run |
| `result.json` | the Engine's result of the submitted run (written without indentation, to save space) |
| `evidence/results/` | the output of `marks` and `check`, and one line for each of the 203 runs on each coin |
| `evidence/` | the batch configurations: `teams` holds the ensemble, `hold` and the 33 teams, `singles-1` to `-4` the 168 clocks |
| `tool/` | `binance` builds the catalog, `check` replays a result independently, `marks` judges the pass marks |
| `tests/` | the rule by hand, end-to-end runs through `BacktestEngine`, the archive reader and the marks |
| `CHANGES.md` | where the code differs from the first design, and why |

The end-to-end tests include a price that falls through the stop, the slow way back after it, the stop that stays under
the rest after a part sale, a restart in the middle of a run, and later candles that must not change earlier fills.

Fees and fills are the Engine's: 0.1 % per fill, an order at the open fills at the open, and one order may take at most
10 % of a candle's volume, with the rest topped up at the next hour.

## Limitations

- **One of nine.** Nine rules were frozen together in that commit and all nine were then run. Three met their marks
  (`168-clocks`, `shuffle-test`, `rent-clock`) and six did not. With nine tries, one pass by luck is more likely than with one.
- **Not an unseen history.** BTCUSDT hourly candles of these years were used before in our entry #3844. This rule was never run on
  them before the marks were published.
- **It is still a trend rule.** Averaging hours does not make a weekly trend profitable. In a market that swings around
  its ten-week average, all 168 clocks lose together.
- **Slow by design.** After a sharp turn it takes up to a week for every clock to be heard. The stop is the only fast exit.
- **The clocks overlap.** Two neighbours see nearly the same ten weeks, so 168 votes are far fewer than 168 opinions.
- **One path.** The spread across clocks is measured on one history of each coin. It says how much the hour mattered
  there, not how much it will matter.
- **Gaps.** A candle that opens below the stop fills at its open. A stop may also fill only in part in a thin hour, and
  the rest is sold at the next opens.
- **Live use.** If the venue has not yet confirmed the smaller stop when a sale is sent, the sale can be refused for lack
  of free coin. It is tried again at the next close.

## Reference

- C. Hoffstein, J. Sibears and N. Faber (2018), "Rebalance Timing Luck: The Difference Between Hired and Fired".
