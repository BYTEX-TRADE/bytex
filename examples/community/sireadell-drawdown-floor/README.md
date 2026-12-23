# Drawdown floor

Market: `BTC/USDT` spot, long only, cash account (no leverage). Candles: 1 minute for the reproducible runs here,
1 hour for the real-data check. C# strategy, loaded with `--plugins`.

This strategy makes no forecast. It answers a different question: **how much BTC to hold so that the account
never closes more than 10 % below its best equity of the last 30 days, while still taking part when the price
rises.** It holds four times the gap between equity and that floor, and keeps a resting stop at the price where
equity would meet the floor.

That promise can be checked, and it is checked here on every run: in all 600 parameter runs over 30 markets made
from the Engine's own generator, the worst drawdown exceeded the floor the run was set to by at most 0.002
percentage points. In the falling markets, where a 40 % holding lost 26 % on average, the floor rule lost 9.6 %. In
the rising ones it kept 97 % of what that 40 % holding made.

## The idea

Constant proportion portfolio insurance (Black and Jones, 1987; Perold and Sharpe, 1988) holds a risky asset in
proportion to the *cushion*, the equity above a floor:

```
holding = multiplier x (equity - floor)
```

With a multiplier of 4, the cushion can absorb a 25 % fall before the account reaches the floor, and as the price
falls the holding shrinks faster than the price does, so the floor is approached but not crossed. Estep and Kritzman
(1988) ratcheted the floor up with the best equity seen (TIPP), so gains are protected too. This entry uses that
rule with one change: the best equity is the best of a **rolling 30-day window**, not of all time. With an all-time
peak, one bad month leaves the account in cash for good (the known "cash lock" of portfolio insurance); with a
rolling peak, the floor follows the account down slowly once the bad month has passed, and the rule buys back in.

Why it is worth having: crypto falls hard and in long runs (from peak to trough BTC fell about 84 % into December 2018 and 77 % into November 2022). A fixed
holding loses in proportion to the fall; this rule loses at most the gap to its floor, plus fees and any move that
jumps past the stop. What it costs is the other side of the same mechanism: after a fall it holds less, so it
recovers more slowly than a fixed holding, and in a market that swings up and down it buys after rises and sells
after falls. Both costs show in the figures below.

Nothing here was found by searching the data. The multiplier (4) and floor (90 %) are textbook values; the 30-day
window is a calendar month; the 2 % rebalance band is a round number that keeps trading light. They were set before
the first run, the same settings run on every dataset in this folder, and the parameter sweep shows the promise does
not depend on them.

## Rules

| Part | Rule |
| --- | --- |
| Equity | USDT balance plus BTC balance at the candle close, read from the account |
| Best equity | the highest close equity in the last `peakWindowDays` (30) days, kept in a monotonic queue |
| Floor | `floorFraction` (0.90) x best equity |
| Target holding | `multiplier` (4) x (equity - floor), never below 0, never above `maxExposure` (95 %) of equity |
| Entry and exit | at each candle close, if the holding is more than `rebalanceBand` (2 %) of equity away from the target, a market-to-limit order for the gap is sent for the next candle's open; nothing is sent while one is working |
| At or below the floor | the target is 0 and everything held is sold, whatever the band |
| Stop | one resting sell stop for the whole holding at the price where cash + coin x price = floor, moved when its size changes or its price moves more than 0.1 %; with the defaults it sits 25 % under the price. It is taken off before a rebalancing sale, because on a cash account it holds the coin it would sell |
| Size | as above; the first candle buys 40 % of equity (4 x 10 %) |
| Controls | the same code with `rule` = `constantMix` (hold `weight` of equity, same band) or `buyAndHold` (buy `weight` once, never trade) |
| State | the window's candidates for best equity are saved by `OnSave` and restored by `OnLoad` |

Fees and fills are the Engine's defaults for this instrument: 0.1 % per fill (the sample instrument and Binance's base
tier), one order may take at most 10 % of a candle's volume, and an order at the open fills at the open. A market
order sent at a close would be filled halfway to that candle's high or low, which is why the strategy uses orders at
the open.

## Files

| File | What it is |
| --- | --- |
| `strategy/` | the strategy (`DrawdownFloorStrategy.cs`), its settings, the rule's arithmetic (`FloorRule.cs`) and the plugin class |
| `backtest.json`, `result.json` | the submitted run and the Engine's result for it |
| `tool/` | `catalog` writes the 30 regime markets, `check` replays a result independently, `summary` condenses a batch table, `binance` builds the real-data catalog |
| `tests/` | 27 tests: the rule's arithmetic by hand, end-to-end runs through `BacktestEngine` on written candles (including a 40 % crash inside one candle), the regime markets against the Engine's generator, the Binance file parser |
| `evidence/controls.json` and `_USDT.csv` | the submitted run beside the three controls on the same data |
| `evidence/regimes.json` and `_USDT.csv` | 30 markets x 4 rules = 120 runs |
| `evidence/sweep.json` and `_USDT.csv` | 30 markets x 5 multipliers x 4 floors = 600 runs |
| `evidence/window.json` and `_USDT.csv` | 20 markets x 3 window lengths = 60 runs |
| `evidence/real/` | the real-data configurations, frozen before any real candle was read (see below) |
| `evidence/real/binance-full_USDT.csv`, `binance-years_USDT.csv` | the real-data results, as the Engine wrote them |
| `evidence/real/data.sha256` | the 107 Binance files used and their SHA-256 |
| `evidence/real/check-000.txt`, `check-004.txt` | the independent replay of the submitted rule and of the 5 % band run |

The `_USDT.csv` files are the tables the Engine writes for a batch, committed as written.

## Reproduce

Engine 1.0.1, `main` at `0cc833d`. .NET 10 SDK. From the repository root (the same lines work in PowerShell):

```sh
# build the strategy into a plugin folder
dotnet build examples/community/sireadell-drawdown-floor/strategy -c Release -o ./data/drawdown-floor/plugins/drawdown-floor

# the standard synthetic catalog: SIM/BTCUSDT, 5,000 one-minute candles, seed 7, start price 50,000
dotnet run --project examples/Bytex.Examples -c Release -- write-sample-catalog ./catalog 5000

# the submitted run, then an independent replay of it
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/drawdown-floor/plugins backtest --config examples/community/sireadell-drawdown-floor/backtest.json --output ./reports
dotnet run --project examples/community/sireadell-drawdown-floor/tool -c Release -- check --result reports/sireadell-drawdown-floor/result.json --catalog ./catalog --candle-series bx-candle:v2/SIM/BTCUSDT/minute/1/last/provider

# the controls on the same catalog
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/drawdown-floor/plugins backtest --config examples/community/sireadell-drawdown-floor/evidence/controls.json --output ./reports/controls
```

`check` prints:

```text
bars 5000, fills 3, start equity 100000.00, replayed end equity 105644.93 USDT, average exposure 39.3 %
PASS equity curve: 5000 points compared, largest gap 0 USDT
PASS fills inside their candle: 3 of 3
PASS floor: lowest close equity / best of the previous 30 days = 0.9901 at 2025-01-01 11:36 (floor 0.90, tolerance 0.01)
```

It rebuilds cash and coin from the fills alone, values them at each close from the catalog, and compares that with the
Engine's equity curve at every candle; it checks every fill price against its candle's high and low; and it measures
the floor without the strategy's code.

The robustness runs (about three minutes on four cores):

```sh
dotnet run --project examples/community/sireadell-drawdown-floor/tool -c Release -- catalog ./data/drawdown-floor/catalog-regimes --bars 20000 --seeds 1-10
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/drawdown-floor/plugins backtest --config examples/community/sireadell-drawdown-floor/evidence/regimes.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/drawdown-floor/plugins backtest --config examples/community/sireadell-drawdown-floor/evidence/sweep.json
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./data/drawdown-floor/plugins backtest --config examples/community/sireadell-drawdown-floor/evidence/window.json
dotnet run --project examples/community/sireadell-drawdown-floor/tool -c Release -- summary --batch ./data/drawdown-floor/reports/regimes/regimes_USDT.csv
```

Start `catalog` from an empty folder. It ends with `candle fingerprint (SHA-256 of every candle in the order
written): 7006eb38539f7949f4d013a91007efcf3d0053050ff9abf9a48b2b4b95e15cc8`. Each batch writes its table to
`./data/drawdown-floor/reports/<name>/<name>_USDT.csv`; two complete runs of all three gave byte-identical tables,
and they are the files in `evidence/`. `summary` turns a table into the lines quoted below.

Tests:

```sh
dotnet test examples/community/sireadell-drawdown-floor/tests -c Release
```

## Result on the sample catalog (USDT)

Seed 7, 5,000 candles from 2025-01-01T00:01Z to 2025-01-04T11:20Z. Venue `SIM`, cash account, 100,000 USDT to start
and no BTC, 0.1 % fee per fill.

| Figure in `result.json` | Value |
| --- | --- |
| `totalOrders` | 6: 3 rebalances, all filled, and 3 floor stops, each cancelled when it was replaced |
| `fills` | 3: buy 0.800154 BTC at 49,990.32, sell 0.040588 at 49,524.48, sell 0.037947 at 57,144.76 |
| `currencies[USDT].totalPnl` | +5,644.93 (+5.64 %) |
| `currencies[USDT].totalCommissions` | 44.18 |
| `currencies[USDT].maxDrawdown` | 991.44 (0.99 %) |
| End of the run | 64,134.44 USDT and 0.721619 BTC, worth 105,644.93 USDT at the last close (the last point of `equityCurves.USDT`) |

`trades.closedPositions` is 0: the rule holds one position through the whole run and resizes it, so there are no
round trips to count. The same is why the `Trades` column of the batch tables is 0 in most rows; it
counts a round trip only where the whole holding was sold, which happens in some falling markets.

The same catalog with the controls (`evidence/controls_USDT.csv`):

| Rule | Return | Max drawdown | Fills |
| --- | ---: | ---: | ---: |
| **Floor (submitted)** | **+5.64 %** | **0.99 %** | 3 |
| Constant 40 % | +5.86 % | 1.01 % | 2 |
| Buy 40 % and hold | +5.99 % | 1.01 % | 1 |
| Buy 95 % and hold | +14.23 % | 2.38 % | 2 |

Read it plainly: this catalog rises about 15 % in three and a half days, because the generator drifts up
(`(U - 0.48) x 0.002` per minute), and the floor never comes near. Here the rule is a 40 % holding with the price of
insurance taken off: 0.35 points less than holding 40 % and never trading. One sample catalog cannot show what the
rule is for. The 30 markets below can.

## Robustness: 30 markets from the Engine's own generator

`tool catalog` calls `TestData.RandomWalkBars`, the function behind `write-sample-catalog`, with seeds 1 to 10 for
20,000 one-minute candles each (about 14 days), and writes each in three regimes:

- **UP**: as generated. Seed 7's first 5,000 candles are exactly the sample catalog above (a test checks it).
- **FLAT**: candle *t* scaled by `1.00004^-t`, which divides out the generator's mean drift of +0.004 % per candle.
  All four prices of a candle get the same factor, so each candle stays valid; candles meet with a 0.4 basis point step.
- **DOWN**: the UP candles in reverse order with open and close swapped, rescaled to start at 50,000: the same path
  walked backwards, so it falls by as much as UP rose.

Nothing is drawn at random beyond the generator itself. Each regime and seed is its own instrument (`UP07`, `FLAT03`,
`DOWN10`, ...), so one batch command runs them all. Mean return over the 10 seeds, the lowest and highest, and the
worst maximum drawdown (`evidence/regimes_USDT.csv`):

| Rule | UP: return, range | worst DD | FLAT: return, range | worst DD | DOWN: return, range | worst DD |
| --- | --- | ---: | --- | ---: | --- | ---: |
| **Floor (submitted)** | **+36.4 %** (+27.0 to +48.1) | **1.55 %** | **-0.3 %** (-5.5 to +7.2) | **6.03 %** | **-9.6 %** (-10.0 to -8.8) | **10.00 %** |
| Constant 40 % | +37.7 % (+27.7 to +49.5) | 1.63 % | -0.7 % (-7.7 to +7.7) | 8.26 % | -26.1 % (-31.9 to -20.9) | 32.08 % |
| Buy 40 % and hold | +47.7 % (+32.7 to +66.8) | 2.04 % | -0.6 % (-7.4 to +8.0) | 7.98 % | -21.5 % (-25.1 to -17.6) | 25.27 % |
| Buy 95 % and hold | +113.1 % (+77.7 to +158.6) | 3.85 % | -1.4 % (-17.4 to +19.0) | 18.78 % | -51.0 % (-59.4 to -42.8) | 59.77 % |

- **Falling markets**: the floor rule lost between 8.8 % and 10.0 % on every seed; the other rules lost 17.6 % to 59.4 %.
- **Rising markets**: it kept 97 % of the constant 40 % holding's gain and 76 % of buy-40 %-and-hold's. Holding and
  never selling wins a rising market, as it should.
- **Flat markets**: a little better than the 40 % rules on average and in the worst case, with a smaller drawdown.

The UP column is mostly the generator's drift and says little about any strategy; the point of the table is the
difference between columns, which is the rule's shape: most of the upside of a 40 % holding, a bounded downside.

## The floor across 600 settings

The promise should not depend on the defaults. `evidence/sweep.json` runs every market with multipliers 2, 3, 4, 6
and 8 and floors at 80, 85, 90 and 95 % of the best equity, 150 runs per floor:

| Floor | Promised largest drawdown | Worst drawdown in 150 runs |
| --- | ---: | ---: |
| 80 % | 20 % | 20.0015 % |
| 85 % | 15 % | 15.0017 % |
| 90 % | 10 % | 10.0017 % |
| 95 % | 5 % | 5.0017 % |

The excess is never more than 0.002 points; it comes from fees and from the price moving inside a candle before the
rule acts. The
multiplier decides how much of a rise is kept (UP, floor 90 %: +17.6 % with 2, +36.4 % with 4, +82.9 % with 8) and how
fast the cushion is used up in a fall; the floor decides the worst case. The full table is in `evidence/sweep_USDT.csv`
and `summary` prints it by setting and regime.

## What the 30-day window costs

The window decides what "best equity" means. `evidence/window.json` (FLAT and DOWN markets):

| Window | DOWN: return | worst DD from the all-time best | FLAT: return | worst DD |
| --- | --- | ---: | --- | ---: |
| All time (0) | -9.6 % | 10.00 % | -0.3 % | 6.03 % |
| 30 days (submitted) | -9.6 % | 10.00 % | -0.3 % | 6.03 % |
| 1 day | -22.5 % | 27.08 % | -0.6 % | 7.69 % |

These markets last 14 days, so a 30-day window never forgets anything and runs exactly like the all-time rule. A
1-day window shows what forgetting does: the floor holds against the best of the last day (`check --window-days 1`
passes on these runs), but over two weeks of falling the losses add up to 22 %. Over years of hourly data the 30-day
window does the same thing more slowly: the promise is 10 % from the best of the last month, not 10 % for ever. The
real-data check below measures both.

## Real data: a check frozen before the data was read

The synthetic markets show that the mechanism works and what it costs; they cannot show what it does on BTC's real
path, with its gaps, clustered volatility and multi-month falls. So this entry fixes, before any real candle was
read, what will be run and what would count as a pass:

- **Data**: Binance spot BTCUSDT 1-hour klines, January 2018 to November 2026 (107 monthly files, about 78,000
  candles) from Binance's public archive `data.binance.vision`, each file checked against the SHA-256 Binance
  publishes beside it. `tool binance` downloads, checks and imports them; it writes `data.sha256` and prints a
  fingerprint of the candles, so anyone can confirm they ran the same input.
- **Runs**: `evidence/real/binance-full.json` (the whole period: the floor rule, the three controls, and the floor
  rule with a 5 % band as a cost check) and `evidence/real/binance-years.json` (each calendar year on its own, all
  four rules). Same settings as everywhere else in this folder, 100,000 USDT, 0.1 % per fill.
- **Pass criteria**, written now:
  1. The promise: `check` on the full-period floor run passes with `--floor 0.90 --window-days 30 --tolerance 0.02`
     (no hourly close more than 12 % below the best close of the previous 30 days).
  2. The point of the rule: its maximum drawdown over the whole period is less than half that of the constant 40 %
     holding.
  3. Reported whatever they are: return, drawdown and fees per year beside the controls, and the year-by-year table.
- **Frozen files**: `evidence/real/FROZEN.sha256` holds the SHA-256 of the strategy source, the importer and both
  configurations as committed here. A rerun checks them first (`sha256sum -c`).

**Status: run on 23 December 2026, after this pull request was opened with the rules above. Criterion 1 passed,
criterion 2 failed.** Windows 11 Pro 10.0.26200, .NET SDK 10.0.405, no file in `FROZEN.sha256` changed. The importer
printed:

```text
107 monthly files verified against Binance's SHA-256; 78024 hourly candles from 2018-01-01 01:00 to 2026-12-01 00:00 (stamped at the end of each hour); 28 gaps between consecutive candles
candle fingerprint (SHA-256 of time,open,high,low,close,volume lines): 6a09d9a1ef3bc52dec09229fc5e9148c18882ae2a74ee2993aa8d1b9bf85c233
```

The whole period, 100,000 USDT to start (`evidence/real/binance-full_USDT.csv`; fees and fills from each run's
`result.json`):

| Rule | Return | Max drawdown | Fees (USDT) | Fills |
| --- | ---: | ---: | ---: | ---: |
| **Floor (submitted)** | **+195.4 %** | **29.78 %** | 13,662.31 | 2,564 |
| Floor with a 5 % band | +195.3 % | 29.29 % | 6,597.18 | 572 |
| Constant 40 % | +187.2 % | 44.38 % | 1,722.92 | 448 |
| Buy 40 % and hold | +136.2 % | 59.59 % | 40.00 | 1 |
| Buy 95 % and hold | +323.5 % | 78.22 % | 95.00 | 1 |

1. **The promise: PASSED.** The lowest hourly close was 0.8999 of the best close of the previous 30 days, on
   2020-03-12 at 11:00 (the criterion allowed 0.88). `check` also replayed all 78,024 equity points with a largest gap
   of 0 USDT (`evidence/real/check-000.txt`).
2. **The point of the rule: FAILED.** The maximum drawdown was 29.78 %, against 44.38 % for the constant 40 % holding.
   That is 67 % of it, and the criterion asked for less than half (22.19 %). The floor limits the loss from the best of
   the last 30 days; in a fall that lasts for months, that best moves down and the losses add up, as the 1-day window
   above showed on made-up data. The criterion was set too high for a rule with a rolling window.
3. **Year by year**, each year started afresh with 100,000 USDT, return / maximum drawdown
   (`evidence/real/binance-years_USDT.csv`):

| Year | Floor (submitted) | Constant 40 % | Buy 40 % and hold | Buy 95 % and hold |
| --- | ---: | ---: | ---: | ---: |
| 2018 | -6.8 % / 19.1 % | -34.8 % / 44.4 % | -29.1 % / 37.2 % | -69.1 % / 78.2 % |
| 2019 | +37.4 % / 15.7 % | +38.0 % / 23.8 % | +37.7 % / 38.0 % | +89.5 % / 52.4 % |
| 2020 | +66.3 % / 11.2 % | +86.6 % / 29.7 % | +120.8 % / 29.8 % | +286.8 % / 58.4 % |
| 2021 | +10.6 % / 19.7 % | +33.3 % / 24.9 % | +23.9 % / 32.7 % | +56.7 % / 53.5 % |
| 2022 | -23.7 % / 24.9 % | -30.4 % / 34.0 % | -25.7 % / 27.6 % | -61.1 % / 64.2 % |
| 2023 | +36.4 % / 7.6 % | +48.6 % / 9.2 % | +62.2 % / 11.7 % | +147.7 % / 21.0 % |
| 2024 | +29.7 % / 11.9 % | +42.8 % / 13.2 % | +48.5 % / 17.4 % | +115.1 % / 31.4 % |
| 2025 | -2.9 % / 12.3 % | -0.0 % / 15.4 % | -2.6 % / 16.5 % | -6.1 % / 33.5 % |
| 2026 | -3.7 % / 11.1 % | -12.3 % / 18.2 % | -12.8 % / 18.3 % | -30.5 % / 41.0 % |

The floor rule had a smaller maximum drawdown than both 40 % holdings in all nine years. It returned more than the
constant 40 % holding in 2018, 2022 and 2026, the three years in which every rule lost at least 3 %, and less in the
other six. Its fees were eight times those of the constant holding; the 5 % band halved them for the same return.
Nothing was changed or rerun after these figures were seen.

The importer and both configurations were run once end to end on a made-up archive of random hourly candles in
Binance's file format, to test the code path; no figure from it is reported, and nothing in the strategy was changed
after it. The 5 % band variant was added after that test showed how many hourly rebalances a 2 % band makes.

## Limitations

- **Synthetic data**: the generator is a random walk with a strong upward drift and independent wicks. It has no
  volatility clustering, no gaps and no crashes, the very things the rule is for. The DOWN and FLAT markets are
  transformations of it, not new behaviour.
- **Gaps**: the floor holds only to the extent the stop can be filled near its price. A candle that opens below the
  stop fills at the open; the crash test shows a 40 % fall inside one candle, met at the stop, but a price that jumps
  past it is not stopped there. On spot, fills are also capped at 10 % of a candle's volume.
- **It costs upside**: after every fall it holds less, and in a choppy market it buys after rises and sells after falls.
- **The window resets the promise**: 10 % from the best of the last 30 days is not 10 % from the all-time high (see the
  1-day row above).
- **Fees**: 0.1 % per fill at the base tier; on hourly real data a 2 % band trades often enough to matter, which the
  5 % band run measures.
- **One instrument, spot, long only.**

## Notes from building it

- A first version of the buy-and-hold control marked itself bought as soon as it sent its opening order. The venue
  filled only part of it (the 10 % volume cap) and the rest expired at the open, so the "95 %" control held 15 %. The
  control now tops up until it is inside the band and only then stops trading; the results above are from that version.
- On a cash account a resting sell stop holds the coin it would sell, so a rebalancing sale of that coin would be
  refused. The strategy takes the stop off first and puts a new one on at the next close.
- The Engine fills a plain market order sent at a candle close halfway to that candle's high or low. Orders at the next
  open avoid that cost and are what a strategy deciding on closed candles can actually do.

## References

- F. Black and R. Jones (1987), "Simplifying portfolio insurance", *Journal of Portfolio Management* 14(1).
- A. Perold and W. Sharpe (1988), "Dynamic strategies for asset allocation", *Financial Analysts Journal* 44(1).
- T. Estep and M. Kritzman (1988), "TIPP: Insurance without complexity", *Journal of Portfolio Management* 14(4).
