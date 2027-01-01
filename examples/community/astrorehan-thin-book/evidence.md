# Thin Book: evidence

The tests behind the [README](README.md). Nothing here changes the submitted strategy.

## Stress in full

Every line is a full recalculation by `audit.py --stress`.

| | Return | Without 10 and 11 Oct. 2025 | Sharpe without them | Since 2025, without them |
| --- | ---: | ---: | ---: | ---: |
| **As submitted** | **+71.3%** | **+31.8%** | **1.20** | **+2.3%** |
| Fee tripled | +56.3% | +18.3% | 0.85 | +1.1% |
| Fee and slippage 1.5 times | +41.1% | +4.9% | 0.29 | -0.6% |
| Fee and slippage doubled | +10.9% | -21.9% | -1.73 | -3.5% |
| Every order a full minute later, with the same slippage on top | +23.6% | -2.1% | -0.23 | -0.8% |
| Entry at 1.2% / 1.8% | +65.6% / +78.0% | +24.3% / +39.2% | 0.89 / 1.41 | -0.1% / +3.7% |
| Seven other settings: median of 19 hours, earlier and later closing, 12 and 48 hours, 16,000 and 24,000 dollars | +60.8% to +73.0% | +30.7% to +34.9% | 1.10 to 1.37 | +1.9% to +3.8% |
| 5 / 20 places | +58.5% / +78.6% | +32.1% / +35.8% | 1.20 / 1.29 | +2.3% / +5.3% |
| Binance only / Bybit only | +58.2% / +15.3% | +29.2% / +4.6% | 1.64 / 0.36 | +1.9% / +2.7% |
| Account of 100,000 USDT, legs of 5,000 | +47.7% | +27.8% | 1.18 | +1.3% |
| With 19 May 2021 | +90.8% | +51.2% | 0.91 | +2.3% |
| Every fill halfway between the opening and the worst price of its minute, fee only | -20.8% | -44.1% | -0.93 | -0.7% |
| Control: the trade reversed | -192.1% | -139.1% | -1.96 | -13.7% |

## How the prices were checked

This is the weak point of any backtest like this one. In a crash the opening price of a minute may be gone a second later. So I did not trust the candles, and compared every
fill with the exchanges' public record of trades. `prices.py` takes each of the 3,891 orders, waits some seconds, and lets it pay what the next buyers (or sellers) paid until
1,000 dollars are done. Only the fee is added.

At ten seconds a fill is on average 0.23% worse than the candle's open on Binance and 0.23% on Bybit. The costs in the Engine come from the same comparison on my research trades, where it was 0.26%
and 0.64%. I left them at the higher values. For 62 fills no trade followed within ten minutes, and they keep the Engine's price and costs. The comparison reads
several gigabytes in about twelve minutes.

The Engine fills an ordinary market order from the minute that has just ended, usually halfway between its close and its worst price. In such minutes that is far from what people paid. That is why the
orders ask for the next opening price and pay the measured slippage as a cost. As a harsher test, `audit.py --stress` also books every fill halfway between the next minute's opening and worst price. Then the same trades lose 21%
(-44% without the two days).

## The two days that are switched off

Two days on Binance are switched off in `skipDays`. **19 May 2021** would have been the second best day by far (+19.5 points). Many users could not reach Binance then, and its archive lacks
the trades of many coins for those hours, so I could not check these prices. On **4 September 2024** trading in Binance's MATIC contracts ended, and a trade opened
in the last minutes could not be closed again. The trade itself is worth nearly nothing, but it would keep one
of the ten places for good. With it the return is the same and the drawdown 8.5%.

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
had one. Counted by days and not by trades, one evening outweighs all others, and the t-statistic of the 22 daily totals is only 1.4. That is why OKX is not part of the strategy. The result of the strategy does not contain it.

Limits of this check: funding is left out. 3 of the 531 fills found no trade on their side within ten minutes and keep the candle's opening price. OKX's files begin in October 2021, and for contracts it has delisted the candles begin in September 2023, so these are missing before. I searched
all 35 pairs with files in every minute, but the script only reads the days I found. OKX's oldest files list every trade for the buyer and the seller, and there I took a rising price for a buyer. The marks were judged
with my research code, which does not split large orders. It gave +10.1% where this script gives +10.6%. From an empty folder the script takes four minutes.

## Futures with a settlement date

Binance also lists coin-margined futures that end on a fixed Friday. They share the collateral and the liquidations of the perpetuals in the strategy, and their books are emptier still. But their distance to the perpetual has a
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

**It does not show that much is left.** An average trade earns 1.1% before costs, so at 0.3% a fill there is no profit, and the strategy is charged 0.32% on Binance, where it trades in crashes. In 2026 there were 14 trades. Since September 2025 Binance has such futures on
five coins only. December 2026 made +0.4% to the 30th, with 6 trades on one day (from my notes, not in the script).

```sh
python examples/community/astrorehan-thin-book/dated.py             # candles, about three minutes with the download
python examples/community/astrorehan-thin-book/dated.py --trades    # prices really paid, about half an hour and several gigabytes
```

The count of days shared with the strategy needs the files of `Prepare`.

Limits: 551 of 10,722 fills found no trade on their side within ten minutes and keep the candle's opening price. If they pay 0.5% more, the return is +41.5%. 19 May 2021 is left out here too. I searched all days of all 227 contracts in the archive, but the script only reads
the 190 contracts with a signal, on the days around it, and checks the candles against SHA-256 checksums. The marks were judged with my research code, which began on 20 August 2020 and counted 1,233 trades and +42.2%.

## December 2026

**December 2026** I opened after the rule and the code were fixed: **-0.2%** to the 30th, 14 trades. This comes from the Python calculation on daily files and API data. It is not in `result.json`, and you cannot repeat it with the files here, because Binance had not published the monthly files yet. Neither
can you repeat the research on data up to 2024. I report it from my notes.

## The data

**The data** is one-minute candles and funding of 77 pairs on 1,812 coin-days: the days with a signal, the day before for the median, and the day after. Reading all
days would take six gigabytes. `scan.py` does that. It took 23 minutes and found 627 days with a signal, all of them listed. That was before Binance corrected 29 January 2025 ([README](README.md#reproduce)). A few
other days still have minutes in which the archive shows no trade in the dollar-margined contract. 10 of the 731 trades opened when it had stood still for three minutes or more, and they lost 15 USDT together. Binance's files are from [Binance Vision](https://data.binance.vision/) under
[CC BY-NC-SA 4.0 and its dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md), which do not allow commercial use. Old funding rates and all
of Bybit's data come from the public APIs. That is why the data is downloaded and not part of this entry. Neither exchange has a part in this work.

**Both contracts are booked in dollars.** A coin-margined contract over N dollars pays N x (1/entry - 1/exit) coins, which is N x (exit/entry - 1) dollars when it is exchanged on closing. That is
the same as a dollar-margined one of the same size. The collateral itself is another matter, see [the README](README.md#when-it-fails).
