# Dominance Gamma

**Buy the Bitcoin dominance index, hedge it with the coins inside it, and earn when those coins move further than Bitcoin.**

BTCDOMUSDT is a perpetual future on Binance. It follows an index that rises when Bitcoin beats about 20 other large
coins, a sum of `weight x BTC price / coin price`. Because the coin is in the denominator, the index gains more when a coin falls by half than it loses when the
coin doubles. A hedge in the coin itself moves evenly both ways, so a difference remains. For a coin with 10% of the index:

| | Index position | Hedge: 10% long the coin, 10% short BTC | Together |
| --- | ---: | ---: | ---: |
| BTC stands still, the coin falls by half | +10.0% | -5.0% | **+5.0%** |
| BTC stands still, the coin doubles | -5.0% | +10.0% | **+5.0%** |
| BTC rises 20%, the coin 40% | -1.4% | +2.0% | **+0.6%** |
| BTC rises 20%, the coin only 10% | +0.9% | -1.0% | **-0.1%** |

For small moves the result is about `weight x coin's move x (coin's move - BTC's move)`. It is a gain when the coin moves further than BTC, up or
down, or the other way, and a small loss when BTC moves further. Most coins swing more than BTC, so the gains win over time. Option traders call
such a curve gamma.

It is not free. A perpetual has no expiry, so its buyers and sellers pay each other a daily rate, the funding, and here the buyer usually
pays. **The strategy earns when the coins' swings bring in more than the funding takes.** It makes no forecast and always holds the same trade.

**Read this first.** A quarter of the profit since 2021, and more than half of the profit made since 2025, comes from one day: 13 April 2025, when the coin OM
collapsed. 2026 was a losing year. And BTCDOMUSDT is thinly traded, so this fits a small account.
[Details](#when-it-fails) are below.

| 15 July 2021 to 30 November 2026, after fees, slippage and funding | All | To 2024 | From 2025 |
| --- | ---: | ---: | ---: |
| **Return on 20,000 USDT** | **+70.3%** (10.4% a year) | +39.5% | **+22.1%** |
| The same without 13 and 14 April 2025 | +52.2% | +39.5% | +9.1% |
| **Sharpe ratio** (365 days) | **1.28** | 1.69 | **1.01** (0.82 without those days) |
| **Largest drawdown**, marked hourly | **6.4%** | 4.4% | **6.4%** |
| BTC | +82% | +185% | -36% |

I chose the rule on data up to 2024 and opened January 2025 to November 2026 once. The rule and its settings have not changed since then, but the account size, the way
it sends orders and the data have ([details](#how-the-rule-was-chosen)). The correlation of its daily returns with BTC's is 0.04.

## Rules

| | |
| --- | --- |
| Index | Long BTCDOMUSDT for 100% of equity |
| Hedge | Long each coin of the index for its weight, short BTC for the sum of these weights |
| Weights | Recovered from prices: every Thursday, the weights of zero or more that best explain the last 720 hourly returns of the published index (least squares) |
| Coins | The 20 perpetuals **on crypto coins** with the highest average turnover over 30 days, including those delisted since. Contracts on stocks, metals, oil and baskets are left out, because the index holds only coins. A coin needs 20 traded days of the 30. One of the 20 without all 720 hours of prices is skipped and not replaced. Weights below 0.3% are dropped, which leaves 11 coins in a typical week |
| Rebalancing | Once a day. A leg is traded only when it is more than 10% away from its target size. For a target below 2% of equity the 10% are measured on 2% of equity |
| Thin index | An order takes at most a tenth of an hour's volume, and the rest follows every hour. Until 80% of the index position exists, the hedge is only as large as the part that does |
| Timing | The weights use data up to 00:00 UTC. Sizes use the last price at 01:00, and the orders fill at the opening price of the hour that starts then. A new position gets its hedge at 02:00 |
| Costs | 0.15% a trade (0.05% fee, 0.10% slippage) and every funding payment in the archive |

All legs together are about 2.9 times equity, long and short. The configuration allows 10x because the Engine counts only realized profits as margin, and
here one leg's open profit pays for another leg's open loss. With 5x an early run had orders refused. There is no stop.

**Do the weights fit?** The recovered weights explain 96% of the variance of the index's hourly returns in the week *after* they were
calculated. Binance publishes only today's weights. I compared once, by hand, on 31 December 2026: the overlap was 81%, with ETH 44% (published 46%), BNB
23% (14%), XRP 17% (11%) and SOL 10% (9%). TRX, 6% of the index, was missing because it was not among the 20 most traded, and BNB and XRP
stood in for it.

It is written in C# because a JSON strategy document cannot fit the weights of 20 coins or size a hedge from them.

## Reproduce

Needs the .NET 10 SDK, and Python 3.9 or later without packages. No account or key. From the repository root:

```sh
dotnet run -c Release --project examples/community/astrorehan-dominance-gamma/Prepare

dotnet build -c Release examples/community/astrorehan-dominance-gamma/Strategy -o artifacts/dominance-gamma/plugins/dominance-gamma

dotnet run -c Release --project src/Bytex.Cli -- --log-level Warning --plugins artifacts/dominance-gamma/plugins backtest --config examples/community/astrorehan-dominance-gamma/backtest.json

python examples/community/astrorehan-dominance-gamma/audit.py

dotnet test -c Release examples/community/astrorehan-dominance-gamma/Tests
```

The download took about a minute and the backtest four. Together they need 500 MB in `artifacts/`. Prepare fails if a coin's data does
not match the SHA-256 in [data/symbols.csv](data/symbols.csv). The audit tells you whether your run equals [result.json](result.json).

| Figure to check | Value |
| --- | ---: |
| Ending balance | 34,062.77882736 USDT |
| Orders | 3,152, none rejected |
| Closed positions | 324 (137 winners), none left open |
| Fees and slippage | 2,126.86 USDT |
| Maximum drawdown in the Engine | 6.39% |

The Engine prints a Sharpe ratio of 1.10. It uses 252 days a year.

Run on Engine commit `3019939` (1.0.3), Windows 11, SDK 10.0.405. `result.json` is the Engine's report with the long tables emptied and
one equity point a day.

**The audit** is a second calculation in Python that shares no code with the strategy and finds the weights by another method.
It starts from the raw files and finds **all 3,152 trades of the Engine at the same hour and price, each within 1% of the size, and the
same ending balance**. The returns, Sharpe ratios and drawdowns by period come from it. `audit.py --stress` prints the stress table, and
`audit.py --facts` prints the other figures: without April 2025, the fit of the weights, BTC, funding and volume.

**The data** is [Binance Vision](https://data.binance.vision/)'s: hourly candles and funding of 345 USDT perpetuals and the hourly
index price, June 2021 to November 2026. The monthly files lack nine days, five of some coins and four of the index, and those come from the
daily files. The archive has no funding for some months of three coins. One of them, ICP, was held on 70 such days, in small size. The data is under
[CC BY-NC-SA 4.0 and Binance's dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md),
which do not allow commercial use. For that reason it is downloaded and not part of this entry. Binance has no part in this work.

**The list of coins** covers the months around every day on which a coin was among the first 24.
`python examples/community/astrorehan-dominance-gamma/check_symbols.py` ranks all 683 coin contracts of the archive again and finds the same 24 in the same order on all
1,965 days. It takes about a minute. **This list is what keeps other contracts out, the strategy itself does not check.** Some 250 contracts in the archive are not on a
coin by Binance's own classification. Lately many of them trade more than most coins, so with the full list they would take places in
the 20. Also left out: tokenized gold (PAXG, among the first 20 on 88 days) and three coins whose tickers are not in Latin letters (30, 10 and 5 days).

## Year by year

| | Return | Sharpe | Drawdown | From prices | Funding | Costs |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2021, from 15 July | -1.0% | -0.27 | 4.4% | +20.2% | -19.9% | -1.2% |
| 2022 | +12.4% | 1.91 | 4.1% | +32.5% | -18.9% | -1.7% |
| 2023 | +14.2% | 3.26 | 2.1% | +16.5% | -2.2% | -0.8% |
| 2024 | +9.8% | 1.58 | 4.4% | +20.9% | -10.1% | -1.4% |
| 2025 | +25.1% (+11.9% without 13 and 14 April) | 1.61 | 4.5% | +50.8% | -25.9% | -1.5% |
| 2026, to November | -2.4% | -0.65 | 6.2% | +10.1% | -11.2% | -1.3% |

The last three columns are sums of daily shares of equity, so they do not add up exactly to the compounded return. 41 of 65 months made money.

## Stress

Every line is a full rerun by `audit.py --stress`.

| | Return | Sharpe | Drawdown | Return from 2025 | Sharpe from 2025 |
| --- | ---: | ---: | ---: | ---: | ---: |
| **As submitted** | **+70.3%** | **1.28** | **6.4%** | **+22.1%** | **1.01** |
| Fee tripled, 0.25% a trade | +62.9% | 1.17 | 6.1% | +21.8% | 0.99 |
| Fee and slippage tripled, 0.45% a trade | +55.9% | 1.05 | 5.6% | +20.7% | 0.94 |
| Index trades at 0.50%, the rest at 0.15% | +66.1% | 1.22 | 6.0% | +21.9% | 1.00 |
| Orders 6 hours later | +89.6% | 1.46 | 7.2% | +26.7% | 1.19 |
| Orders 22 hours later | +70.5% | 1.27 | 8.9% | +21.5% | 1.00 |
| 14 other settings: 16 or 24 coins, 576 or 864 hours, a band of 5% to 20%, the other six weekdays | +59% to +83% | 0.96 to 1.45 | 5.8% to 14.2% | +19% to +30% | 0.85 to 1.31 |
| Account of 100,000 USDT | +66.9% | 1.23 | 7.0% | +20.7% | 0.95 |
| Account of 500,000 USDT | +66.7% | 1.23 | 7.0% | +21.0% | 0.96 |
| Control: the same trade reversed | -53.2% | -1.66 | 53.6% | -27.5% | -1.44 |
| Control: the index without its hedge | +96.3% | 0.54 | 47.9% | +26.6% | 0.53 |
| Control: no costs, no funding, rebalanced daily | +382.3% | 3.99 | 4.6% | +88.4% | 3.19 |

Eight of the 14 other settings earned more than the submitted one. I kept the numbers I had fixed before opening 2025.
The last control is the effect from the first table by itself. Funding hands most of it to those who are short the index.

## How the rule was chosen

**Four of about eighty.** This entry is one of four I kept from about eighty ideas, some tried before it and some after. Most were already rejected on older data.
Eleven, this one included, were run once on January 2025 to November 2026, and I dropped seven of those. So allow for luck: with no skill at all, the best of eleven
would show a Sharpe ratio of about 1.1 over these 23 months. This one shows 1.01, so that period alone proves nothing. The rest of
the case is the arithmetic in the first table, which holds whether or not I was lucky. Whether it goes on paying for the funding is the open question.

1. I first looked at the opposite trade, being short to collect the funding. All 12 versions lost on data up to 2024. That is how I found
   the long side.
2. On the same data I tried some 100 more versions. Some held the trade only after the coins had swung enough to pay for the funding. They lost
   to the cost of getting in and out. Every version that always held the trade and rebalanced with a band made money.
3. Before opening January 2025 to November 2026 I wrote down eight marks: a profit with a Sharpe ratio above 0.5, a drawdown below 12%, a profit
   with 0.25% costs, a day late, and without the best month, 10 of 12 other settings profitable with a median Sharpe ratio above 0.3, prices
   earning while the reversed trade loses, and no year below -3%. **All eight passed.** The last one was close: 2026 stood at -2.8% in that calculation.

**After that I changed the execution and the data, not the settings.** My research code filled any size at once. The Engine takes at most a tenth of a candle, and an
early run with 100,000 USDT ended with part of the index position still open. So I cut the account to 20,000 USDT and made the hedge wait for the index. With
that, larger accounts work in the backtest too, as the stress table shows, but I kept the smaller account because the contract is thin. I
also repaired the data (the missing days and the listed months of some coins), and the turnover is now price times volume instead of Binance's own figure. An
earlier run with the gaps showed +82.2%, so the repairs lowered the result.

**December 2026** came last, after every setting was fixed: **-2.0%** to the 30th. With it, 2026 is at about -4.4%, which would have missed
the -3% mark. This figure comes from the Python calculation on data of Binance's public API, not from the Engine, and is not in `result.json`, because the monthly files
were not published yet. Only repairs to the data and the audit, small code clean-ups and tests followed, and the final version gives the same figure.

## When it fails

- **When the swings are smaller than the funding.** That is 2026: prices brought 10%, funding took 11%. 2021 lost money because funding took 20% in less
  than six months.
- **When BTC moves and the coins follow only partly.** Then every hedged pair loses a little, as in the last line of the first table.
- **It leans on rare events.** On 13 April 2025 OM lost most of its value within hours. The index holds coins in the denominator,
  so it jumped, and the account gained 12.8% in a day. OM was not in the hedge that week. If it had been, the gain would have been
  smaller by OM's own loss. Without its ten best days the whole period made +26.6%.
- **A coin outside the hedge can also hurt.** If one that is in the index but not among the 20 doubles, nothing offsets the loss.
- **BTCDOMUSDT is thin.** In 2026 the median hour traded 82,000 USDT. The backtest limits an order to a tenth of the hour's volume but fills all of it at the
  first price, with 0.10% slippage. I would not trust the result for accounts much larger than this one.
- **Binance can change the index,** its coins or the contract at any time. The recovered weights notice a change only after some weeks.

This is a historical simulation, not advice.
