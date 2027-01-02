# Hard to Hedge

**Some futures follow an index of many coins. When an impatient order pushes one of them away from the value of its index, take the other side and wait until it is back.**

Binance lists a few perpetual futures that are not on a coin but on an index: BTCDOM (Bitcoin against twenty altcoins), DEFI (decentralised finance), ALL (every dollar contract on the exchange). BLUEBIRD had only three coins in it.
The exchange calculates the value of each index from its parts and publishes it all the time.

If a future on a single coin is 1% too dear, somebody sells it, buys the coin, and has locked in the 1%. For an index that takes an order in every part, all at once, each with its own fee. So
few people do it, and whoever wants to trade a large amount at once pays for that: the price jumps away from the index, and comes back when the hurry is over.
Not always, though. Sometimes the future was right and only first. Of all the distance that was closed, about 60% was the future coming back and about 40% was the index following it.

The strategy is the patient side of these trades. Both prices are public, so it needs no forecast of the market. It holds a position for 41 minutes in the middle case and has none most of the time.

**Read this first.** It earned money in every year, but the opportunities are getting rare: 128 trades in 2022, 51 in 2025, 12 in 2026, and none in December 2026. Binance has closed three of the five contracts.
Of the two that are left, BTCDOM had its last signal on 10 October 2025, and all 12 trades of 2026 are in ALL.
What is left is small, and I do not expect the average of the table below to go on.

| 28 August 2020 to 30 November 2026, 10,000 USDT | All days | Without 10 and 11 October 2025 |
| --- | ---: | ---: |
| **Engine, after fees, slippage and funding** | **+76.9%** | **+70.0%** |
| Sharpe ratio (365 days) | 2.19 | 2.28 |
| Largest drawdown, marked every minute | 6.1% | 6.1% |
| **The same trades at prices really paid**, 10 seconds after the signal | **+69.8%** | **+65.7%** |
| Engine, since January 2025 (Sharpe ratio 1.66) | +17.6% | +10.7% |

10 October 2025 was, by most accounts, the day with the most liquidations so far. Results that hang on such a day are worth little, so I show them without it too.

Returns and drawdowns are on the starting balance, because the size of a position never grows. The Engine prints the same drawdown as 5.33%, of the highest balance, and a Sharpe ratio of 1.84 over 252 days.
There were 490 trades on 217 days, and 69% of them won.

## Rules

| | |
| --- | --- |
| Contracts | Every perpetual future on Binance that is on an index and quoted in dollars: ALL, BLUEBIRD, BTCDOM, DEFI and FOOTBALL, including the three delisted since. I chose none |
| Gap | At the end of every minute, log(price of the future) - log(value of the index), minus its median over the 1,440 minutes before |
| Open | The gap is 1% or more. Sell when the future is too dear, buy when it is too cheap |
| Close | The gap is back at zero or beyond, or after 240 minutes. If it is still 1% or more then, a new trade follows at once |
| Size | 2,000 dollars, 20% of the starting balance. One position per contract, so at most the starting balance, even with all five |
| Orders | Market orders at the opening price of the next minute. An order gets at most a tenth of what trades in that minute, and the rest follows in the next minutes |
| Costs | 0.08% a fill: 0.05% is the fee and 0.03% slippage. Funding is included |
| Left out | Minutes without a value of the index, and minutes in which the last trade is more than five minutes old |
| Last day | Nothing opens on the day on which a contract is closed. Binance announces that in advance: [a week before](https://www.binance.com/en/support/announcement/673183dd8eea4e3cba1596dcec7565d1) for BLUEBIRD and FOOTBALL, [five days](https://www.binance.com/en-AE/support/announcement/detail/21e399dcea734230a3c181daf5407b64) for DEFI |

There is no stop: a wider gap is a better price, not a reason to leave. The limits are the small size and the 240 minutes.

It is written in C# because a JSON document cannot compare a future with a second price series that is not traded, nor take the median of 1,440 differences between the two.

## Reproduce

Needs the .NET 10 SDK, and Python 3.9 or later without packages. No account or key. From the repository root:

```sh
dotnet run -c Release --project examples/community/astrorehan-hard-to-hedge/Prepare

dotnet build -c Release examples/community/astrorehan-hard-to-hedge/Strategy -o artifacts/hard-to-hedge/plugins/hard-to-hedge

dotnet run -c Release --project src/Bytex.Cli -- --log-level Warning --plugins artifacts/hard-to-hedge/plugins backtest --config examples/community/astrorehan-hard-to-hedge/backtest.json

python examples/community/astrorehan-hard-to-hedge/audit.py

dotnet test -c Release examples/community/astrorehan-hard-to-hedge/Tests
```

The download (435 MB) takes about a minute, the backtest 20 seconds and the audit 20 seconds. `audit.py --stress` takes a minute. `prices.py` downloads another 360 MB, in about three minutes.
The Engine ends with the warning "Trading state set to Reducing". That is normal.

| Figure to check | Value |
| --- | ---: |
| Ending balance | 17,693.26105854 USDT |
| Closed positions | 490 (337 winners), none left open |
| Orders | 2,257, none rejected. 1,278 expired after a part of their size, or nothing, was filled in their minute. The rest was sent again |
| Fees and slippage | 1,566.13 USDT |
| Maximum drawdown, as the Engine prints it | 5.33% |

**The audit** is a second calculation in Python that shares no code with the strategy. It starts from the raw files and finds **all 2,253 fills of the Engine in the same minute and contract, at the same price
and size, and the same ending balance**.

**The Engine reads only the days around a signal**, listed in [data/contracts.csv](data/contracts.csv), so that it needs little memory. The audit always goes through every minute of the six years, so it would find a day
that is missing there. I also ran the Engine once on all 15 million candles, with the same result to the last digit.

The data comes from [Binance Vision](https://data.binance.vision/) under
[CC BY-NC-SA 4.0 and its dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md), which do not allow commercial use. That is why it is downloaded and not part of this entry.
Prepare checks it against SHA-256 checksums. Binance still rewrites old files now and then. Then Prepare names the contract and goes on.

Run on Engine commit `3019939` (1.0.3) with SDK 10.0.405, on Windows 11 and on Linux, with the same results. `result.json` is the Engine's report with the long tables emptied and one equity point a day.

## Are these prices real?

This is the weak point of any backtest like this one: the opening price of a minute may be gone a second later, and these are quiet contracts. So `prices.py` prices every fill again from Binance's public record of trades.
The order arrives some seconds after the signal and gets only half of each trade in which somebody else bought (or sold), until its size is done.

| Order arrives after the minute's end | Return | Sharpe | Drawdown | Since 2025 |
| --- | ---: | ---: | ---: | ---: |
| 1 second | +79.7% | 2.29 | 6.2% | +17.3% |
| 3 seconds | +77.9% | 2.23 | 6.2% | +17.4% |
| **10 seconds** | +69.8% | 2.24 | 6.3% | +13.1% |
| 30 seconds | +61.8% | 2.13 | 6.2% | +11.3% |
| 60 seconds | +57.5% | 2.09 | 7.1% | +8.6% |
| 300 seconds | +46.3% | 1.55 | 6.8% | -1.5% |
| Engine, candles with the costs above | +76.9% | 2.19 | 6.1% | +17.6% |

**It does not need speed, but it needs to be there.** Over all years, almost three quarters of the profit is still there after a minute. Since 2025 it is only half, and after five minutes nothing (-1.5%).

## Year by year

| | Engine | Sharpe | Drawdown | Trades |
| --- | ---: | ---: | ---: | ---: |
| 2020, from 28 August | +8.1% | 4.23 | 1.4% | 31 on 14 days |
| 2021 | +16.7% | 2.39 | 6.1% | 105 on 35 days |
| 2022 | +11.4% | 2.13 | 5.8% | 128 on 55 days |
| 2023 | +14.1% | 2.68 | 5.7% | 124 on 52 days |
| 2024 | +9.1% | 1.87 | 1.6% | 39 on 24 days |
| 2025 | +16.3% | 2.14 | 1.8% | 51 on 27 days |
| 2026, to November | +1.3% | 1.54 | 0.8% | 12 on 10 days |

| Contract | Traded | Trades | Won | Profit in USDT | Worst trade | Best trade |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| ALL | since August 2025 | 41 | 78% | +710 | -140 | +393 |
| BLUEBIRD | November 2022 to March 2024 | 12 | 75% | +221 | -100 | +102 |
| BTCDOM | since June 2021 | 89 | 89% | +2659 | -39 | +179 |
| DEFI | August 2020 to August 2025 | 160 | 62% | +2816 | -368 | +355 |
| FOOTBALL | September 2022 to March 2024 | 188 | 62% | +1287 | -125 | +119 |

Without the best contract +49%, without the ten best trades +54%, without the ten best days +44%.

## Stress

Every line is a full recalculation by `audit.py --stress`.

| | Return | Sharpe | Drawdown | Since 2025 | Trades |
| --- | ---: | ---: | ---: | ---: | ---: |
| **As submitted** | +76.9% | 2.19 | 6.1% | +17.6% | 490 |
| Fee tripled | +57.4% | 1.78 | 6.2% | +15.1% | 490 |
| Fee and slippage doubled | +61.3% | 1.87 | 6.1% | +15.6% | 490 |
| Fee and slippage tripled | +45.6% | 1.48 | 7.2% | +13.6% | 490 |
| Every order a minute later, with the same slippage on top | +54.0% | 1.81 | 7.1% | +10.5% | 480 |
| Every order five minutes later, with the same slippage on top | +39.4% | 1.47 | 7.4% | +1.1% | 454 |
| Entry at 0.8% | +92.6% | 2.48 | 6.9% | +21.6% | 742 |
| Entry at 1.2% | +69.6% | 2.20 | 6.8% | +16.5% | 336 |
| Entry at 1.5% | +62.8% | 2.18 | 7.7% | +14.5% | 232 |
| Median of 19 hours | +73.0% | 2.23 | 6.1% | +16.6% | 492 |
| Median of 29 hours | +75.2% | 2.16 | 6.1% | +17.7% | 493 |
| At most 1 hour | +61.1% | 1.86 | 6.1% | +16.0% | 699 |
| At most 192 minutes | +75.1% | 2.16 | 6.1% | +17.4% | 507 |
| At most 288 minutes | +78.2% | 2.22 | 6.1% | +18.1% | 479 |
| At most 12 hours | +76.8% | 2.17 | 6.1% | +17.9% | 458 |
| Every fill halfway between the opening and the worst price of its minute, fee only | +28.7% | 1.12 | 9.3% | +6.4% | 490 |
| Control: the trade reversed | -108.3% | -2.67 | 108.4% | -21.6% | 490 |

## How the rule was chosen

**One of about 150.** This is one of five entries I kept from about 150 ideas. Most were already rejected on older data. Twenty, this one included, got one run on data I had held back, and I dropped most of those. So allow for
luck: with no skill at all, the best of twenty would show a t-statistic of about 1.9 there. This one showed 4.3,
measured as I had planned it, on the average trade of each day. Measured on the profit of each day, which is what an account sees, it is only 2.4, because 10 October 2025 was so much larger than all other days.
Without that day and the next it is 3.7.

1. I wrote the rule down before looking at any price, and chose 1% from the number of signals alone. On data up to 2024 it passed in the first version. I then checked it with real trades, a control and seven other settings,
   all of which made money, and changed nothing.
2. I wrote eight marks down, then opened January 2025 to November 2026 **once**. It passed all eight:

| Mark, after 0.16% cost a trade, at the first real trade 2 seconds after the signal; t-statistics of the daily averages | Result |
| --- | --- |
| Average of all trades above zero, t-statistic above 2.5 | +1.33%, t 4.3 (70 trades on 37 days) |
| Without 10 and 11 October 2025, t before costs above 2 | +1.03%, t 4.8 |
| With three times the cost | +1.01% |
| Without the three best trades | +0.84% |
| ALL by itself, listed in August 2025 and never looked at before, t before costs above 2 | +0.79%, t 4.2 (41 trades) |
| Better than minutes of the same contract with the same move but no gap, t above 2 | t 4.2 |
| A minute later | +0.60% |
| 2026 by itself | +0.63% (12 trades) |

The size of the order is ignored here, and ETHBTC is included (see 3). So the averages are a little higher than in the tables above.

3. That test included a sixth contract, ETHBTC. I left it out of the entry because its profit is paid in Bitcoin and it is a pair, not an index. It made 9 trades in six years, with a profit, so this costs a little.
4. The size of 20%, the costs in the Engine and the rule for the last day were fixed before the first run in the Engine.

**December 2026** I opened after the code was fixed. There was no signal.

## When it fails

- **When there is nothing to do.** In 2026 there were 12 trades. If the two contracts that are left get better market makers, there will be none.
- **When the index itself is wrong or late.** The strategy trusts the value the exchange publishes. On 12 July 2022 that was missing for 39 minutes. In the monthly files, 13 whole days of a contract are missing too, between July 2022 and June 2026. The strategy opens nothing then.
- **When the market runs on.** The position is not hedged. While it waits for the gap to close, it also carries the risk of the index. The worst trade, in DEFI, lost 368 USDT, 3.7% of the account.
- **When the gap is news.** If the future moves first and the index follows, the gap closes without a profit. This is the normal way to lose: in almost nine of ten losing trades the gap did close in time. It happened most in DEFI and FOOTBALL.
- **In the next crash, for practical reasons.** The best day was 10 October 2025, when exchanges were slow and refused orders. The backtest assumes that the order arrives.
- **With a large account.** Positions of 5,000 dollars in an account of 25,000 return +75.4%, and of 20,000 in one of 100,000 +62.7%. But these are quiet contracts, and a backtest does not know how the others react to a larger order.

It is related to my entry [Thin Book](https://github.com/BYTEX-TRADE/bytex/pull/6969), which trades two futures on the same coin against each other. Here there is one leg, the fair price is a calculated index, and
no contract is in both. The daily results have a correlation of 0.49, or 0.08 without 10 and 11 October 2025, when both earned a lot.

It is a backtest, not a trading bot: it orders the opening price of the next minute, which the Engine's live adapters do not accept, and it does not restore open positions after a restart.

This is a historical simulation, not advice.
