# Thin Book

**When forced selling hits the thin one of two futures on the same coin, buy it, sell the other, and wait until they meet.**

Binance and Bybit list two perpetual futures on many coins. One uses dollars (USDT) as collateral, the other the coin itself.
Both follow the same price, but in the typical pair the second trades less than a tenth as much. Whoever is long with the coin as collateral loses twice when the coin falls: on
the position and on the collateral. So in a crash these accounts are liquidated early, by market orders, into a thin order book. The coin-margined
contract drops further than its twin, and minutes later it is back.

On 10 October 2025 at 21:22 UTC, for example, AVAX cost 7.21 dollars in Binance's coin-margined contract and 11.73 in the dollar-margined one. Twelve minutes later it was
18.58 and 19.40.

The strategy trades that gap. It owns as many dollars of one contract as it sells of the other, so it does not need the coin to rise or fall, only
the two prices to meet. It makes no forecast and has no position most of the time.

**Read this first.** One evening, 10 October 2025, made more than half of the profit. It was, by most accounts, the largest wave of liquidations so far, and how much a backtest earns in it
depends on which trades happened to find a free place. I therefore show every result with and without that day and the next. I would plan with the second column.

**The largest check came last.** The unchanged rule also works on contracts it was not written for, Binance's [futures with a settlement date](#futures-with-a-settlement-date): 1,230 trades on 374 days, a profit in
every year, and hardly any of it from that evening. That is at the prices really paid there. At the cost per fill I use for the strategy it would have lost. They are not part of the strategy or of any other number here.

**It is a backtest, not a trading bot.** It orders the opening price of the next minute, and the Engine's live adapters do not accept such orders. It also does not restore open trades after a restart.

| 1 September 2020 to 30 November 2026, 20,000 USDT | All days | Without 10 and 11 October 2025 |
| --- | ---: | ---: |
| **Engine, after fees, slippage and funding** | **+71.1%** | **+31.6%** |
| Sharpe ratio (365 days) | 0.71 | 1.19 |
| Largest drawdown, marked every minute | 10.3% | 2.5% |
| **The same trades at prices really paid**, 10 seconds after the signal | **+89.1%** | **+49.1%** |
| Sharpe ratio | 0.91 | 1.93 |
| Largest drawdown | 8.8% | 2.3% |
| Engine, since January 2025 | +41.6% | +2.1% |
| At prices really paid, since January 2025 | +44.8% | +4.8% |

All figures come from the audit described below, which repeats the Engine's fills exactly and marks open trades every minute. Returns and drawdowns are on the
starting balance, because the size of a trade never grows. The Engine prints the same drawdown as 7.83%, of the highest balance, and a Sharpe ratio of 0.62 over 252 days.

There were 734 trades on 191 days. 68% of them won, and 46 of 53 coins made money. Both legs of ten trades add up to the starting balance.

## Rules

| | |
| --- | --- |
| Pairs | Every coin with both contracts on the same exchange: 50 on Binance and 28 on Bybit, including those delisted since. I chose none. All but one of the Bybit pairs had a signal |
| Gap | At the end of every minute, log(coin-margined price) - log(dollar-margined price), minus its median over the 1,440 minutes before |
| Open | The gap is larger than 1.5% either way, and the coin-margined contract traded at least 20,000 dollars in that minute. Buy the cheap contract, sell the dear one |
| Size | 1,000 dollars in each leg, 5% of the starting balance. At most ten trades at a time on both exchanges together. The widest gaps come first |
| Close | The gap is back at zero or beyond, or after 24 hours |
| Orders | Market orders at the opening price of the next minute. A leg gets at most a tenth of what trades in that minute, and the rest follows in the next minutes |
| Bybit | Its candles open at the last price of the minute before, so there a fill has the price of the signal. That is too good, and the higher cost makes up for it |
| Costs | Binance 0.32% and Bybit 0.70% a fill, four fills a trade. Of that 0.05% on Binance and 0.055% on Bybit are fees, and the rest is slippage ([measured](#are-these-prices-real)). Funding is included |
| New contracts | A pair needs 1,200 known minutes, so its first 20 hours are skipped |

There is no stop on a single trade: a wider gap is a better price, not a reason to leave. The limits are the small size, the ten places and the 24 hours.

Two days on Binance are switched off in `skipDays`. **19 May 2021** would have been the second best day by far (+19.5 points). Many users could not reach Binance then, and its archive lacks
the trades of many coins for those hours, so I could not check these prices. On **4 September 2024** trading in Binance's MATIC contracts ended, and a trade opened
in the last minutes could not be closed again. The trade itself is worth nearly nothing, but it would keep one
of the ten places for good. With it the return is the same and the drawdown 8.7%.

It is written in C# because a JSON document cannot rank 77 pairs on two exchanges against each other, nor keep the state of ten two-legged trades.

## Reproduce

Needs the .NET 10 SDK, and Python 3.9 or later without packages. No account or key. From the repository root:

```sh
dotnet run -c Release --project examples/community/astrorehan-thin-book/Prepare

dotnet build -c Release examples/community/astrorehan-thin-book/Strategy -o artifacts/thin-book/plugins/thin-book

dotnet run -c Release --project src/Bytex.Cli -- --log-level Warning --plugins artifacts/thin-book/plugins backtest --config examples/community/astrorehan-thin-book/backtest.json

python examples/community/astrorehan-thin-book/audit.py

dotnet test -c Release examples/community/astrorehan-thin-book/Tests
```

The download takes about two minutes, the backtest two minutes (nine on a slower drive of the same computer) and the audit ten seconds. Together they need 1 GB in `artifacts/`. Prepare fails if the data of a pair does not match the SHA-256 in
[data/days.csv](data/days.csv).

| Figure to check | Value |
| --- | ---: |
| Ending balance | 34,216.24858083 USDT |
| Closed positions | 1,465 (751 winners), none left open |
| Orders | 16,947, none rejected. 14,040 expired, most because nothing traded in their minute, and were sent again. 11,085 of these belong to [one leg](#when-it-fails) |
| Fees and slippage | 12,117.23 USDT |
| Maximum drawdown, as the Engine prints it | 7.83% |

**If the APIs do not answer in your country,** add `-- --binance-only` to the Prepare command, use `backtest-binance.json`, and add `--binance-only` to the audit. That needs
only Binance's public archive. The run ends with 31,563.96517381 USDT (+57.8%). It lacks the coin-margined funding before July 2022, which the archive does not have and which came to 29 USDT.

**The audit** is a second calculation in Python that shares no code with the strategy. It starts from the raw candles and finds **all 3,904 fills of the Engine in the same minute and
contract, at the same price and size, and the same ending balance**. The tables here come from it: `audit.py` and `audit.py --stress`. On Linux (GitHub Actions) the Binance-only run and its audit gave the same result to the last digit.
The full run was not possible there, because the APIs refuse that network.

**The data** is one-minute candles and funding of 77 pairs on 1,812 coin-days: the days with a signal, the day before for the median, and the day after. Reading all
days would take six gigabytes. `scan.py` does that. It took 23 minutes and found 627 days with a signal, all of them listed. Binance's files are from [Binance Vision](https://data.binance.vision/) under
[CC BY-NC-SA 4.0 and its dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md), which do not allow commercial use. Old funding rates and all
of Bybit's data come from the public APIs. That is why the data is downloaded and not part of this entry. Neither exchange has a part in this work.

**Both contracts are booked in dollars.** A coin-margined contract over N dollars pays N x (1/entry - 1/exit) coins, which is N x (exit/entry - 1) dollars when it is exchanged on closing. That is
the same as a dollar-margined one of the same size. The collateral itself is another matter, see [below](#when-it-fails).

Run on Engine commit `3019939` (1.0.3), Windows 11, SDK 10.0.405. `result.json` is the Engine's report with the long tables emptied and one equity point a day.

## Are these prices real?

This is the weak point of any backtest like this one. In a crash the opening price of a minute may be gone a second later. So I did not trust the candles, and compared every
fill with the exchanges' public record of trades. `prices.py` takes each of the 3,904 orders, waits some seconds, and lets it pay what the next buyers (or sellers) paid until
1,000 dollars are done. Only the fee is added.

| Order arrives after the minute's end | Return | Without 10 and 11 October 2025 | Sharpe without them |
| --- | ---: | ---: | ---: |
| 1 second | +100.2% | +60.5% | 1.78 |
| 3 seconds | +99.6% | +59.6% | 1.65 |
| **10 seconds** | **+89.1%** | **+49.1%** | **1.93** |
| 30 seconds | +83.1% | +42.3% | 1.84 |
| 60 seconds | +75.1% | +33.6% | 2.14 |
| Engine, candles with the costs above | +71.1% | +31.6% | 1.19 |

At ten seconds a fill is on average 0.22% worse than the candle's open on Binance and 0.23% on Bybit. The costs in the Engine come from the same comparison on my research trades, where it was 0.26%
and 0.64%. I left them at the higher values. For 62 fills no trade followed within ten minutes, and they keep the Engine's price and costs. The comparison reads
several gigabytes in about twelve minutes.

The Engine fills an ordinary market order from the minute that has just ended, usually halfway between its close and its worst price. In such minutes that is far from what people paid. That is why the
orders ask for the next opening price and pay the measured slippage as a cost. As a harsher test, `audit.py --stress` also books every fill halfway between the next minute's opening and worst price. Then the same trades lose 21%
(-44% without the two days).

## A third exchange

After this entry was finished I tried the same rule on OKX, where I had never looked at these contracts. I wrote six marks down first, then opened the data once:

1. at least 40 trades on at least 15 days,
2. more than 0.5% a trade after fees, with a t-statistic above 2 (trades of one day counted as one cluster),
3. a profit with a minute's delay, and with 0.1% more cost a fill,
4. a profit without the best day, and without the best coin,
5. a profit without 10 and 11 October 2025,
6. a profit in at least eight of ten neighbouring settings.

**All six passed.** No setting was changed for OKX. `okx.py` repeats the first five with the signal and order code of `audit.py`. The sixth (ten of ten) is from my notes.

| October 2021 to November 2026, trades really made on OKX, fee included | All days | Without 10 and 11 October 2025 |
| --- | ---: | ---: |
| 1 second after the signal | +11.8% | +3.1% |
| **10 seconds** | **+10.6%** | **+3.1%** |
| 60 seconds | +12.5% | +3.1% |
| 10 seconds, 0.1% more cost a fill | +8.4% | +1.7% |
| Sharpe ratio, 10 seconds | 0.61 | 0.86 |
| Largest drawdown, 10 seconds | 2.6% | 1.6% |

It made 110 trades on 22 days, won 78% of them, and earned 1.9% of a leg each time. 16 of 21 coins made money. The t-statistic is 3.0.

**It supports the idea, but not that this still happens often.** The last three months of 2021 brought +1.7% and 2022 +1.6%. 2023 and 2024 lost 0.1% together, in 16 trades. In 2025 only 10 October had signals, and in 2026 no day
had one. Counted by days and not by trades, one evening outweighs all others, and the t-statistic of the 22 daily totals is only 1.4. That is why OKX is not part of the strategy. The result of the strategy above does not contain it.

Limits of this check: funding is left out. 3 of the 531 fills found no trade on their side within ten minutes and keep the candle's opening price. OKX's files begin in October 2021, and for contracts it has delisted the candles begin in September 2023, so these are missing before. I searched
all 35 pairs with files in every minute, but the script only reads the days I found. OKX's oldest files list every trade for the buyer and the seller, and there I took a rising price for a buyer. The marks were judged
with my research code, which does not split large orders. It gave +10.1% where this script gives +10.6%. From an empty folder the script takes four minutes.

## Futures with a settlement date

Binance also lists coin-margined futures that end on a fixed Friday. They share the collateral and the liquidations of the perpetuals above, and their books are emptier still. But their distance to the perpetual has a
reason, the market's view of the next months, and it does not have to come back. So this was a real question, and I had not looked at their prices. On 1 January 2027, with this entry published, I wrote the same six marks down
(the best coin and the ten neighbours included) and opened all years at once. The dated contract takes the place of the coin-margined perpetual. One thing was added: no trade opens in the last 25 hours of a contract.

**All six passed.** `dated.py` repeats the first five. The sixth (ten of ten) is from my notes, and was counted at opening prices with the fee alone.

| September 2020 to November 2026, prices really paid, fee included | Return | Without 10 and 11 October 2025 | Sharpe without them | Drawdown |
| --- | ---: | ---: | ---: | ---: |
| 1 second after the signal | +47.8% | +45.2% | 3.65 | 4.0% |
| **10 seconds** | **+41.9%** | **+39.8%** | **3.43** | **4.0%** |
| 60 seconds | +33.9% | +32.5% | 3.38 | 4.3% |
| 10 seconds, 0.1% more cost a fill | +17.4% | +15.7% | 1.69 | 4.5% |
| Candles, 0.1% a fill for fee and slippage | +41.8% | +39.2% | 3.09 | 4.0% |
| Candles, 0.2% a fill | +17.2% | +15.0% | 1.44 | 4.9% |
| Candles, 0.3% a fill | -7.3% | -9.2% | -0.96 | 16.8% |

It made 1,230 trades on 374 days, won 73% of them, and earned 0.68% of a leg each time. The t-statistic, trades of one day counted as one cluster, is 11.1. 12 of 14 coins made money, and without the best one (BNB) the return is +31.0%.

| At 10 seconds | 2020 | 2021 | 2022 | 2023 | 2024 | 2025 | 2026 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Return | +2.4% | +17.5% | +1.5% | +3.3% | +11.5% | +5.2% | +0.4% |
| Trades | 111 | 707 | 53 | 61 | 198 | 86 | 14 |

**How separate is this evidence?** Not fully. The exchange and the coins are the same, and 604 of the trades fell on one of 97 days on which the strategy traded too. The other 626, on 277 days on which it did nothing, made +14.7% with the
candles at 0.1% a fill, against +27.1% for the first group. The rule was also chosen on the same years. It is a test on other contracts, not on later ones.

**It does not show that much is left.** An average trade earns 1.1% before costs, so at 0.3% a fill there is no profit, and the strategy above is charged 0.32% on Binance, where it trades in crashes. In 2026 there were 14 trades. Since September 2025 Binance has such futures on
five coins only. December 2026 made +0.4% to the 30th, with 6 trades on one day (from my notes, not in the script).

```sh
python examples/community/astrorehan-thin-book/dated.py             # candles, about three minutes with the download
python examples/community/astrorehan-thin-book/dated.py --trades    # prices really paid, about half an hour and several gigabytes
```

The count of days shared with the strategy needs the files of `Prepare`.

Limits: 551 of 10,722 fills found no trade on their side within ten minutes and keep the candle's opening price. If they pay 0.5% more, the return is +41.5%. 19 May 2021 is left out as above. I searched all days of all 227 contracts in the archive, but the script only reads
the 190 contracts with a signal, on the days around it, and checks the candles against SHA-256 checksums. The marks were judged with my research code, which began on 20 August 2020 and counted 1,233 trades and +42.2%.

## Year by year

| | Engine | Sharpe | Drawdown | Trades | At prices really paid |
| --- | ---: | ---: | ---: | ---: | ---: |
| 2020, from September | +3.0% | 3.01 | 0.6% | 53 on 23 days | +6.3% |
| 2021 | +9.9% | 2.53 | 2.2% | 208 on 53 days | +14.2% |
| 2022 | +13.6% | 1.45 | 2.5% | 207 on 45 days | +16.1% |
| 2023 | +1.5% | 1.55 | 1.5% | 52 on 16 days | +2.8% |
| 2024 | +1.5% | 0.78 | 1.8% | 85 on 22 days | +4.9% |
| 2025 | +39.7% (+0.2% without 10 and 11 October) | 1.03 | 9.7% | 99 on 14 days | +41.8% |
| 2026, to November | +1.8% | 1.56 | 1.0% | 30 on 18 days | +3.0% |

No year lost money, but quiet years bring little.

## Stress

Every line is a full recalculation by `audit.py --stress`.

| | Return | Without 10 and 11 Oct. 2025 | Sharpe without them | Since 2025, without them |
| --- | ---: | ---: | ---: | ---: |
| **As submitted** | **+71.1%** | **+31.6%** | **1.19** | **+2.1%** |
| Fee tripled | +56.1% | +18.0% | 0.83 | +0.9% |
| Fee and slippage 1.5 times | +40.8% | +4.6% | 0.27 | -0.9% |
| Fee and slippage doubled | +10.5% | -22.3% | -1.76 | -3.9% |
| Every order a full minute later, with the same slippage on top | +23.4% | -2.3% | -0.25 | -1.0% |
| Entry at 1.2% / 1.8% | +65.3% / +77.8% | +24.0% / +39.0% | 0.88 / 1.40 | -0.4% / +3.5% |
| Seven other settings: median of 19 hours, earlier and later closing, 12 and 48 hours, 16,000 and 24,000 dollars | +60.6% to +72.8% | +30.5% to +34.7% | 1.09 to 1.36 | +1.6% to +3.6% |
| 5 / 20 places | +58.3% / +78.4% | +31.9% / +35.5% | 1.19 / 1.29 | +2.1% / +5.1% |
| Binance only / Bybit only | +58.0% / +15.3% | +29.0% / +4.6% | 1.62 / 0.36 | +1.6% / +2.7% |
| Account of 100,000 USDT, legs of 5,000 | +47.5% | +27.5% | 1.17 | +1.1% |
| With 19 May 2021 | +90.6% | +51.0% | 0.91 | +2.1% |
| Every fill halfway between the opening and the worst price of its minute, fee only | -21.0% | -44.3% | -0.94 | -0.9% |
| Control: the trade reversed | -192.3% | -139.3% | -1.96 | -13.9% |

Without the best coin (AVAX) +60.1%, without the ten best trades +41.2%, without the ten best days +10.2%.

**The edge is as large as it is fast.** The two lines with more slippage show where it ends. The line with a minute's delay pays the slippage of an urgent order although the rush is over. The
table of real prices shows the same delay without that.

## How the rule was chosen

**Four of about eighty.** This entry is one of four I kept from about eighty ideas, some tried before it and some after. Most were already rejected on older data.
Eleven, this one included, were run once on January 2025 to November 2026, and I dropped seven of those. So allow for luck: with no skill at all, the best of eleven
would show a Sharpe ratio of about 1.1 over these 23 months. This one failed two of its ten marks there and I still kept it, so
the tests on Bybit, on OKX and on the dated futures, each with marks written down first, say more than that period does.

1. I looked at 67 variants on Binance up to 2024: resting limit orders (they lost: they were filled mostly when the real price was falling through them), and market orders with different gaps, medians and exits.
   All 24 in the last group made money. I kept the first value I had tried for each setting, which was not the best one.
2. I wrote the rule and ten marks down, then opened January 2025 to November 2026 on Binance once. **Eight passed, two failed.** The signals fell on only 10 days, not the 15 I wanted, and the drawdown was 27%
   instead of less than 15%, all of it on 10 October 2025. Each leg was 10% of the balance then.
3. So I wrote down a second test, on Bybit, where I had not looked: the same rule, six marks, all priced at real trades. **All six passed.** Bybit's candles turned out to open at the previous minute's close, so they
   had shown a profit in every trade. I threw that calculation away, used real trades, and set Bybit's cost in the Engine from them.
4. **After seeing the 27% I halved the legs to 5%.** I chose that value before the Bybit test and tried no other. The switched-off days, the 1,200 minutes and completing a part-filled leg were added when I built
   this version, before its first result.

5. On 1 January 2027, with the entry published and nothing in it changed, I ran the third test, on [OKX](#a-third-exchange), and the fourth, on [futures with a settlement date](#futures-with-a-settlement-date).

**December 2026** I opened after the rule and the code were fixed: **-0.2%** to the 30th, 14 trades. This comes from the Python calculation on daily files and API data. It is not in `result.json`, and you cannot repeat it with the files here, because Binance had not published the monthly files yet. Neither
can you repeat the research above. I report it from my notes.

## When it fails

- **In quiet years.** Signals came on 23 to 53 days a year up to 2022 and on 14 to 22 since. If the coin-margined contracts go on losing users, or more people trade the gap, little is left.
- **In the next crash, for practical reasons.** The profit comes from the hours in which exchanges are slow, refuse orders or go down. The backtest assumes that both orders arrive.
- **When the exchange takes one leg away.** In a crash exchanges close winning positions to cover bankrupt ones (auto-deleveraging). Then the other leg stands alone.
- **When one leg closes and the other cannot.** Then the strategy holds a plain bet on the coin. In 91 trades one leg was ahead of the other for more than two minutes. The worst case: in November 2020 nobody traded
  Binance's coin-margined BCH contract for two weeks, and a long position of 1,000 dollars stayed open for 16 days. It gained 318 USDT because BCH rose. It could as well have lost that.
- **The gap can widen first.** The drawdown of 10% comes from ten open trades on 10 October 2025.
- **The coin-margined leg needs collateral.** In the coin itself, the collateral falls with the market. It has to be small, or hedged, or the account has to accept dollars for both contracts. The backtest books everything in
  dollars and leaves this out.
- **It is for a small account.** With legs of 5,000 dollars the return falls by a third.

This is a historical simulation, not advice.
