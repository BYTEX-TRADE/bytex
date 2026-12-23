# Dollar-clock breakout: one rule, two clocks

A plain channel breakout on BTCUSDT spot, run on **value ("dollar") bars**, which close every 83 million USDT traded, and on
**hourly bars** as a control. Both kinds of bar are built from the same prints, so the clock is the only thing that differs
between the two strategy documents.

**Result: it loses money on both clocks, and the test cannot tell the clocks apart.** On the holdout the value clock returned
-2.03% and the hourly clock -4.93%. The 95% interval of the daily difference runs from -29.95 to +60.17 USDT and contains 0. What
did hold up is statistical: value-bar returns are much closer to a normal distribution. The input is 3-minute klines turned into
prints, not real tick data. Use this as a worked, checkable experiment with the Engine's value bars, not as a strategy to trade.

| Selected cells, after fees | Tuning 2024-06 to 2026-05 | **Holdout 2026-06 to 2026-11** | Holdout trades | Holdout profit factor |
| --- | ---: | ---: | ---: | ---: |
| **Value bars**, N=20 K=20 (submitted) | -15.37% | **-2.03%** | 35 | 0.88 |
| Hourly bars, N=40 K=20 (control) | -13.17% | -4.93% | 44 | 0.75 |
| BTC bought and held, no fees | +9.01% | -19.18% | | |

## Idea

An hourly chart gives a dead Sunday hour and a crash hour one bar each. A value bar closes after a fixed amount of money has
changed hands, so quiet periods give few bars and busy periods give many: in the tuning period, from 3 to 120 a day. A breakout
rule counts bars, so on this clock "the highest of the last 20 bars" means "of the last 1.66 billion USDT traded".

The bars come from chapter 2 of M. López de Prado, *Advances in Financial Machine Learning* (2018); I read the summary in the
[mlfinpy documentation](https://mlfinpy.readthedocs.io/en/latest/FinancialDataStructure.html), not the chapter. The claim there is
about return distributions, not about profit, so the two are tested separately below. A 2026 paper compares tick-built and minute-built
versions of such bars on Binance BTCUSDT perpetual futures ([arXiv:2608.26158](https://arxiv.org/abs/2608.26158)).

**What is new compared with the shipped `breakout-retest` example.** That example also buys a close above a range. It runs on
minute bars with an RSI filter, an ATR-buffered stop, a 2R target and a breakeven trail. This entry removes all four, exits on the
opposite channel, puts the stop at the exact price used for sizing, and asks a different question: what does the bar clock change?
The part that is new is the `value` series, the matched control and the test.

## Rules

| | |
| --- | --- |
| Market | Binance BTCUSDT spot, long only, one position at a time, no leverage |
| Bars | `strategy.json`: 83,000,000 USDT per bar. `strategy-hourly-control.json`: 1 hour |
| Entry | Market buy when a bar closes above the highest high of the previous N bars |
| Stop | Lowest low of the previous K bars at the signal, offset 0. It rests as a stop-market order from the same instant as the entry fill and does not move. |
| Exit | Market sell when a bar closes below the lowest low of the previous K bars |
| Size | (1% of the free USDT balance) / (signal close - stop), but never more than 50% of the free balance / signal close |
| Not used | No profit target, trailing stop, time stop or filter |

- "Previous" excludes the bar being judged. The first signal needs N+1 bars, and each period starts cold.
- The Engine's order node acts when the breakout condition *turns* true. A second breakout bar in a row would be ignored while flat;
  that happened 0 times in all runs.
- 1% is the planned loss at the stop price, before fees and gaps. The worst holdout trade cost 1.13% of the balance before it (value) and 1.37% (hourly).
- The 50% cap set the size of 3 of 35 value entries and 20 of 44 hourly entries, because hourly stops are often closer: it binds when the stop is less than 2% away.
- `exitRange:low` is wired to both `buy:stop` and `protect:stopLevel`, so sizing and the protective order use one number.

`diff strategy.json strategy-hourly-control.json` shows four lines: `id`, `name`, `"step": 83000000` against `1`, and
`"aggregation": "value"` against `"hour"`.

## Reproduce

Engine commit `0cc833d`, .NET 10 SDK, Python 3 (standard library only). From the repository root, starting without a
`data/dollar-clock` directory (`data/` is git-ignored):

```sh
P=examples/community/arasakaxx-dollar-clock-breakout
W=data/dollar-clock

python3 $P/prepare_data.py --out $W
dotnet run --project src/Bytex.Cli -- catalog add-instrument --path $W/catalog --file $W/instrument.json
dotnet run --project src/Bytex.Cli -- catalog import-csv --path $W/catalog --file $W/prints.csv --kind trades --instrument bx-market:v2/BINANCE/BTCUSDT --timestamp-format unix_us

dotnet run --project src/Bytex.Cli -- documents validate --document $P/strategy.json --catalog $W/catalog
dotnet run --project src/Bytex.Cli -- documents validate --document $P/strategy-hourly-control.json --catalog $W/catalog
dotnet run --project src/Bytex.Cli -- backtest --config $P/backtest.json --document-diagnostics
dotnet run --project src/Bytex.Cli -- backtest --config $P/hourly-control/backtest.json --document-diagnostics
python3 $P/verify.py --prints $W/prints.csv --reports $W/reports --stage quick
```

Those are the two committed results. The 24 grid runs behind the other tables:

```sh
dotnet run --project src/Bytex.Cli -- backtest --config $P/tuning.json
dotnet run --project src/Bytex.Cli -- backtest --config $P/holdout-grid.json
python3 $P/verify.py --prints $W/prints.csv --reports $W/reports
```

On an 8 GB M1 MacBook Pro the first block took 1 to 2 minutes in a fresh clone, including the download and the first build with NuGet
packages already cached. The second block took about 1 minute. All reports together need about 800 MB of disk.

Import once: a second import into the same catalog is not needed. To check by eye in `result.json` (USDT): 98 orders, 70 fills, 35
positions, `endingBalance` 97,965.63308872, `totalCommissions` 2,588.96718118, `maxDrawdownPercent` 9.87. In
`hourly-control/result.json`: 120 orders, 88 fills, 44 positions, 95,072.88477205, 3,747.73376995 and 12.25.

**Data.** `data.binance.vision`, spot BTCUSDT 3-minute klines, 30 monthly files, 2024-06 to 2026-11, 22.7 MB. The script checks
each file against the SHA-256 that Binance publishes. No kline is missing. It writes the instrument
definition and one data file:

```
f081cf69d8212175b085685be06d776b6ca34e3b247fc3af0955388be4043f90 prints.csv 438240 rows
```

**Derived prints.** The Engine builds value bars from trades only, so each kline becomes one print: time = kline close, price = close,
size = the kline's base volume. Highs and lows inside the 3 minutes are lost for both clocks. 87 volumes with a sixth decimal are
rounded to the instrument's 0.00001 BTC. When a print crosses the step, the Engine splits it and the rest opens the next bar. If
one print closes several bars, they share a timestamp and the document evaluates only the first: 95 such prints in the tuning period
(118 bars not evaluated) and 4 in the holdout (4 bars).

**Fills.** 100,000 USDT start, cash account, 0.1% maker and taker fee per fill, from the `instrument.json` that
`prepare_data.py` writes. **There is no slippage model**
(`probSlippage` stays at its default 0) and no seed is used. A market order fills at the print that completed the bar, so at the
signal close. A stop fills at the first print at or below its price, at that print's price: in the holdout on average 0.053% below
the stop on the value clock (7 stops) and 0.119% on the hourly clock (12 stops), at most 0.654%. An open position is closed at the
end of the run (`closePositionsAtEnd`).

## Hypothesis and pass mark

Written down and committed locally before the tuning grid and the holdout were run:

- **Hypothesis:** the same rule has a higher profit factor on value bars than on hourly bars.
- **Step:** the tuning period's traded value / 24 bars a day, to the nearest million USDT: 83,259,842, so 83,000,000.
- **Selection, per clock, tuning period only:** for each cell of N in {20, 40, 55} and K in {10, 20}, average the profit factor of the cell
  and its grid neighbours. The highest average wins; ties go to the smaller N, then the smaller K.
- **Pass mark:** the mean daily P&L difference (value minus hourly, 00:00 UTC marks) over the holdout, with a moving-block bootstrap 95%
  interval: 7-day blocks, 10,000 resamples, seed 20261224. "Different" only if the interval excludes 0.

**Outcome: inconclusive.** 183 days, mean +15.81 USDT a day (+2,892.75 in total), interval -29.95 to +60.17. The value clock has the higher
profit factor on the holdout, 0.88 against 0.75, but both are below 1 and this difference is well within chance.

Positions are valued at every print here. With trades and no quotes, the Engine's own equity curve values an open position at the last
*finished bar*, a different moment for each clock; that curve gives -30.51 to +60.61 and the same verdict.

## Bar statistics

Log returns from bar close to bar close, rebuilt without the Engine by `verify.py`. This is what the literature is about.

| | Tuning, value | Tuning, hourly | Holdout, value | Holdout, hourly |
| --- | ---: | ---: | ---: | ---: |
| Bars evaluated | 17,456 | 17,520 | 2,659 | 4,392 |
| Bars a day: mean (min to max) | 23.91 (3 to 120) | 24 (24 to 24) | 14.53 (4 to 41) | 24 (24 to 24) |
| Standard deviation of bars a day | 15.5 | 0 | 6.6 | 0 |
| Excess kurtosis (normal = 0) | **1.77** | 9.64 | **1.80** | 15.81 |
| Jarque-Bera statistic | **2,316** | 67,941 | **371** | 45,759 |
| Lag-1 autocorrelation | -0.0036 | -0.0132 | +0.0023 | -0.0254 |

- **Closer to normal: yes, clearly, in both periods.** Still not normal: the 5% critical value of Jarque-Bera is 5.99.
- **Less serial correlation: not shown.** All four values lie within two standard errors of zero (2/√n is 0.015 for both tuning columns, 0.039 and 0.030 for the holdout).
- **The better distribution did not turn into profit.**

## Results

`net`, `fees` and `gross` are USDT on a 100,000 start. Gross is net plus fees. Extracted from the Engine's results by `verify.py`
into `grid-summary.csv`, which also has win counts, exits by type and the largest loss per run.

**Selected cells**

| | Tuning, value | Tuning, hourly | Holdout, value | Holdout, hourly |
| --- | ---: | ---: | ---: | ---: |
| Trades (win rate) | 236 (37.3%) | 162 (33.3%) | 35 (37.1%) | 44 (27.3%) |
| Profit factor | 0.84 | 0.79 | 0.88 | 0.75 |
| Gross | +1,492.94 | -1,803.98 | +554.60 | -1,179.38 |
| Fees | 16,867.23 | 11,366.04 | 2,588.97 | 3,747.73 |
| **Net** | **-15,374.29** | **-13,170.02** | **-2,034.37** | **-4,927.12** |
| Max drawdown, Engine | 17.54% | 16.45% | 9.87% | 12.25% |
| Max drawdown, valued at every print | 17.71% | 16.52% | 9.87% | 12.25% |
| Time in the market | 50.0% | 37.3% | 48.5% | 34.9% |
| Left by stop / channel / end of run | 29 / 206 / 1 | 29 / 133 / 0 | 7 / 28 / 0 | 12 / 32 / 0 |

**Costs decide it.** On the value clock the rule was slightly positive before fees in both periods, and fees were about 11 and 5 times that
gain. Losing less than BTC in the holdout is no skill: the rule is in the market about half the time with at most half the balance.

**All cells.** Each entry is net return / profit factor. The holdout columns other than the two in bold were run after the primary test and are secondary.

| N / K | Tuning, value | Tuning, hourly | Holdout, value | Holdout, hourly |
| --- | ---: | ---: | ---: | ---: |
| 20 / 10 | -23.33% / 0.78 | -27.71% / 0.73 | +2.15% / 1.12 | +1.73% / 1.08 |
| 20 / 20 | -15.37% / 0.84 | -16.14% / 0.82 | **-2.03% / 0.88** | -2.39% / 0.90 |
| 40 / 10 | -28.66% / 0.64 | -20.36% / 0.72 | +3.22% / 1.29 | +0.97% / 1.06 |
| 40 / 20 | -18.95% / 0.71 | -13.17% / 0.79 | -0.32% / 0.96 | **-4.93% / 0.75** |
| 55 / 10 | -21.38% / 0.67 | -17.45% / 0.72 | +7.31% / 2.47 | +2.37% / 1.20 |
| 55 / 20 | -15.53% / 0.71 | -10.35% / 0.81 | +0.22% / 1.03 | -1.35% / 0.91 |

- All 12 tuning runs lost money, so the selection picked the least bad region, not a good one.
- Cell by cell, the value clock had the higher profit factor in 2 of 6 cells in tuning and in 5 of 6 in the holdout. The two periods disagree.
- The best holdout cell (value, 55/10, 20 trades) was the second worst value cell in tuning. Picking it now would be hindsight.

**What was run.** The 12 tuning runs, the 2 primary holdout runs, then the 12-run holdout grid, which repeats those 2. Before the plan was
fixed, October 2026 was run with N=20, K=10 on 1-, 3- and 5-minute prints for both clocks, to see whether the Engine could do this; all six lost
between 4.7% and 6.5%. **So the holdout was not completely unseen.** A 12-run check of the scripts used June 2024, inside the tuning
period. No rule, period or tested parameter was changed after the holdout. (The unused default for K in both documents was then set to 20;
every configuration sets N and K itself.)

## Independent check

`verify.py` uses no Engine code. It rebuilds both kinds of bar from the prints, replays the rules table, and compares its orders with the
Engine's. In the two committed runs all 79 entries, 79 stop prices, 79 order sizes and 158 fills with their fees match exactly, and so do
175,680 equity points. Over all 26 runs that is 3,078 entries, stops and sizes, 6,156 fills and 5,434,560 equity points. It also
compares the fresh results with the committed ones and exits non-zero on any mismatch. The cap counts are checked against
`decisions.jsonl` and the bar counts against `frames.json`, which `--document-diagnostics` writes.

`documents validate` reports `valid (0 warnings)` for both documents, with and without `--catalog`. Engine 1.0.1 (`1aa9c57`) and
commit `0cc833d` give the same `result.json` files except `runStarted`, `runFinished` and `elapsedSeconds`.

## Known limits

- **Not real dollar bars.** They can only close at a 3-minute boundary, so the closing price can be up to three minutes late.
- **The clock drifts.** The step was sized for 24 bars a day in tuning. Less was traded in the holdout and it gave 14.5, so the same N covers more
  hours there. Part of any difference is a slower rule that pays fewer fees, not a better clock.
- **The primary test compares two selected cells**, N=20 with N=40, so it mixes clock and parameter. The table shows each cell side by side.
- **35 and 44 trades in six months** can only reveal a very large difference.
- **Fills are optimistic.** A market order gets exactly the signal close. Real spread and slippage would make every figure worse.
- One coin, one exchange, one fee level.

Market data: Binance Vision, under its [dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md)
(CC BY-NC-SA 4.0). None is included here. The two `result.json` files and `grid-summary.csv` are derived from it and keep that licence.

Designed, coded and written with AI assistance (Claude). Every figure comes from runs on the author's machine. Not investment advice.
