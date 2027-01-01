# Crowded Longs

**Sell short the perpetuals whose traders are unusually long. Buy those where they are unusually few.**

Every five minutes Binance publishes how many accounts are long a perpetual and how many are short, and the same for the
positions of its largest traders. This strategy reads both once a day and compares each coin with its own past year. Of the 30
most traded coins it buys the 6 least crowded and sells the 6 most crowded, in equal dollar amounts. No price, trend or
indicator decides what to trade.

**Read this first.** I chose the rule on data up to 2024 and then opened 2025 and 2026 once. It failed one of the seven marks I
had written down, the drawdown, and I changed two things afterwards. The column "From 2025" includes both changes, so it is
**not a clean test on unseen data**. [The details](#how-the-rule-was-chosen) are below. Later I ran the unchanged rule on the
traders of another exchange, OKX, and there [it lost money](#the-same-rule-on-okxs-traders-it-failed): the accounts ratio worked
again, the top trader ratio did not.

| 1 March 2022 to 30 November 2026, after fees, slippage and funding | All | To 2024 | From 2025 |
| --- | ---: | ---: | ---: |
| **Return on 100,000 USDT** | **+108.4%** | +59.7% | **+30.7%** |
| **Sharpe ratio** (365 days) | **1.13** | 1.28 | **0.94** |
| **Largest drawdown**, marked hourly | **16.1%** | 14.0% | **16.1%** |
| BTC | +38% | +117% | -36% |

The whole-period return is the Engine's. The strategy's other figures come from [audit.py](audit.py), a second calculation that
shares no code with the strategy and ends 0.22% above the Engine. The BTC row is the change in its daily close.

Is it luck? Thirty random rankings with the same costs had a median return of -18.5% and a best Sharpe ratio of 0.58. From 2025
alone the best of them reached 0.91, close to the strategy's 0.94, so two years prove little. The gap over the whole period is
large, but most of that period is the data I chose the rule on, and that favors the strategy.

## Why it might work

This is a guess, not something I have shown. Every perpetual has a buyer for each seller. When more accounts than usual are long,
many small buyers may face a few larger sellers. If the small ones came late and use leverage, they leave together when the
price turns, and until then they often pay funding. Of the 109,000 USDT profit, 41,000 came from funding and 68,000 from prices after costs.

This covers the accounts ratio only. I included the top trader ratio because it worked up to 2024, not because of this story.

## Rules

| | |
| --- | --- |
| Universe | The 30 USDT perpetuals on Binance with the highest average turnover over 90 days, including those delisted since. No stocks, gold, stablecoins or indexes |
| Crowding | Average log ratio of the last 7 days minus the coin's own average of the last 365 (at least 60) |
| Two ratios | Long to short **accounts**, and long to short **positions of top traders**. Each is turned into a rank, and the ranks are averaged. A ratio needs 5 of the 7 days, and is skipped on a day when fewer than 20 coins have it |
| Buy / sell short | The 6 lowest / the 6 highest. Weights are 1 / 60-day volatility |
| Size | 35% of equity long and 35% short, so there is no leverage. It holds about 22 coins, most of them 0.5% to 7% of equity |
| Holding | 14 days. The book is 14 slices and one is renewed each day, so the result does not depend on which day you start |
| Timing | Decided on data up to 00:00 UTC, filled at the 01:00 price |
| Costs | 0.15% a trade (0.05% fee, 0.10% slippage) and every funding payment |

**There is no stop, and a short has no maximum loss.** Size is the only protection: a 5% short that doubles costs 5% of equity,
and one that rises sevenfold costs 30%. A calm coin that is picked many days in a row can grow larger. The largest position at
the end of a day was 23% of equity.

It is written in C# because a JSON strategy document cannot rank 30 instruments against each other or hold 14 overlapping portfolios.

## Reproduce

Needs the .NET 10 SDK, and Python 3.9 or later without packages. No account or key. From the repository root:

```sh
dotnet run -c Release --project examples/community/astrorehan-crowded-longs/Prepare

dotnet build -c Release examples/community/astrorehan-crowded-longs/Strategy -o artifacts/crowded-longs/plugins/crowded-longs

dotnet run -c Release --project src/Bytex.Cli -- --log-level Warning --plugins artifacts/crowded-longs/plugins backtest --config examples/community/astrorehan-crowded-longs/backtest.json

python examples/community/astrorehan-crowded-longs/audit.py

dotnet test -c Release examples/community/astrorehan-crowded-longs/Tests
```

**The first command took two minutes here**, and will take longer on a slow line. Binance keeps the ratios in one small file per
coin and day, so it asks for about 161,000 files. It keeps about 420 MB in `artifacts/`, 570 MB after the backtest, and
continues where it stopped if you interrupt it. It fails if a coin's data does not match the SHA-256 in
[data/symbols.csv](data/symbols.csv). The backtest took two minutes,
the audit 40 seconds. The audit tells you whether your run equals [result.json](result.json).

| Figure to check | Value |
| --- | ---: |
| Ending balance | 208,378.63473818 USDT |
| Orders | 30,066, none rejected |
| Closed positions | 1,021 (496 winners), none left open |
| Fees and slippage | 20,087.94 USDT |
| Maximum drawdown in the Engine | 15.61% (marked a few times a day, so lower than the hourly 16.1%) |

The Engine prints a Sharpe ratio of 0.83. It uses 252 days a year and counts the first 12 months, which only fill the averages.

Run on Engine commit `3019939` (1.0.3), Windows 11, SDK 10.0.405. `result.json` is the Engine's report with the long tables
emptied and one equity point a day; the full file is 110 MB.

**The data** is [Binance Vision](https://data.binance.vision/)'s: hourly candles, funding and ratios of USDT perpetuals, from March
2021 to November 2026. It comes under
[CC BY-NC-SA 4.0 and Binance's dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md),
which do not allow commercial use. For that reason it is downloaded and not part of this entry. The numbers in `result.json` were
calculated from it. Binance has no part in this work.

The monthly candle files of about 20 of these coins lack 26 to 28 February and 1 and 2 April 2022. The daily files have those days,
so `Prepare` adds them. For 16 months of ICP, LIT and JUP the archive has candles but no funding, and the result lacks it too.

**The list of coins** has the 248 coins that were ever among the first 36, so that the stress test below can rank 36. The strategy itself
finds the first 30 every day. The list can be rebuilt with
`python examples/community/astrorehan-crowded-longs/check_symbols.py`, which ranks every contract again and took three minutes here. Three
contracts that would have ranked are left out: gold (PAXG, 180 days), and two coins whose tickers are not in Latin letters (80 and 49
days). With gold, the audit gives +105.1% instead of +108.8%. I did not run the other two.

**The audit** starts from the raw price and funding files and rebuilds every ranking, order, payment and balance. It takes the
ratios as Prepare stored them, one reading a day, so it does not check that step again. It finds 30,035 of the
Engine's 30,060 trades on the same coin and day, 30,029 of them at the same price. Nearly all other differences are single lots,
rounded up in one and down in the other. The six trades at another price close coins that Binance had delisted (LUNA, FTT, TOMO,
FTM, EOS, TON). Their data has ended, so the Engine fills them inside the range of the last candle, two better and four worse than
the last price. The furthest off is LUNA, bought back at 1.04 when it last traded at 0.008. It was 35 coins, so it cost 36 USDT. In the market you would have to leave before the delisting.

## Year by year

| | Return | Sharpe | Drawdown |
| --- | ---: | ---: | ---: |
| 2022, from March | +10.6% | 1.07 | 8.7% |
| 2023 | +23.7% | 1.64 | 8.0% |
| 2024 | +16.8% | 1.11 | 14.0% |
| 2025 | +2.3% | 0.23 | 16.1% |
| 2026, to November | +27.8% | 1.60 | 15.4% |

## Stress

Every line is a full rerun by `audit.py --stress`.

| | Return | Sharpe | Drawdown | Return from 2025 | Sharpe from 2025 |
| --- | ---: | ---: | ---: | ---: | ---: |
| **As submitted** | **+108.8%** | **1.13** | **16.1%** | **+30.7%** | **0.94** |
| Fee tripled | +89.9% | 0.99 | 16.8% | +26.0% | 0.83 |
| Fee and slippage tripled, 0.45% a trade | +57.3% | 0.72 | 18.2% | +17.1% | 0.60 |
| Orders 1 hour later | +107.4% | 1.12 | 16.0% | +30.2% | 0.93 |
| Orders 6 hours later | +106.2% | 1.10 | 16.2% | +29.6% | 0.91 |
| Orders 22 hours later | +104.2% | 1.08 | 16.9% | +30.0% | 0.90 |
| 10 other settings, each number about 20% lower or higher | +83% to +127% | 0.95 to 1.31 | 14.9% to 18.5% | +17% to +35% | 0.63 to 1.02 |
| Two slices, one renewed a week, all seven weekdays | +73% to +135% | 0.84 to 1.24 | 14.9% to 20.3% | +17% to +46% | 0.59 to 1.23 |
| One slice, renewed every 14 days, all 14 starting days | +41% to +242% | 0.50 to 1.59 | 16.1% to 32.9% | -3% to +69% | 0.04 to 1.56 |
| Equal weights instead of volatility | +170.5% | 1.07 | 25.8% | +91.1% | 1.33 |
| 50% long and 50% short | +177.7% | 1.13 | 22.3% | +44.5% | 0.94 |
| BTC and ETH, two of its best coins, never held | +89.9% | 0.96 | 22.2% | +20.2% | 0.66 |
| Accounts ratio only | +120.9% | 1.12 | 17.4% | +47.6% | 1.21 |
| Top trader ratio only | +57.8% | 0.85 | 15.3% | +9.2% | 0.39 |
| Ranked by 7-day funding instead | +82.8% | 0.82 | 21.9% | +34.6% | 0.84 |
| 30 random rankings, median | -18.5% | -0.34 | | -5.3% | -0.21 |

Of 188 coins held, 100 made money. BTC, XRP and TRB earned the most, 16,700, 13,400 and 13,300 USDT. ENA lost the most, 16,800.

## The same rule on Bybit's traders

If the idea is right, it should also work with the traders of another exchange. Bybit publishes its own accounts ratio, which I
had not looked at while I chose the rule. This test keeps every setting, coin, price and cost, and only replaces Binance's
accounts ratio with Bybit's. I wrote down what would count as a confirmation before running it: a Sharpe ratio above 0.5 for the
whole period and above 0 from 2025.

| | Return | Sharpe | Drawdown | Return from 2025 | Sharpe from 2025 |
| --- | ---: | ---: | ---: | ---: | ---: |
| Accounts ratio only, Binance | +120.9% | 1.12 | 17.4% | +47.6% | 1.21 |
| **Accounts ratio only, Bybit** | **+183.2%** | **1.37** | 18.3% | **+80.8%** | **1.64** |
| The same with 0.45% a trade | +112.4% | 1.02 | 20.6% | +61.4% | 1.35 |
| Bybit accounts and Binance top traders | +101.3% | 1.11 | 17.4% | +19.6% | 0.68 |

It passed. It is a second source for the ratio, not a second market: the coins, the years and the Binance prices are the same, so
it does not make 2025 and 2026 unseen data. The last row shows again that the top trader ratio has hurt since 2025. The submitted
strategy has not changed. `python examples/community/astrorehan-crowded-longs/audit.py --bybit` repeats this. It downloads 245 of
the 248 coins from Bybit's public API (three were never there) and took about two minutes here.

## The same rule on OKX's traders: it failed

OKX publishes both ratios, so the whole rule can be tested there. Again every setting, coin, price and cost stays, and only the
ratios are OKX's. Its top trader ratio starts on 22 March 2024 and a coin needs 60 days of its own, so this covers June 2024 to
November 2026. Before opening it I wrote down seven marks: a Sharpe ratio above 0.5 with a profit, a profit from 2025, a profit at
0.45% a trade, a drawdown below 20%, a Sharpe ratio above 95% of 200 random rankings, a profit without the best coin, and a profit
in at least 8 of the 10 other settings above. **Only the drawdown passed.**

| June 2024 to November 2026 | Return | Sharpe | Drawdown | Return from 2025 | Sharpe from 2025 |
| --- | ---: | ---: | ---: | ---: | ---: |
| **Both ratios, OKX: the submitted rule** | **-11.9%** | **-0.42** | 16.7% | **-10.7%** | **-0.49** |
| The same with 0.45% a trade | -25.0% | -1.02 | 25.6% | -21.0% | -1.08 |
| The same without ETH, its best coin | -15.0% | -0.56 | 17.4% | -11.4% | -0.53 |
| 10 other settings, lowest to highest | -13.5% to -4.3% | -0.47 to -0.13 | 11.2% to 18.8% | -13.0% to -3.8% | -0.62 to -0.14 |
| Accounts ratio only, OKX | +47.0% | 1.21 | 15.9% | +26.9% | 1.00 |
| Top trader ratio only, OKX | -43.4% | -1.47 | 49.9% | -36.7% | -1.62 |
| Older readings used a day earlier (see below): both ratios | -9.9% | -0.34 | 16.0% | -10.4% | -0.48 |
| The same, accounts ratio only | +49.7% | 1.26 | 15.4% | +28.4% | 1.04 |
| The same, top trader ratio only | -45.3% | -1.55 | 52.1% | -38.3% | -1.70 |
| Both ratios, Binance, same coins | +63.0% | 1.43 | 15.5% | +28.2% | 0.97 |
| Accounts ratio only, Binance, same coins | +45.7% | 1.11 | 17.4% | +28.0% | 0.96 |
| Top trader ratio only, Binance, same coins | +41.6% | 1.13 | 14.1% | +18.2% | 0.73 |

Of the 200 random rankings, 101 had a Sharpe ratio as high as the rule's or higher.

- **The accounts ratio held up on a third exchange.** The two exchanges rank the coins alike, but not equally: the average rank
  correlation is 0.54. It was not one of the seven marks, so read it as support, not as a pass.
- **The top trader ratio did not.** OKX's hardly agrees with Binance's (-0.14), and following it lost 43%. I do not know why.
  The two may count different people: OKX's top traders are the 5% with the largest positions, Binance's the 20% with the largest
  margin balance. Either way, nothing outside Binance supports this half of the rule.

I did not drop the top trader ratio or turn it around, because that would be choosing after seeing the result. The submitted
strategy is unchanged.

**The day of OKX's readings.** OKX does not say when a daily reading is taken. Until the middle of August 2026 the accounts ratio
moves with the price of the day before its stamp, and after that with the price of its own day. So the older readings were
probably taken as the stamped day began, and the test above used them a day late. I noticed this after seeing the result, so the
marks stay with the first version. The corrected one fails as well.

**Coins.** OKX no longer answers for delisted contracts, so some coins have no rank: a median of 26 of the 30 had one, and never fewer
than 23. Six coins with ratios are left out: QNT because its price at OKX was more than 5% away from Binance's, so it may be
another coin with the same ticker, and BB, FET, ONE, SEI and VVV because OKX has no price for the months I compared.

`python examples/community/astrorehan-crowded-longs/audit.py --okx` repeats this. The download took six minutes here and
the 221 runs about four. OKX serves only the last 1,440 days, so from 2028 on the first months will be missing.

## How the rule was chosen

**Four of about eighty.** This entry is one of four I kept from about eighty ideas, some tried before it and some after. Most were already rejected on older data.
Eleven, this one included, were run once on January 2025 to November 2026, and I dropped seven of those. So allow for luck: with no skill at all, the best of eleven
would show a Sharpe ratio of about 1.1 over these 23 months. This one shows 0.94, so that period alone proves nothing.

1. On data up to 2024 I tried some 60 versions of this rule. Nearly all made money. I took one from the middle of the range.
2. Before opening 2025 and 2026 I wrote down seven marks, all at 50% long and 50% short: a Sharpe ratio above 0.5, a profit, a
   profit with the fee tripled, with orders a day late and without the best coin, a median Sharpe ratio above 0.3 over 14
   starting days, and **a drawdown below 20%. It was 20.5%.** The other six passed, the Sharpe ratio with 0.72.

These two figures come from my first, simpler calculation of 2025 and 2026, which valued the account once a day. The final version at
the same 50% size has a drawdown of 22.3%, valued every hour.

After seeing that, I made two changes:

- **Size.** I cut it from 50% to 35% a side, once, without trying others. This lowers the return and the drawdown and leaves the
  Sharpe ratio almost as it was.
- **Stocks removed.** With the code finished I downloaded December 2026, and the run lost 14.6%, nearly all on one short that rose
  669% in a day. It was a leveraged stock fund. Ten such contracts had passed my list of names since May 2026, so the universe now
  follows Binance's own classification. **Before this fix, 2025 to November 2026 showed +20.0% and a Sharpe ratio of 0.66.**

I also repaired the input, twice. Both repairs lowered the return of the whole period:

| | All | From 2025 |
| --- | ---: | ---: |
| Before | +139.7% | +28.9% |
| 6,000 ratio readings added that my first copy lacked, and two coins that belonged in the first 30 for 21 days | +126.8% | +30.7% |
| Five days in February and April 2022 added that Binance's monthly candle files lack | **+108.4%** | **+30.7%** |

The second gap had kept SOL, XRP, LTC and others out of the universe until the summer of 2022, because a coin needs 90 full days of
turnover. With them, 2022 made 10.6% instead of 20.3%. I did not repeat the 60 versions or the
seven marks on the repaired data. The rule is the one I had chosen before.

With the stocks removed, December to the 30th is **-1.1%**, while BTC fell 16%. That is one month and proves little. It is not in
`result.json`, because Binance had not yet published its monthly files.

## When it fails

- **2025 made 2%,** and timing matters. With a single slice, two of the 14 starting days lost up to 3% after 2024 while the best
  made 69%. Using 14 slices averages these starting days.
- **Shorts can explode.** Several coins doubled in days during these years, and the stock fund above shows what one can cost.
- **The top trader ratio has hurt since 2025:** +30.7% with it, +47.6% without. It is also missing for most of 2022, and on
  [OKX's traders](#the-same-rule-on-okxs-traders-it-failed) it lost money. I kept it.
  I also kept the volatility weights, although equal weights earned more. Changing either now would be choosing after seeing the
  result.
- **It overlaps with funding.** Ranking by funding did about as well after 2024, with a larger drawdown.
- **It needs many small orders,** 17 a day with a median near 380 USDT at this size, and data that one exchange could stop
  publishing.
- **It is a backtest only.** The Engine has no live source for the two ratios.

This is a historical simulation, not advice.
