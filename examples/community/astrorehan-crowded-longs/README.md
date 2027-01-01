# Crowded Longs

**Sell short the perpetuals whose traders are unusually long. Buy those where they are unusually few.**

Every five minutes Binance publishes how many accounts are long a perpetual and how many are short, and the same for the
positions of its largest traders. This strategy reads both once a day and compares each coin with its own past year. Of the 30
most traded coins it buys the 6 least crowded and sells the 6 most crowded, in equal dollar amounts. No price, trend or
indicator decides what to trade.

**Read this first.** I chose the rule on data up to 2024 and then opened 2025 and 2026 once. It failed one of the seven marks I
had written down, the drawdown, and I changed two things afterwards. The column "From 2025" includes both changes, so it is
**not a clean test on unseen data**. [The details](#how-the-rule-was-chosen) are below. Later I ran the unchanged rule on the
traders of another exchange, OKX, and there [it lost money](evidence.md#the-same-rule-on-okxs-traders-it-failed): the accounts ratio worked
again, the top trader ratio did not.

| 1 March 2022 to 30 November 2026, after fees, slippage and funding | All | To 2024 | From 2025 |
| --- | ---: | ---: | ---: |
| **Return on 100,000 USDT** | **+108.4%** | +59.7% | **+30.7%** |
| **Sharpe ratio** (365 days) | **1.13** | 1.28 | **0.94** |
| **Largest drawdown**, marked hourly | **16.1%** | 14.0% | **16.1%** |
| BTC | +38% | +117% | -36% |

The whole-period return is the Engine's. The strategy's other figures come from [audit.py](audit.py), a second calculation that
shares no code with the strategy and ends 0.22% above the Engine. The BTC row is the change in its daily close.

This page has what you need to understand, run and judge the strategy. [evidence.md](evidence.md) has every further test, the data
and the full history of the rule.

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

**The first command took two minutes here**, and will take longer on a slow line, because it asks for about 161,000 small files. It
continues where it stopped if you interrupt it, and checks each coin against the SHA-256 in
[data/symbols.csv](data/symbols.csv). The backtest took two minutes and the audit 40 seconds. Together they need 570 MB in
`artifacts/`. The audit tells you whether your run equals [result.json](result.json).

**Binance still rewrites old files now and then.** `Prepare` names the coins concerned and goes on. On 1 January 2027 that was
the ratios of LITUSDT and PUMPUSDT, for days before May 2025. The result with the new ratios is identical: the strategy never traded the
first coin, and the second only from October 2025 on.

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

**The audit** starts from the raw price and funding files and rebuilds every ranking, order, payment and balance. It takes the
ratios as Prepare stored them, so it does not check that step again. It finds 30,035 of
the Engine's 30,060 trades on the same coin and day, 30,029 of them at the same price ([the differences](evidence.md#the-audit)).

**The data** is [Binance Vision](https://data.binance.vision/)'s, under
[CC BY-NC-SA 4.0 and Binance's dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md),
which do not allow commercial use. For that reason it is downloaded and not part of this entry ([more](evidence.md#the-data)).

## Year by year

| | Return | Sharpe | Drawdown |
| --- | ---: | ---: | ---: |
| 2022, from March | +10.6% | 1.07 | 8.7% |
| 2023 | +23.7% | 1.64 | 8.0% |
| 2024 | +16.8% | 1.11 | 14.0% |
| 2025 | +2.3% | 0.23 | 16.1% |
| 2026, to November | +27.8% | 1.60 | 15.4% |

## Stress

Every line is a full rerun by `audit.py --stress`. [The full table](evidence.md#stress-in-full) is in evidence.md.

| | Return | Sharpe | Drawdown | Return from 2025 | Sharpe from 2025 |
| --- | ---: | ---: | ---: | ---: | ---: |
| **As submitted** | **+108.8%** | **1.13** | **16.1%** | **+30.7%** | **0.94** |
| Fee and slippage tripled, 0.45% a trade | +57.3% | 0.72 | 18.2% | +17.1% | 0.60 |
| Orders 22 hours later | +104.2% | 1.08 | 16.9% | +30.0% | 0.90 |
| 10 other settings, each number about 20% lower or higher | +83% to +127% | 0.95 to 1.31 | 14.9% to 18.5% | +17% to +35% | 0.63 to 1.02 |
| Two slices, one renewed a week, all seven weekdays | +73% to +135% | 0.84 to 1.24 | 14.9% to 20.3% | +17% to +46% | 0.59 to 1.23 |
| BTC and ETH, two of its best coins, never held | +89.9% | 0.96 | 22.2% | +20.2% | 0.66 |
| Accounts ratio only | +120.9% | 1.12 | 17.4% | +47.6% | 1.21 |
| Top trader ratio only | +57.8% | 0.85 | 15.3% | +9.2% | 0.39 |
| 30 random rankings, median | -18.5% | -0.34 | | -5.3% | -0.21 |

## The same rule on other exchanges

If the idea is right, it should also work with the traders of other exchanges. Each time I kept every setting, coin, price and cost,
replaced only the ratios, and wrote down beforehand what would count as a confirmation.

| | Return | Sharpe | Return from 2025 | Result |
| --- | ---: | ---: | ---: | --- |
| Bybit, accounts ratio only (it has no other) | +183.2% | 1.37 | +80.8% | [Passed](evidence.md#the-same-rule-on-bybits-traders) |
| **OKX, both ratios: the submitted rule**, from June 2024 | **-11.9%** | **-0.42** | **-10.7%** | **[Failed](evidence.md#the-same-rule-on-okxs-traders-it-failed)** six of seven marks |
| OKX, accounts ratio only, from June 2024 | +47.0% | 1.21 | +26.9% | Not one of the marks |
| OKX, top trader ratio only, from June 2024 | -43.4% | -1.47 | -36.7% | Not one of the marks |

So the accounts half of the rule is supported by three exchanges, the top trader half by Binance alone. I did not drop that half,
because that would be choosing after seeing the result. These are other traders, not other prices or years.
Some coins are missing: three of 248 on Bybit, and on OKX a median of 26 of the 30 had a rank. `audit.py --bybit` and `audit.py --okx` repeat the two tests.

## How the rule was chosen

**Four of about eighty.** This entry is one of four I kept from about eighty ideas, some tried before it and some after. Most were already rejected on older data.
Eleven, this one included, were run once on January 2025 to November 2026, and I dropped seven of those. So allow for luck: with no skill at all, the best of eleven
would show a Sharpe ratio of about 1.1 over these 23 months. This one shows 0.94, so that period alone proves nothing.

1. On data up to 2024 I tried some 60 versions of this rule. Nearly all made money. I took one from the middle of the range.
2. Before opening 2025 and 2026 I wrote down seven marks, all at 50% long and 50% short: a Sharpe ratio above 0.5, a profit, a
   profit with the fee tripled, with orders a day late and without the best coin, a median Sharpe ratio above 0.3 over 14
   starting days, and **a drawdown below 20%. It was 20.5%.** The other six passed, the Sharpe ratio with 0.72.

After seeing the 20.5% I cut the size once, from 50% to 35% a side. The final version at 50% has a drawdown of 22.3%. Later I removed contracts on stocks that had slipped into the
universe, after one short of a leveraged stock fund rose 669% in a day. **Before this fix, 2025 to November 2026 showed +20.0% and a Sharpe ratio of 0.66.** Two repairs of the input then lowered
the return of the whole period from +139.7% to +108.4%. I did not repeat the 60 versions or the seven marks on the repaired data. [The full history](evidence.md#changes-after-the-test) has the reasons and the figures.

December 2026 lost 14.6% when I first ran it, because of that stock fund. With the stocks removed it is **-1.1%** to the 30th, while BTC fell 16%. It is not in `result.json`.

## When it fails

- **2025 made 2%,** and timing matters. With a single slice, two of the 14 starting days lost up to 3% after 2024 while the best
  made 69%. Using 14 slices averages these starting days.
- **Shorts can explode.** Several coins doubled in days during these years, and the stock fund that rose 669% shows what one can cost.
- **The top trader ratio has hurt since 2025:** +30.7% with it, +47.6% without. It is also missing for most of 2022, and on
  [OKX's traders](evidence.md#the-same-rule-on-okxs-traders-it-failed) it lost money. I kept it.
  I also kept the volatility weights, although equal weights earned more. Changing either now would be choosing after seeing the
  result.
- **It overlaps with funding.** Ranking by funding did about as well after 2024, with a larger drawdown.
- **It needs many small orders,** 17 a day with a median near 380 USDT at this size, and data that one exchange could stop
  publishing.
- **It is a backtest only.** The Engine has no live source for the two ratios.

This is a historical simulation, not advice.
