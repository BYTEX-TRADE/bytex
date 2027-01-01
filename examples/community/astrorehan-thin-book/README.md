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

**It is a backtest, not a trading bot.** It orders the opening price of the next minute, and the Engine's live adapters do not accept such orders. It also does not restore open trades after a restart.

| 1 September 2020 to 30 November 2026, 20,000 USDT | All days | Without 10 and 11 October 2025 |
| --- | ---: | ---: |
| **Engine, after fees, slippage and funding** | **+71.3%** | **+31.8%** |
| Sharpe ratio (365 days) | 0.71 | 1.20 |
| Largest drawdown, marked every minute | 10.1% | 2.5% |
| **The same trades at prices really paid**, 10 seconds after the signal | **+89.1%** | **+49.1%** |
| Sharpe ratio | 0.91 | 1.93 |
| Largest drawdown | 8.8% | 2.3% |
| Engine, since January 2025 | +41.8% | +2.3% |
| At prices really paid, since January 2025 | +44.8% | +4.8% |

All figures come from the audit described below, which repeats the Engine's fills exactly and marks open trades every minute. Returns and drawdowns are on the
starting balance, because the size of a trade never grows. The Engine prints the same drawdown as 7.67%, of the highest balance, and a Sharpe ratio of 0.62 over 252 days.

There were 731 trades on 190 days. 69% of them won, and 46 of 53 coins made money. Both legs of ten trades add up to the starting balance.

This page has what you need to understand, run and judge the strategy. [evidence.md](evidence.md) has every further test in full.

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

Two days on Binance are switched off in `skipDays` ([why](evidence.md#the-two-days-that-are-switched-off)). One of them, 19 May 2021, would have added 19.5 points, but its prices could not be checked.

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

The download takes about two minutes, the backtest two minutes (nine on a slower drive of the same computer) and the audit ten seconds. Together they need 1 GB in `artifacts/`. Prepare checks each pair against the SHA-256 in
[data/days.csv](data/days.csv).

**Binance still rewrites old files now and then.** Prepare names the pairs concerned and goes on. On 1 January 2027 it replaced 20 minutes of 29 January 2025 that
had been empty or incomplete in many dollar-margined contracts. Three of these files, ETC, WIF and WLD, matter here. I ran the unchanged strategy again, and every figure on this page is from the new files. With the old ones it had opened
three more trades, in WIF and WLD, because one of the two prices stood still. They lost 43 USDT, and the run ended with 34,216.25 USDT.

| Figure to check | Value |
| --- | ---: |
| Ending balance | 34,258.82879637 USDT |
| Closed positions | 1,459 (750 winners), none left open |
| Orders | 16,921, none rejected. 14,026 expired, most because nothing traded in their minute, and were sent again. 11,085 of these belong to [one leg](#when-it-fails) |
| Fees and slippage | 12,078.01 USDT |
| Maximum drawdown, as the Engine prints it | 7.67% |

**If the APIs do not answer in your country,** add `-- --binance-only` to the Prepare command, use `backtest-binance.json`, and add `--binance-only` to the audit. That needs
only Binance's public archive. The run ends with 31,606.54538934 USDT (+58.0%). It lacks the coin-margined funding before July 2022, which the archive does not have and which came to 29 USDT.

**The audit** is a second calculation in Python that shares no code with the strategy. It starts from the raw candles and finds **all 3,891 fills of the Engine in the same minute and
contract, at the same price and size, and the same ending balance**. The tables here come from it: `audit.py` and `audit.py --stress`. On Linux (GitHub Actions) the Binance-only run and its audit gave the same result to the last digit.
The full run was not possible there, because the APIs refuse that network.

Run on Engine commit `3019939` (1.0.3), Windows 11, SDK 10.0.405. `result.json` is the Engine's report with the long tables emptied and one equity point a day.

**The data** is one-minute candles and funding of 77 pairs on 1,812 coin-days. Binance's files are from [Binance Vision](https://data.binance.vision/) under
[CC BY-NC-SA 4.0 and its dataset terms](https://github.com/binance/binance-public-data/blob/master/TERMS_AND_CONDITIONS.md), which do not allow commercial use. That is why the data is
downloaded and not part of this entry ([more](evidence.md#the-data)).

## Are these prices real?

This is the weak point of any backtest like this one: in a crash the opening price of a minute may be gone a second later. So I compared every fill with the exchanges' public record of trades.
`prices.py` takes each of the 3,891 orders, waits some seconds, and lets it pay what the next buyers (or sellers) paid until 1,000 dollars are done.

| Order arrives after the minute's end | Return | Without 10 and 11 October 2025 | Sharpe without them |
| --- | ---: | ---: | ---: |
| 1 second | +100.2% | +60.5% | 1.78 |
| 3 seconds | +99.7% | +59.6% | 1.65 |
| **10 seconds** | **+89.1%** | **+49.1%** | **1.93** |
| 30 seconds | +83.1% | +42.3% | 1.85 |
| 60 seconds | +75.1% | +33.6% | 2.14 |
| Engine, candles with the costs above | +71.3% | +31.8% | 1.20 |

The costs in the Engine are higher than the ones measured this way. With every fill halfway between the next minute's opening and worst price, and only the fee added,
the same trades lose 21% (44% without 10 and 11 October 2025, [details](evidence.md#how-the-prices-were-checked)).

## The same rule on other contracts

After publishing the entry I ran the unchanged rule twice on contracts I had never looked at, at prices really paid 10 seconds after the signal. I wrote six marks down before each. **All six passed both times.** The dated futures needed
one more rule, no new trade in the last 25 hours of a contract. The scripts repeat five of the six marks, the sixth is from my notes. Neither test is part of the strategy or of any other number here.

| | Return | Without 10 and 11 October 2025 | Trades |
| --- | ---: | ---: | ---: |
| [OKX](evidence.md#a-third-exchange), October 2021 to November 2026 | +10.6% | +3.1% | 110 on 22 days |
| [Binance futures with a settlement date](evidence.md#futures-with-a-settlement-date), September 2020 to November 2026 | +41.9% | +39.8% | 1,230 on 374 days |

**They support the idea, but not that much is left.** On OKX 2023 and 2024 lost 0.1% together, 2025 had signals on 10 October only, and 2026 had none. The dated futures made money in every year, but only 14 trades in 2026, and at 0.3% cost a fill, about
what the strategy is charged on Binance, they lose 7.3%.

**They are not independent either.** On OKX one evening outweighs all other days, the t-statistic of the daily totals is only 1.4, and funding is left out. The dated futures share the exchange, the coins and the years with the
strategy, and 604 of their trades fell on days on which it traded too.

```sh
python examples/community/astrorehan-thin-book/okx.py      # four minutes

python examples/community/astrorehan-thin-book/dated.py    # three minutes, with --trades half an hour for the prices really paid
```

## Year by year

| | Engine | Sharpe | Drawdown | Trades | At prices really paid |
| --- | ---: | ---: | ---: | ---: | ---: |
| 2020, from September | +3.0% | 3.01 | 0.6% | 53 on 23 days | +6.3% |
| 2021 | +9.9% | 2.53 | 2.2% | 208 on 53 days | +14.2% |
| 2022 | +13.6% | 1.45 | 2.5% | 207 on 45 days | +16.1% |
| 2023 | +1.5% | 1.55 | 1.5% | 52 on 16 days | +2.8% |
| 2024 | +1.5% | 0.78 | 1.8% | 85 on 22 days | +4.9% |
| 2025 | +40.0% (+0.4% without 10 and 11 October) | 1.03 | 9.7% | 96 on 13 days | +41.8% |
| 2026, to November | +1.8% | 1.56 | 1.0% | 30 on 18 days | +3.0% |

No year lost money, but quiet years bring little.

## Stress

Every line is a full recalculation by `audit.py --stress`. [The full table](evidence.md#stress-in-full) is in evidence.md.

| | Return | Without 10 and 11 Oct. 2025 | Sharpe without them | Since 2025, without them |
| --- | ---: | ---: | ---: | ---: |
| **As submitted** | **+71.3%** | **+31.8%** | **1.20** | **+2.3%** |
| Fee tripled | +56.3% | +18.3% | 0.85 | +1.1% |
| Fee and slippage 1.5 times | +41.1% | +4.9% | 0.29 | -0.6% |
| Fee and slippage doubled | +10.9% | -21.9% | -1.73 | -3.5% |
| Every order a full minute later, with the same slippage on top | +23.6% | -2.1% | -0.23 | -0.8% |
| Seven other settings: median of 19 hours, earlier and later closing, 12 and 48 hours, 16,000 and 24,000 dollars | +60.8% to +73.0% | +30.7% to +34.9% | 1.10 to 1.37 | +1.9% to +3.8% |
| Every fill halfway between the opening and the worst price of its minute, fee only | -20.8% | -44.1% | -0.93 | -0.7% |
| Control: the trade reversed | -192.1% | -139.1% | -1.96 | -13.7% |

Without the best coin (AVAX) +60.3%, without the ten best trades +41.5%, without the ten best days +10.4%.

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

5. On 1 January 2027, with the entry published and nothing in it changed, I ran the third test, on [OKX](evidence.md#a-third-exchange), and the fourth, on [futures with a settlement date](evidence.md#futures-with-a-settlement-date).

**December 2026** I opened after the rule and the code were fixed: **-0.2%** to the 30th, 14 trades. It is not in `result.json`, and you cannot repeat it, or the research above, with the files here. I report both from my notes.

## When it fails

- **In quiet years.** Signals came on 23 to 53 days a year up to 2022 and on 13 to 22 since. If the coin-margined contracts go on losing users, or more people trade the gap, little is left.
- **In the next crash, for practical reasons.** The profit comes from the hours in which exchanges are slow, refuse orders or go down. The backtest assumes that both orders arrive.
- **When the exchange takes one leg away.** In a crash exchanges close winning positions to cover bankrupt ones (auto-deleveraging). Then the other leg stands alone.
- **When one leg closes and the other cannot.** Then the strategy holds a plain bet on the coin. In 89 trades one leg was ahead of the other for more than two minutes. The worst case: in November 2020 nobody traded
  Binance's coin-margined BCH contract for two weeks, and a long position of 1,000 dollars stayed open for 16 days. It gained 318 USDT because BCH rose. It could as well have lost that.
- **The gap can widen first.** The drawdown of 10% comes from ten open trades on 10 October 2025.
- **The coin-margined leg needs collateral.** In the coin itself, the collateral falls with the market. It has to be small, or hedged, or the account has to accept dollars for both contracts. The backtest books everything in
  dollars and leaves this out.
- **It is for a small account.** With legs of 5,000 dollars the return falls by a third.

This is a historical simulation, not advice.
