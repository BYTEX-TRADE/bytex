# Dominance Gamma: evidence

The tests and details behind the [README](README.md). Nothing here changes the submitted strategy.

## Stress in full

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
The last control is the effect from the first table of the README by itself. Funding hands most of it to those who are short the index.

## Do the weights fit?

**Do the weights fit?** The recovered weights explain 96% of the variance of the index's hourly returns in the week *after* they were
calculated. Binance publishes only today's weights. I compared once, by hand, on 31 December 2026: the overlap was 81%, with ETH 44% (published 46%), BNB
23% (14%), XRP 17% (11%) and SOL 10% (9%). TRX, 6% of the index, was missing because it was not among the 20 most traded, and BNB and XRP
stood in for it.

## Changes after the test

**After the [eight marks](README.md#how-the-rule-was-chosen) had passed I changed the execution and the data, not the settings.** My research code filled any size at once. The Engine takes at most a tenth of a candle, and an
early run with 100,000 USDT ended with part of the index position still open. So I cut the account to 20,000 USDT and made the hedge wait for the index. With
that, larger accounts work in the backtest too, as the stress table shows, but I kept the smaller account because the contract is thin. I
also repaired the data (the missing days and the listed months of some coins), and the turnover is now price times volume instead of Binance's own figure. An
earlier run with the gaps showed +82.2%, so the repairs lowered the result.

**December 2026** came last, after every setting was fixed: **-2.0%** to the 30th. With it, 2026 is at about -4.4%, which would have missed
the -3% mark. This figure comes from the Python calculation on data of Binance's public API, not from the Engine, and is not in `result.json`, because the monthly files
were not published yet. Only repairs to the data and the audit, small code clean-ups and tests followed, and the final version gives the same figure.

## The data

**The data** is [Binance Vision](https://data.binance.vision/)'s: hourly candles and funding of 345 USDT perpetuals and the hourly
index price, June 2021 to November 2026. The monthly files lack nine days, five of some coins and four of the index, and those come from the
daily files. The archive has no funding for some months of three coins. One of them, ICP, was held on 70 such days, in small size. The data is under
[CC BY-NC-SA 4.0 and Binance's dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md),
which do not allow commercial use. For that reason it is downloaded and not part of this entry. Binance has no part in this work.

**The list of coins** covers the months around every day on which a coin was among the first 24.
`python examples/community/astrorehan-dominance-gamma/check_symbols.py` ranks all 683 coin contracts of the archive again and finds the same 24 in the same order on all
1,965 days. It takes about a minute. What is not a coin it takes from Binance's API, and
where that does not answer from [data/not-coins.txt](data/not-coins.txt). **This list is what keeps other contracts out, the strategy itself does not check.** Some 250 contracts in the archive are not on a
coin by Binance's own classification. Lately many of them trade more than most coins, so with the full list they would take places in
the 20. Also left out: tokenized gold (PAXG, among the first 20 on 88 days) and three coins whose tickers are not in Latin letters (30, 10 and 5 days).

## The audit

**The audit** is a second calculation in Python that shares no code with the strategy and finds the weights by another method.
It starts from the raw files and finds **all 3,152 trades of the Engine at the same hour and price, each within 1% of the size, and the
same ending balance**. The returns, Sharpe ratios and drawdowns by period come from it. `audit.py --stress` prints the stress table, and
`audit.py --facts` prints the other figures: without April 2025, the fit of the weights, BTC, funding and volume.
