# What rebalancing the basket was worth

Background to the [README](README.md): the rebalancing study, the checks added later, the protocol and the optional runs.

**There was no rebalancing premium in either period.** Putting the coins back to equal weights earned less than leaving them alone, by 44 points of log growth in development and 9 in the holdout. The textbook formula promises +86 and +45.

## The question

"Rebalance volatile assets and collect the volatility" is common advice. The textbook premium is half the gap between the average coin's variance and the basket's variance (Fernholz and Shay 1982, Booth and Fama 1992). It is correct, but it is measured against the log growth of the *average coin*, which nobody can hold. Buying the coins and doing nothing also beats that average, because winners grow into larger weights: by 192 points in development, against 147 for daily rebalancing. Only the difference is money.

All figures are 100 x log growth, the natural logarithm of end over start:

| 100 x log growth | 2020 | 2021 | 2022 | 2023 | **Dev.** | 2024 | 2025 | 2026* | **Holdout** |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Textbook premium | +17.3 | +33.3 | +22.9 | +12.8 | **+86.3** | +17.0 | +15.8 | +11.8 | **+44.5** |
| Daily rebalancing less holding, exact, no costs | -2.6 | -4.7 | -22.8 | -15.2 | -45.4 | -9.2 | -10.4 | +1.7 | -17.9 |
| **Measured in the Engine, bands and fees included** | +1.5 | -10.0 | -21.3 | -14.6 | **-44.4** | -4.4 | -7.0 | +2.4 | **-8.9** |

*January to November.

The measured row is the run `rebalance` less the run `drift` of the ladder in the README. Fees explain about one point of the 44 and half a point of the 9; the rest comes from selling winners that kept winning and buying losers that kept losing. The daily difference is not statistically significant (t = -1.6 and -0.5), so the safe claim is "no sign of a premium", not "rebalancing always loses".

**Tighter bands lost more** (`rebalance` in development, 100 x log growth against `drift`):

| Band | 10% | 25% (submitted) | 50% | 100% |
| --- | ---: | ---: | ---: | ---: |
| Against holding | -55 | -44 | -39 | -20 |

Rebalancing should pay when coins swing around a common trend and lose when a few run away. Seven calendar years of one asset class cannot settle how often each happens.

## The three-month rule

A pair must have traded in all three months of the quarter that selects it. This rule for the coin lists flatters the result a little. Without it BCH (renamed from BCHABC in November 2019), GRT, ORDI and PNUT replace ETC, DOT, RUNE and SHIB in the lists of 2020, 2021, 2024 and 2025. The ladder run on those lists gave the basket +172.0% in development and +2.2% in the holdout, and rebalancing against holding -43 and -17.

It needs candles that are not in `dataset.csv`, so `verify` does not cover it.

## Trend length of 250 days, added after the freeze

The frozen study tried 100 and 150 days, both below the submitted 200, so it could not show whether 200 is a peak or an edge. I ran 250 days once, after the holdout had been seen, on the development years only. It changed nothing in the strategy, and I did not run it on the holdout.

| Trend, development 2020 to 2023 | Return | Sharpe | Max drawdown | Fills |
| --- | ---: | ---: | ---: | ---: |
| 100 days | +140.1% | 0.96 | 42.6% | 473 |
| 150 days | +133.1% | 0.94 | 44.5% | 461 |
| **200 days (submitted)** | **+166.7%** | **1.11** | **34.4%** | **431** |
| 250 days, added later | +166.9% | 1.11 | 34.5% | 427 |
| No brake (`volatilityTarget`) | +148.4% | 0.97 | 43.5% | 442 |

So 200 is not a lone peak, but this is weak evidence. The runs with 200 and 250 days make the same trades until January 2023, so they pass the 2022 bear market with the same brake. A shorter trend still removes the benefit. 200 was also picked with development results in view: the prototype tried 100 and 200 days of BTC's trend, and 200 did better each time. An earlier version used the trend of the basket's own coins over 50, 100 and 200 days, and there 200 was not always the best.

To repeat it after the commands in the README (Bash; `verify` does not cover this run):

```bash
sed -e 's/"runId": "rebalance-premium"/"runId": "dev-trendDays-250"/' -e '/"limits": {/,/}/d' -e 's/"trendDays": 200/"trendDays": 250/' -e 's/"end": "2026-12-01/"end": "2024-01-01/' examples/community/duongnq2798-rebalance-premium/backtest.json > data/rebalance-premium/study/trend-250.json
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/rebalance-premium/plugins backtest --config ./data/rebalance-premium/study/trend-250.json
dotnet run --project examples/community/duongnq2798-rebalance-premium/tool -c Release -- figures dev-trendDays-250
```

The last command prints the row in the columns of `study.csv`:

```text
dev-trendDays-250,development,0.9817,0.2780,0.2480,1.1144,0.3448,0.7198,1680.95,427
```

`tool/Study.cs` is one of the frozen files, so the run is described here and not added to it or to `study.csv`.

## Protocol

Every choice was made on 2020 to 2023, in 169 runs of a rough prototype and 42 Engine runs; 35 of those were repeated after a fix to the sizing around halted coins that left the ladder unchanged. Twelve coins is not the best basket size tried. Smaller ones leave LUNA out, which is why I did not take them. The prototype also ran 15 coins, which did slightly better than 12; I kept 12.

Development had already shown no premium. `freeze.txt` holds the SHA-256 of the strategy, configuration, coin data and study definition, written with four pass criteria before the holdout was run, once. All four were met:

1. In every holdout year rebalancing earns less than the textbook premium, and over the holdout it loses to holding.
2. In every holdout year the exact cost-free difference is within 6 points of the measured one.
3. The full strategy has a volatility of 15% to 30%, a drawdown of at most 50% and at most 0.6 of `drift`'s.
4. The full strategy's Sharpe ratio is not below `drift`'s.

The second and the first half of the first follow almost from arithmetic and mainly check the implementation. The open questions were whether rebalancing would lose to holding overall and whether the basket would keep its risk in range. Its margin over `drift`'s Sharpe ratio is too small to mean anything.

No rule or parameter was changed afterwards. Added later, as information only: the BTC rows, the run without the three-month rule, the run with a 250-day trend, and the chart.

## Optional runs

After the commands in the README:

```bash
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/rebalance-premium/plugins backtest --config ./data/rebalance-premium/study/robustness.json
dotnet run --project examples/community/duongnq2798-rebalance-premium/tool -c Release -- verify
dotnet run --project examples/community/duongnq2798-rebalance-premium/tool -c Release -- universe
```

- `robustness.json` holds 28 runs and takes about 5 minutes: one setting moved at a time, other bands, double cost and plain market orders. `verify` then checks them too.
- `universe` rebuilds the coin lists from about 6,100 monthly files and names the pairs the three-month rule leaves out. It takes 7 to 18 minutes and resumes after a dropped connection.

## Data notes

- `dataset.csv` pins one SHA-256 per coin segment, taken over the lines `<file> <sha256>` of its monthly files.
- Binance reused the ticker LUNAUSDT for a new coin on 2022-05-31; `prepare` ends the series at the hole before it, on 2022-05-13.
- The account is margin at leverage 1 only because a cash account makes `result.json` 9 MB instead of 2.5. The run `check-cash` in the optional set trades identically.

## The chart

`chart.svg` starts every line at 100 in each period, so the line ends are the returns in the README's first table. The basket comes from `result.json`, the held coins from the `drift` run, and BTC and cash from the BTC candles with a BTC share of 37% in development and 49% in the holdout. It shows one point a week plus each line's drawdown peak and trough. I drew it with a script that is not included. Before drawing, the script recomputed the return and drawdown of all three lines in both periods, and they matched `study.csv` to its four decimals.
