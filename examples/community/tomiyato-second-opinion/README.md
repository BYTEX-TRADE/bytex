# Second opinion

A long-only C# strategy for a basket of coins. It holds a coin only while most of the coin's own trends are up **and** most of
the other coins' trends are up too. It decides once a day.

The rule was fixed on prices up to December 2022 and then run once on each of two tests:

| Test | Return after fees | Maximum drawdown | The same coins, bought and held |
| --- | ---: | ---: | ---: |
| The same eight coins, 2023 to November 2026 | **+72.27%** | 29.98% | +152.34%, drawdown 67.01% |
| Eight other coins, 2021 to November 2026 | **+173.42%** | 37.30% | +257.33%, drawdown 88.45% |

Both met the marks set beforehand. Three things to know before reading on:

- **Holding earned more.** The strategy cut the drawdown by more than half. Its Sharpe ratio was only a little better, 0.73
  against 0.69 and 0.76 against 0.68.
- **It may still be luck.** The t statistics of the daily returns are 1.45 and 1.84. In 2025 and 2026 the strategy made
  almost nothing on the first eight coins and lost money on the others.
- **The agreement in its name did not pay.** Asking only the coin itself, or only the other coins, earned more in both tests.

What did hold up is the question behind it: the other coins alone, without a look at the coin's own chart, were about as good a
guide as the coin's own trend.

## Rules

Market: Binance spot, 1-hour candles of BTC, ETH, BNB, XRP, LTC, ADA, LINK and SOL against USDT, one cash account.

| Step | Rule | Parameter |
| --- | --- | --- |
| When | Once a day, on the close of the last hour before midnight UTC | |
| Trend | Four per coin: today's close is above the close 10, 20, 40 and 80 days ago | `lookbackDays` |
| Own opinion | More than half of the coin's own trends are up, so at least 3 of 4 | `askOwn` |
| Second opinion | More than half of all the other coins' trends, counted together, are up. The coin itself has no vote | `askOthers` |
| Entry | A market buy when both opinions turn favourable | |
| Exit | A market sell when either one no longer is | |

Risk:

| Rule | Parameter |
| --- | --- |
| One position is at most 12% of the account, so all eight stay below 96% and nothing is borrowed | `capPercent` |
| A coin that moves more than 2% in a normal day gets proportionally less. A normal day is the root mean square of the last 30 daily returns | `calmDayPercent`, `volatilityDays` |
| Every position has a stop-market order 4 normal days below the close it was bought on, placed as soon as the entry fills | `stopDays` |
| After a stop the coin waits until its signal has gone off and on again | |
| A stop that the venue refuses closes the position at the market | |

Hourly candles are used, not daily ones, for the fills. The Engine prices a market order sent on a candle's close halfway to that
candle's extreme. On a daily candle that would be a large and arbitrary cost. On the last hour it is a small one, and stops
trigger in the right hour.

## Reproduce

Engine commit `0cc833d` (1.0.1), .NET SDK 10.0.405, Python 3.10 or later with no packages. No key or account is needed.
From the repository root:

```sh
dotnet build src/Bytex.Cli -c Release
dotnet build examples/community/tomiyato-second-opinion -c Release
python examples/community/tomiyato-second-opinion/reproduce.py
python examples/community/tomiyato-second-opinion/crosscheck.py
```

`reproduce.py` downloads 1,411 monthly archives from `data.binance.vision`, checks each against the SHA-256 that Binance
publishes, and checks each merged CSV against the digest in the script. It then builds the catalog, runs all 22 backtests
below and compares the main one with `result.json`. The backtests took under two minutes on a laptop, plus the download.
Everything goes to `./second-opinion-work`.

Once the catalog exists, the submitted configuration also runs on its own:

```sh
dotnet run --project src/Bytex.Cli -c Release -- --plugins examples/community/tomiyato-second-opinion/bin/Release/net10.0 backtest --config examples/community/tomiyato-second-opinion/backtest.json --output ./reports
```

## Main run

`backtest.json`: one cash account of 100,000 USDT, 0.1% fee on every fill, `ohlcPath`, no random seed. It starts on 12 October
2022 because the longest trend needs 80 days, so the first decision falls at midnight on 1 January 2023. It ends on 1 December
2026.

| Figure | Value |
| --- | ---: |
| Final balance | 172,273.74 USDT |
| Maximum drawdown | 29.98% |
| Fees | 11,176.95 USDT |
| Fills | 1,053 |
| Closed positions | 525 |
| Won | 29.1% |
| Average trade, after fees | +1.38% |
| Profit factor | 1.54 |

Most trades lose a little and a few pay for them, as is usual when following trends. Without its ten best trades the main run
would have lost money.

| Year | Second opinion | Bought and held |
| --- | ---: | ---: |
| 2023 | +13.1% | +198.5% |
| 2024 | +55.8% | +88.1% |
| 2025 | +1.7% | -24.6% |
| 2026, to November | -3.9% | -40.4% |

Profit by coin in USDT: XRP 24,660, BNB 16,550, ADA 15,390, SOL 9,460, BTC 5,913, ETH 2,180, LTC -334, LINK -1,545.

## The second test

The same rule and the same parameters on DOGE, DOT, AVAX, ATOM, TRX, XLM, ETC and BCH, from 1 January 2021. I had computed nothing
on these coins before. The Engine's own figure for this run is +177.82%, because it includes the first day, 31 December 2020.

| Year | Second opinion | Bought and held |
| --- | ---: | ---: |
| 2021 | +121.2% | +1036.0% |
| 2022 | -11.1% | -71.4% |
| 2023 | +8.3% | +67.0% |
| 2024 | +64.3% | +126.3% |
| 2025 | -9.7% | -53.7% |
| 2026, to November | -13.5% | -37.2% |

Three coins made nearly all of it: AVAX 73,926, XLM 58,453 and DOGE 40,248 USDT. BCH lost 16,561.

## Whose opinion counts

| Return / drawdown | Own trends only | The other coins only | Both (submitted) |
| --- | ---: | ---: | ---: |
| 2017 to 2022, used to choose the rule | +555.33% / 34.76% | +451.04% / 34.08% | +557.09% / 27.36% |
| Test 1 | +79.01% / 28.32% | +100.42% / 32.50% | +72.27% / 29.98% |
| Test 2 | +295.07% / 41.64% | +305.98% / 46.82% | +177.82% / 37.30% |

On the years I chose from, asking both looked best. In the tests it cost return and lowered the drawdown in only one of them. I
kept the rule as it was fixed, because switching to the winner now would turn the tests into another round of choosing.

## Other runs of test 1

| Run | Return | Max drawdown | Average trade |
| --- | ---: | ---: | ---: |
| Fee doubled to 0.2% | +58.31% | 31.57% | +1.18% |
| `lowFirst` or `highFirst` | +72.27% | 29.98% | +1.38% |
| No stop | +74.71% | 29.71% | +1.41% |
| Stop at 2 / 6 normal days | +75.78% / +70.14% | 30.46% / 29.71% | +1.36% / +1.36% |
| Trends of 5, 10, 20 and 40 days | +91.78% | 25.83% | +0.97% |
| Calm day 1% / 4% | +39.91% / +43.03% | 17.05% / 39.69% | +1.38% / +0.86% |

The stop hardly matters to the result. The daily exit usually comes first, and only 12 of 525 trades ended at the stop. It is there
for the day that is worse than any in this data. With a calm day of 4% the positions are larger, and some entries were refused
because the cash had run out.

Test 2 with the fee doubled returns +153.08%.

## How the rule was chosen

The order below is my own record. Nothing in this directory can prove it.

1. I looked only at the first eight coins, up to December 2022. I compared own, others and both; eight single lookbacks and four
   sets of four; stops from none to 6 normal days; and calm days from 1% to none.
2. I kept the first set of lookbacks I tried. In place of the best single lookback, the four vote together.
3. The strategy was written and compared with a second calculation on those years before any later price was loaded, so that no
   repair could be made after seeing the result.
4. I then wrote down the rule, both tests and the marks: a return above zero after fees, a Sharpe ratio above holding, and less than
   half of its drawdown. Each test was run once and nothing was changed after it. The other runs above came later.
5. Before submitting I gave each coin one instrument file for all years, with the finest price step in its archive. That moved the
   main result from +72.26% to +72.27%.

This is a test on later years, not a blind one. I knew the general course of the market, and I had already tested an
[unrelated hourly rule](https://github.com/BYTEX-TRADE/bytex/pull/5625) on six of the first eight coins. It failed.

## The second calculation

`crosscheck.py` derives the trades from the CSV files with its own code and no Engine. It covers both tests and the
development years. All 1,656 entries match in coin and hour, and 1,580 exits match in hour. The other 76 finish later in the Engine,
by up to 7 hours, and never earlier. The Engine lets an order take at most 10% of a candle's volume, which the script does not model.

## Limits

- Both sets of coins were picked in 2026 and still trade today. Coins that disappeared are missing, which flatters the strategy and
  flatters holding even more.
- The coins move together. Eight coins are far fewer than eight independent tests, and the two tests share the years from 2023.
- The figures for holding carry no fee.
- Drawdowns in the first table are the Engine's hourly ones for the strategy and daily ones for holding, which flatters holding.
- Hourly candles do not show the spread or the order of prices inside the hour.
- The strategy does not save its state. After a restart it needs 80 days of candles before it decides again, and it would not
  recognise an open position.

## Files

| File | Content |
| --- | --- |
| `SecondOpinion.cs`, `SecondOpinion.csproj` | The strategy and its plugin |
| `backtest.json` | The main run |
| `result.json` | The Engine's complete result of that run |
| `instruments/*.instrument` | Instrument definitions from Binance's public API in December 2026, with a 0.1% fee and the price step described above |
| `reproduce.py`, `crosscheck.py` | Data, all runs and both checks |

The strategy, the scripts and this text were written with Claude Code. All figures come from runs on my own machine.
