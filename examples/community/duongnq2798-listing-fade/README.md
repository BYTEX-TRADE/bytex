# New-listing fade, hedged with BTC

The strategy waits three complete days after a perpetual is listed, sells it, and buys the same notional of BTC, on the view that new contracts lag the market once the listing's buyers are done. It leaves after 30 days or at a resting stop, whichever comes first.

**Result: the idea failed its out-of-sample test.** It made 28.4% on the listings it was designed on and 5.1% on the 17 months after them, with a 15.1% drawdown and three of five criteria, written down beforehand, not met. In those months it did about as well as the same short on older coins. The entry is a complete hedged event strategy with matched controls and a tested negative, not a recommendation to trade.

![Return on the starting balance. In development the listings end at 28.4%, above both controls. In the holdout they end at 5.1%, among the controls.](chart.svg)

*Weekly equity of the ten runs under [Controls](#controls).*

## Why it might exist

Early holders, market makers and airdrop recipients can sell for the first time around a listing, while buyers come for the event itself. If that supply outlasts the attention, the contract lags the market for some weeks. Selling it outright also bets against crypto as a whole, so the BTC leg removes the market and leaves the lag.

## Rules

| | |
| --- | --- |
| Market | Binance USD-M perpetuals quoted in USDT; hedge `BTCUSDT` |
| Candles | 1 hour. The strategy sees a candle only after it closes |
| New listing | A contract whose first candle arrives at least a day after the feed begins. The strategy finds it by itself; no dates are passed in |
| Entry | Market sell at 00:00 UTC once 3 complete UTC days have passed since the listing. One chance per contract |
| Hedge | One netted BTC long, equal to the notional sold at each entry, corrected after every fill |
| Stop | Reduce-only stop-market 50% above the entry fill, sent with the entry fill. If it is refused, the short is closed at once |
| Exit | Market buy after 30 days, or once a contract has printed no candle for 24 hours |
| Size | 2% of equity per short, so a stop at its trigger costs 1% of equity before hedge, funding and fees. With them, 26 of the 144 holdout shorts cost more than 1%, the worst 1.4% |
| Limits in the strategy | 10 names, gross exposure 50% of equity, no new shorts for the rest of a month that is down 3% |
| Limits in the engine | 11 open positions, 60% gross exposure, and a 15% drawdown, funding not counted, that closes everything and ends trading |

Nothing is borrowed: leverage is 1 and gross exposure peaked at 42% of equity in the holdout.

## Reproduce

From the repository root, with the .NET 10 SDK. Built against engine commit `9a6856b`.

```sh
E=examples/community/duongnq2798-listing-fade
dotnet build $E/Strategy -c Release -o ./artifacts/listing-fade-plugin
dotnet run --project $E/Tool -c Release -- prepare
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./artifacts/listing-fade-plugin backtest --config $E/backtest.json --output ./reports
dotnet run --project $E/Tool -c Release -- verify
dotnet test $E/Tests -c Release
```

In PowerShell, write `$E = "examples/community/duongnq2798-listing-fade"` in the first line; the rest is the same.

`prepare` downloads 716 monthly files, checks them against `checksums.csv`, builds a catalog in the git-ignored `data/listing-fade/` and confirms that `backtest.json` is what `universe.csv` produces. `verify` compares the fresh result with `result.json`, ignoring only `runStarted`, `runFinished` and `elapsedSeconds`. It then rebuilds every funding payment, the hourly equity, each entry, stop and exit, and the hedge from the fills, candles and published rates, and exits with an error if anything differs. The whole sequence took 2 to 4 minutes on a desktop PC with the NuGet packages already cached, depending on the download.

Quick check in `result.json`: ending balance 105,130.14801973 USDT, maximum drawdown 18,589.65 USDT, 146 positions, 53 of them with exit reason `stop`.

## Results

Starting balance 100,000 USDT; all figures after fees, funding and spread. `result.json` is the holdout run.

| | Development | Holdout |
| --- | --- | --- |
| Listings | 2022-01 to 2024-08 | 2024-09 to 2026-01 |
| Net result | +28,412 USDT (28.4%) | **+5,130 USDT (5.1%)** |
| Maximum drawdown, hourly equity | 5.1% | **15.1%** |
| Sharpe ratio reported by the engine | 1.13 | 0.29 |
| Shorts opened, stopped | 140, 30 | 144, 53 |
| Net per short, mean / median, % of its notional | 9.6 / 19.7 | 2.5 / 12.4 |
| Net per short, average entry month | 7.8, t 2.2 | **-1.3, t -0.2** |
| From shorts / hedge / funding / fees, USDT | 12,883 / 17,108 / -944 / -635 | 6,326 / 2,278 / -2,854 / -620 |

In the holdout the average short won but the average month lost, because the worst months tended to have fewer shorts. Shorts opened in one month share one market, so the t statistic counts months. The development figure flatters the idea: 60% of it came from the long BTC leg in a rising market, and it was reached after trying the settings listed in [RESEARCH.md](RESEARCH.md).

Criteria frozen in RESEARCH.md before any holdout price was read:

| Criterion | Holdout | |
| --- | --- | --- |
| Net result above zero | +5.1% | met |
| Drawdown under 10% | 15.1% | **not met** |
| Still positive with a 0.5% taker fee | -6.5%; the engine's drawdown limit closed the book, by then 17.1% down | **not met** |
| Beats the same trade on established coins, paired | +1.8% of notional per short, t by month -0.2 | met per short, not per month |
| Beats the same trade opened 60 days later, paired | -0.3% per short, t by month -0.9 | **not met** |

## Controls

Both controls run the unchanged strategy, so they share its hedge, stop, sizing and months.

* **Established coin.** Each listing is replaced by a contract at least a year old, picked by a hash of the listing's name, in three draws (exact rule in RESEARCH.md).
* **Placebo.** The same contract is sold 63 days after its listing instead of 3.

| Net result | Listings | Established, three draws | 60 days later |
| --- | --- | --- | --- |
| Development | 28.4% | 10.1%, 1.1%, 5.9% | 15.3% |
| Holdout | 5.1% | 4.6%, 8.1%, 1.2% | 2.6% |

In development the listings beat both controls, although even there the paired t statistics were only 1.4 and 1.1. In the holdout the gap is gone: what is left is what any altcoin short against BTC earned, and the controls earned it with drawdowns of 7 to 10%.

## Sensitivity, development period only

One rule changed at a time; the shipped value is in bold. No rule was varied on the holdout.

| Rule | Net result |
| --- | --- |
| Hold 14 / 21 / **30** / 45 / 60 days | 13.1 / 21.5 / **28.4** / 41.9 / 33.6% |
| Wait 1 / 2 / **3** / 5 / 7 / 10 days | 20.5 / 17.8 / **28.4** / 33.2 / 22.5 / 25.8% |
| Stop 30 / 40 / **50** / 75 / 100% | 24.2 / 21.5 / **28.4** / 18.8 / 12.1% |
| Same stops, mean net per short, % of notional | 5.8 / 6.7 / **9.6** / 10.0 / 9.1 |
| 5 / **10** / 20 names | 24.4 / **28.4** / 29.0% |
| Without the hedge | 13.4%, drawdown 11.1% |
| Without the monthly loss limit | 28.4% |
| Taker fee 0.5% instead of 0.05% | 21.4% |
| Path inside a candle: high first / low first | 28.4 / 28.4%, identical fills |
| Every funding settlement instead of daily sums | 29.3% (holdout 4.8%) |

The hold and the wait are not the best cells of their rows; the stop is. The stop also sets the size, so a wider one trades less: per unit of notional the result is flat from 50% up. With 20 slots at most 12 were in use, because the 50% gross limit binds first.

## When it loses

* **When new listings are pumped.** 37% of the holdout shorts hit the stop, against 21% in development. Six did in September 2025 alone, a month that cost 6.1%.
* **When stops slip.** All 53 holdout stops filled exactly at the trigger, which is generous for a coin in a squeeze. Filled 3% worse on average they take the whole profit; 5% worse makes it a loss of 3,541 USDT.
* **When shorting is crowded.** Funding took 2,854 USDT in the holdout, more than half of the final profit.
* **It depends on few trades and one period.** The first half of 2025 made 17.6%; the eight months after the peak of late June 2025 lost 15.1%. The ten best shorts made 16,326 USDT, three times the total profit, and the ten worst lost 14,258.

## Assumptions and limits

* **Fills.** Market orders go out at a candle's close. Release 1.0.1 fills them half-way from the close to the candle's low (sells) or high (buys), and that is the slippage model here. It cost 0.37% of turnover, about seven times the 0.05% taker fee. Hourly candles were chosen because half of a 4-hour range overstates that cost, and they also did better in development. An order takes at most 10% of a candle's volume, which split two holdout exits.
* **Funding.** Real rates on both legs, summed per UTC day and booked at midnight to keep `result.json` under 4 MB. A short stopped during a day skips that day's part; the last sensitivity row shows the effect.
* **Universe.** `universe.csv` lists all 516 USDT perpetuals whose archive begins inside the two periods, delisted ones included, with the reason for each exclusion: stablecoins, indices, metals, equities, renamed or redenominated contracts, two without a usable start and two with non-ASCII tickers. Renames were identified by hand from ticker history, so a mistake there is possible.
* **Ten listings a month.** Only the first ten of each month are traded, in alphabetical order within a day. That drops 145 of 312 eligible holdout listings and 20 of 168 in development. It bounds the download, but it was also picked with development results in view.
* **End of the holdout.** The last month before crypto fell below half of all new listings, fixed before the holdout was run.
* **Delisting.** A settled contract is closed at its last traded candle. The control runs lift the 10% volume limit because one such candle was too thin to close a short.
* **What this cannot show.** 17 months of overlapping trades are few independent observations. Borrowing a slot in a very new contract, position limits, auto-deleveraging and exchange outages are not modelled. Live use would also need newly listed instruments to be added while the strategy runs.

## Rerun a control or a variant

Prepare it under a name, run its configuration, verify it. For example, the first established-coin draw on the holdout:

```sh
dotnet run --project $E/Tool -c Release -- prepare --series established-1 --volume-share off
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./artifacts/listing-fade-plugin backtest --config data/listing-fade/holdout-established-1.json --output ./reports
dotnet run --project $E/Tool -c Release -- verify --run holdout --against holdout-established-1
```

The placebo is `--name holdout-placebo --param waitDays=63 --volume-share off`, the development run is `--period development`, and a changed rule is, for example, `--period development --name hold45 --param holdDays=45`.

## Data

[Binance Vision](https://data.binance.vision), USD-M futures, monthly 1-hour candles and funding rates, 2024-08 to 2026-03 for the shipped run. `checksums.csv` pins each contract's files by one SHA-256 over their bytes, candles first, then funding, in month order. The data is published under CC BY-NC-SA 4.0 and may not be redistributed, so this directory contains none of it.
