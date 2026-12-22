# Research record

## Freeze

Written 2026-12-22 09:29 UTC, before any price or funding rate of a holdout listing was downloaded. Names, first archive days and archive months of the holdout contracts were known; that is what `universe.csv` was built from.

| Frozen file | SHA-256 |
| --- | --- |
| `Strategy/ListingFadeStrategy.cs` | `d927e9ced14aaaccf19e77a6da2fad9c24e1452d2fe1e01590deab33e05fec2b` |
| `backtest.json` | `87f44c3227f1700846484fea1f7987195520f8679ceab19fef2629d33bafd392` |
| `universe.csv` | `0a30e8f570fd8dfc207673ca9654dbe60e82ee9a236ac585d44a77d705a48f69` |

The hashes are of files with LF line endings, which `.gitattributes` keeps on every platform.

Holdout: listings from 2024-09 to 2026-01, run once with `backtest.json`. The idea counts as supported only if all five hold:

1. The net result after fees, funding and half-range fills is positive.
2. The maximum drawdown stays under 10%, twice the development figure.
3. The net result stays positive with a taker fee of 0.5%, which more than doubles all trading costs.
4. Paired listing by listing, it beats the average of the three established-coin controls.
5. Paired listing by listing, it beats the same trade opened 60 days later.

The t statistics are reported whatever they are. They are not a criterion, because 17 months cannot give a sharp one.

## Outcome

The holdout was run once, on the day of the freeze, with the three frozen files unchanged. The same run has been repeated since, only to check that it reproduces, and it does. Criteria 1 and 4 were met, 2, 3 and 5 were not, so the idea is not supported. Criterion 4 was met by the mean over shorts, +1.8% of notional, but not by the mean over months, whose t statistic is -0.2. That is no evidence of a difference.

The strategy, the configuration and the committed result have not changed since that run. The tool has:

* The hedge check in `verify` assumed that every exit fills in one piece. Two holdout exits were split by the 10% volume limit, so it reported a failure and was corrected.
* `verify` names exits forced by the engine's limit, checks that every other timed exit comes after exactly 30 days, and prints the monthly mean, the loss per short as a share of equity and the stop slippage that would remove the profit.
* `prepare` wrote a fixed limit of 11 open positions into every configuration, so the first run with 20 names was held to 10 by the engine and proved nothing. The limit now follows the number of names. The run with 20 was repeated and its figure below corrected, on the development period only.
* `prepare` refuses to give a changed run the name of the shipped one.
* The `universe` command and `exclusions.csv` were added. They only check `universe.csv`; no run reads them.

The other holdout runs are the ones the criteria and the README announce: double cost, high first, low first, settlement funding, one placebo and three established-coin draws. No other rule or parameter was run on the holdout.

The two periods share some calendar time. The last development shorts were held until 2024-09-26 and the development placebo until late November 2024, so BTC prices of those weeks had been read. No listing is in both periods.

## Universe and control picks

`universe.csv` was first written by a script that is not included, from the names, first days and file lists of the archive and the contract types in Binance's exchange information. The `universe` command of the tool now rebuilds it from the archive's current file list and `exclusions.csv`. Run on 2026-12-22, after the freeze, it gave the shipped file byte for byte.

`exclusions.csv` holds what a file list cannot show. The renames come from my reading of ticker history. The index, metal and equity contracts come from the exchange information of the day of the freeze, except FOOTBALLUSDT and BLUEBIRDUSDT, which were no longer in it and which I marked as indices by hand. `may_stand_in` says whether a contract that is not a new listing may still replace one in a control. The file was written after the freeze, from the lists the first script used.

Files of later months cannot change the result. If Binance adds or rewrites a file dated inside the two periods, the command counts every file first, then only those written before the freeze. If neither attempt gives the shipped bytes, it prints the rows that differ, saves the rebuilt file under `data/listing-fade/` and exits with an error.

A listing is eligible unless its row gives a reason for exclusion. Eligible listings are sorted by first day, then symbol, and the first ten of each month are `included`. The cut falls between contracts of the same day in six holdout and two development months.

A stand-in must be a crypto contract in USDT with an ASCII ticker, first traded at least 365 days before the listing, with candle and funding files for the month of the entry. BTC, stablecoins, gold and indices are left out. So are the coins NU and ANT, because their tickers named equity contracts on the day of the freeze and the first script went by that day's types. I made one exception by hand: MDT, whose ticker also named an equity contract that day, was kept as the older coin, both as a listing and as a stand-in. Leaving NU and ANT out uses later knowledge about the ticker, not about prices. It makes no difference for NU. With ANT allowed, 112 of the 315 included listings would have had other stand-ins; I have not run that. With the candidates in alphabetical order, draw 1 takes the one at SHA-256(symbol) modulo their number, and draws 2 and 3 hash the symbol followed by `#1` and `#2`. A stand-in that had stopped trading is left out of its control run.

## Every configuration tried on the development period

Net return with maximum drawdown in brackets. Before this entry, a preliminary scan of the idea on the same listings looked at about 28 further settings. A result this deep into a search deserves less trust than its t statistic suggests, and the holdout bore that out.

### Engine runs

All with the shipped rules except the one named.

| Run | Result |
| --- | --- |
| Shipped rules | 28.4% (5.1%) |
| Hold 14, 21, 45, 60 days | 13.1% (3.8%), 21.5% (4.5%), 41.9% (5.2%), 33.6% (5.9%) |
| Wait 1, 2, 5, 7, 10 days | 20.5% (4.6%), 17.8% (5.2%), 33.2% (5.6%), 22.5% (6.0%), 25.8% (6.0%) |
| Stop 30%, 40%, 75%, 100% | 24.2% (9.9%), 21.5% (7.8%), 18.8% (4.2%), 12.1% (3.6%) |
| 5 names, 20 names | 24.4% (3.8%), 29.0% (5.1%) |
| No monthly loss limit | 28.4% (5.1%) |
| No hedge | 13.4% (11.1%) |
| Taker fee 0.5% | 21.4% (5.3%) |
| High first, low first | 28.4% (5.1%) both |
| Funding at every settlement | 29.3% (5.1%) |
| Placebo, 33 and 63 days after listing | 7.7% (5.9%), 15.3% (7.1%) |
| Established coins, draws 1, 2, 3 | 10.1% (6.1%), 1.1% (7.5%), 5.9% (6.4%) |

Two early runs are not in the table because their set-up was wrong: one had an engine limit that refused every addition to the hedge, and the first placebo and established-coin runs left shorts open in contracts that had stopped trading.

### Prototype runs

A separate simulation with the engine's fill rules, used to choose the design before the C# version existed. It gave 29.6% for the shipped rules, against 28.4% in the engine.

* **4-hour candles, 4% of equity per short, up to 20 names, all listings; wait 3 days, stop 50% unless named.** Hold 14, 30, 45, 60 days: 11.1% (14.5%), 49.5% (14.0%), 91.5% (14.7%), 102.7% (16.9%). Hold 30 with wait 1, 2, 5, 7, 10 days: 25.3%, 22.4%, 58.4%, 34.3%, 42.9%. Hold 30 with stop 30%, 40%, 75%, 100%, none: 20.6%, 37.4%, 53.9%, 37.2%, 13.0% (46.1%). Hold 45 with the same stops: 42.2%, 64.1%, 87.1%, 73.0%, 33.1% (45.9%). No hedge, hold 30 and 45: 6.7% (37.0%), 21.8% (43.7%). Stops filled 5% and 10% worse: 31.6%, 15.6%. Double fee: 47.5%. No half-range cost: 89.1%. Placebo 30 and 60 days later, hold 30: 10.6%, 18.4%; hold 45: 34.3%, 25.5%.
* **1-hour candles, otherwise the same.** Hold 14, 30, 45, 60 days: 25.9%, 64.8% (15.6%), 105.6% (13.7%), 124.0% (16.3%). Placebo 60 days later, hold 30 and 45: 23.0%, 29.9%.
* **1-hour candles, 2% of equity per short.** Hold 30: 29.0% (8.0%). Pausing new shorts after 3 stops in 7 days for 7 or 14 days, after 2 in 7 for 7, after 3 in 14 for 14, after 4 in 7 for 14: 26.3%, 28.5%, 23.1%, 27.9%, 29.0%. At most 10 names: 28.5% (5.2%). No new shorts in a 5% or 10% drawdown: 29.0% both.
* **The same with at most 10 names and only the first listings of each month.** First 8, 10, 12: 25.1%, 28.5%, 30.2%, all near 5% drawdown. With the first 10: hold 45, 42.4%; daily or settlement funding, 28.6% and 28.5%; no new shorts in a 3% or 5% drawdown, 18.2% and 28.5%; monthly loss limit 2%, 3%, 4%: 24.0%, 29.6%, 28.5%; closing a silent contract after 12 or 96 hours: 28.4%, 28.5%; placebo 30 and 60 days later: 10.7%, 15.5%; three draws of established coins, picked from a slightly wider list than the final one: 3.8%, 12.2%, 11.6%.
* **One event study** of returns against BTC by 10-day block since listing. The drift was noisy and not concentrated in the first weeks.

The 30-day hold and the 3-day wait were kept although other values did better, because their neighbours agree on the sign and shorter holds need less data. The 50% stop is the best of the five in the engine runs; in the prototype 75% did better. The 1-hour candle, the first ten listings and the 3% monthly limit were chosen with their results in view.
