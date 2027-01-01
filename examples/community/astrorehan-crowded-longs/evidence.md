# Crowded Longs: evidence

The tests and details behind the [README](README.md). Nothing here changes the submitted strategy.

## Random rankings

Is it luck? Thirty random rankings with the same costs had a median return of -18.5% and a best Sharpe ratio of 0.58. From 2025
alone the best of them reached 0.91, close to the strategy's 0.94, so two years prove little. The gap over the whole period is
large, but most of that period is the data I chose the rule on, and that favors the strategy.

## Stress in full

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
| Ranked by 7-day funding instead | +82.6% | 0.82 | 21.9% | +34.7% | 0.84 |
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

## Changes after the test

The first calculation had missed one of its seven marks, a drawdown of 20.5% against a limit of 20%
([how the rule was chosen](README.md#how-the-rule-was-chosen)).

The Sharpe ratio of 0.72 and the drawdown of 20.5% in those marks come from my first, simpler calculation of 2025 and 2026, which valued the account once a day. The final version at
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

## The data

**The first command took two minutes here**, and will take longer on a slow line. Binance keeps the ratios in one small file per
coin and day, so it asks for about 161,000 files. It keeps about 420 MB in `artifacts/`, 570 MB after the backtest, and
continues where it stopped if you interrupt it. It fails if a coin's prices or funding do not match the SHA-256
in [data/symbols.csv](data/symbols.csv), and names the coins whose ratios do not. The backtest took two minutes,
the audit 40 seconds. The audit tells you whether your run equals [result.json](result.json).

**The data** is [Binance Vision](https://data.binance.vision/)'s: hourly candles, funding and ratios of USDT perpetuals, from March
2021 to November 2026. It comes under
[CC BY-NC-SA 4.0 and Binance's dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md),
which do not allow commercial use. For that reason it is downloaded and not part of this entry. The numbers in `result.json` were
calculated from it. Binance has no part in this work.

The monthly candle files of about 20 of these coins lack 26 to 28 February and 1 and 2 April 2022. The daily files have those days,
so `Prepare` adds them. For 16 months of ICP, LIT and JUP the archive has candles but no funding, and the result lacks it too.

**The list of coins** has the 248 coins that were ever among the first 36, so that the stress test can rank 36. The strategy itself
finds the first 30 every day. The list can be rebuilt with
`python examples/community/astrorehan-crowded-longs/check_symbols.py`, which ranks every contract again and took three minutes here. What is
not a coin it takes from Binance's API, and where that does not answer from [data/not-coins.txt](data/not-coins.txt). Three
contracts that would have ranked are left out: gold (PAXG, 180 days), and two coins whose tickers are not in Latin letters (80 and 49
days). With gold, the audit gives +105.1% instead of +108.8%. I did not run the other two.

## The audit

**The audit** starts from the raw price and funding files and rebuilds every ranking, order, payment and balance. It takes the
ratios as Prepare stored them, one reading a day, so it does not check that step again. It finds 30,035 of the
Engine's 30,060 trades on the same coin and day, 30,029 of them at the same price. Nearly all other differences are single lots,
rounded up in one and down in the other. The six trades at another price close coins that Binance had delisted (LUNA, FTT, TOMO,
FTM, EOS, TON). Their data has ended, so the Engine fills them inside the range of the last candle, two better and four worse than
the last price. The furthest off is LUNA, bought back at 1.04 when it last traded at 0.008. It was 35 coins, so it cost 36 USDT. In the market you would have to leave before the delisting.
