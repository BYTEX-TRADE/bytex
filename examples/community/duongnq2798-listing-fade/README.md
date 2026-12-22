# New-listing fade, hedged with BTC

New perpetuals may lag the market once the buyers who came for the listing are done. This C# strategy sells at most the first ten new Binance USDT perpetuals of each month, three complete days after each is listed, and buys the same notional of BTC so that moves of the whole market largely cancel out. It leaves after 30 days or at a resting stop 50% above the entry.

**Result: +5.1% on the 17 months held back, with a 15.1% drawdown, after fees, funding and spread; +28.4% on the listings it was designed on. The idea still failed its out-of-sample test:** three of the five criteria I wrote down before reading any price of a held-back listing were not met, and the same short on older coins did about as well. The entry is a complete hedged event strategy with matched controls and a tested negative, not a recommendation to trade.

| Percent, after fees, funding and spread | Development, listings 2022-01 to 2024-08 | Holdout, listings 2024-09 to 2026-01 |
| --- | --- | --- |
| Net result | +28.4 | **+5.1** |
| Maximum drawdown, hourly equity | 5.1 | **15.1** |
| Same short on older coins, three draws | +1.1 to +10.1 | +1.2 to +8.1 |

## Run it

From the repository root, with the .NET 10 SDK. The lines are the same in sh and PowerShell.

```sh
dotnet build examples/community/duongnq2798-listing-fade/Strategy -c Release -o ./artifacts/listing-fade-plugin
dotnet run --project examples/community/duongnq2798-listing-fade/Tool -c Release -- prepare
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./artifacts/listing-fade-plugin backtest --config examples/community/duongnq2798-listing-fade/backtest.json --output ./reports
dotnet run --project examples/community/duongnq2798-listing-fade/Tool -c Release -- verify
dotnet test examples/community/duongnq2798-listing-fade/Tests -c Release
```

* `prepare` downloads 716 monthly files, 10.8 MB in all, checks them against `checksums.csv` and builds a catalog in the git-ignored `data/listing-fade/`. It also confirms that `backtest.json` is what `universe.csv` produces.
* `verify` compares the fresh result with `result.json`, ignoring only `runStarted`, `runFinished` and `elapsedSeconds`. It then rebuilds funding, hourly equity, every entry, stop and exit, and the hedge from the fills, candles and published rates. It exits with an error on any difference.

A good run ends `verify` with the line `VERIFIED` and the tests with 40 passed.

On a Windows desktop with the NuGet packages cached, all five took 2 to 4 minutes, and 12 minutes while other builds kept the machine busy. Built against engine commit `9a6856b`.

On a GitHub-hosted Ubuntu 26.04 machine (4 cores, SDK 10.0.405) the five commands took 110 seconds, and `verify` ended with `VERIFIED`: the same result as on Windows.

To check by eye in `result.json`: ending balance 105,130.14801973 USDT, maximum drawdown 18,589.65 USDT, 146 positions, 53 of them with exit reason `stop`.

## Rules

| | |
| --- | --- |
| Market | Binance USD-M perpetuals quoted in USDT; hedge `BTCUSDT` |
| Candles | 1 hour. The strategy sees a candle only after it closes |
| New listing | A contract whose first candle arrives at least a day after the feed begins. No dates are passed in |
| Entry | Market sell at 00:00 UTC after 3 complete UTC days. One chance per contract |
| Hedge | One netted BTC long, equal to the notional sold, corrected after every fill |
| Stop | Reduce-only stop-market 50% above the entry fill, sent with the entry fill. If it is refused, the short is closed at once |
| Exit | Market buy after 30 days, or after 24 hours without a candle |
| Size | 2% of equity per short, so a stop at its trigger costs 1% of equity before hedge, funding and fees. With them, 26 of the 144 holdout shorts cost more than 1%, the worst 1.4% |
| Limits in the strategy | 10 names, gross exposure 50% of equity, no new shorts for the rest of a month that is down 3% |
| Limits in the engine | 11 open positions, 60% gross exposure, and a 15% drawdown, funding not counted, that closes everything and ends trading |

Nothing is borrowed: leverage is 1, and gross exposure peaked at 42% of equity in the holdout.

## Results

![Return on the starting balance. In development the listings end at 28.4%, above both controls. In the holdout they end at 5.1%, among the controls.](chart.svg)

`result.json` is the holdout run. The starting balance is 100,000 USDT.

| | Development | Holdout |
| --- | --- | --- |
| Net result | +28,412 USDT | **+5,130 USDT** |
| Sharpe ratio reported by the engine | 1.13 | 0.29 |
| Shorts opened, stopped | 140, 30 | 144, 53 |
| Net per short, mean / median, % of its notional | 9.6 / 19.7 | 2.5 / 12.4 |
| Net per short, average entry month | 7.8, t 2.2 | **-1.3, t -0.2** |
| From shorts / hedge / funding / fees, USDT | 12,883 / 17,108 / -944 / -635 | 6,326 / 2,278 / -2,854 / -620 |

* In the holdout the average short won but the average month lost: the worst months tended to have fewer shorts. The t statistic counts months, because shorts of one month share one market.
* The development figure flatters the idea. 60% of it came from the BTC leg in a rising market, and I reached it after trying the settings in [RESEARCH.md](RESEARCH.md).
* The engine's 15% limit leaves out funding, so it did not act on the 15.1% drawdown. Without funding the same curve fell 14.1%. The limit is a backstop, not a promise that the loss stays under 15%.

Criteria frozen in RESEARCH.md before any holdout price was read:

| Criterion | Holdout | |
| --- | --- | --- |
| Net result above zero | +5.1% | met |
| Drawdown under 10% | 15.1% | **not met** |
| Still positive with a 0.5% taker fee | -6.5%; the engine's drawdown limit closed the book, by then 17.1% down | **not met** |
| Beats the same trade on established coins, paired | +1.8% of notional per short, t by month -0.2 | met per short, not per month |
| Beats the same trade opened 60 days later, paired | -0.3% per short, t by month -0.9 | **not met** |

## Controls

Both controls run the same rules. The first replaces each listing by a contract at least a year old, picked by a hash of the listing's name, in three draws, and trades in the same months. The second sells the same contract 63 days after its listing instead of 3, so it trades about two months later.

| Net result | Listings | Established, three draws | 60 days later |
| --- | --- | --- | --- |
| Development | 28.4% | 10.1%, 1.1%, 5.9% | 15.3% |
| Holdout | 5.1% | 4.6%, 8.1%, 1.2% | 2.6% |

In development the listings beat both controls, although even there the paired t statistics were only 1.4 and 1.1. In the holdout the gap is gone: what is left is what a short of older altcoins against BTC earned too, with drawdowns of 7 to 10%.

<details>
<summary>Sensitivity: one change at a time, development period only</summary>

The shipped value is in bold. No rule was varied on the holdout.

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

</details>

## When it loses

* **When new listings are pumped.** 37% of the holdout shorts hit the stop, against 21% in development.
* **When stops slip.** All 53 holdout stops filled exactly at the trigger, which is generous for a coin in a squeeze. Filled 3% worse on average they take the whole profit; 5% worse makes it a loss of 3,541 USDT.
* **When shorting is crowded.** Funding took 2,854 USDT in the holdout, more than half the final profit.
* **It depends on few trades and one period.** The first half of 2025 made 17.6%; the eight months after the peak of late June 2025 lost 15.1%. The ten best shorts made 16,326 USDT, three times the total profit, and the ten worst lost 14,258.

## Limits

* **Fills.** A market order goes out at a candle's close and fills half-way to the candle's low (sells) or high (buys). That is the slippage model; it cost 0.37% of turnover, about seven times the 0.05% taker fee.
* **Few observations.** 17 months of overlapping trades say little.
* **Not modelled.** Position limits and order-book depth in a very new contract, auto-deleveraging and exchange outages.
* **Ten listings a month.** Only the first ten are traded, alphabetical within a day. That drops 145 of 312 eligible holdout listings. It bounds the download, but I also picked it with development results in view.

<details>
<summary>More on fills, funding, the universe and delisting</summary>

* **Fills.** Hourly candles were chosen because half of a 4-hour range overstates the cost, and they also did better in development. An order takes at most 10% of a candle's volume, which split two holdout exits.
* **Funding.** Real rates on both legs, summed per UTC day and booked at midnight to keep `result.json` under 4 MB. A short stopped during a day skips that day's part; the last sensitivity row shows the effect.
* **Universe.** `universe.csv` lists all 516 USDT perpetuals whose archive begins inside the two periods, delisted ones included, with the reason for each exclusion: stablecoins, indices, metals, equities, renamed or redenominated contracts, two without a usable start and two with non-ASCII tickers. I identified renames by hand from ticker history, so a mistake there is possible.
* **The cap in development** drops 20 of 168 eligible listings.
* **End of the holdout.** The last month before crypto fell below half of all new listings, fixed before the holdout was run.
* **A bad month.** Six holdout shorts hit the stop in September 2025, a month that cost 6.1%.
* **Delisting.** A settled contract is closed at its last traded candle. The control runs lift the 10% volume limit because one such candle was too thin to close a short.
* **Live use** would also need newly listed instruments to be added while the strategy runs.

</details>

<details>
<summary>Rebuild the universe, or rerun a control or a variant</summary>

This rebuilds `universe.csv` from the archive's current file list and `exclusions.csv`, compares it byte for byte with the shipped file and prints any row that differs. It reads no prices, and it took about a minute on my PC.

```sh
dotnet run --project examples/community/duongnq2798-listing-fade/Tool -c Release -- universe
```

To rerun a control, prepare it under a name, run its configuration, verify it. For example, the first established-coin draw on the holdout:

```sh
dotnet run --project examples/community/duongnq2798-listing-fade/Tool -c Release -- prepare --series established-1 --volume-share off
dotnet run --project src/Bytex.Cli -c Release -- --log-level Warning --plugins ./artifacts/listing-fade-plugin backtest --config data/listing-fade/holdout-established-1.json --output ./reports
dotnet run --project examples/community/duongnq2798-listing-fade/Tool -c Release -- verify --run holdout --against holdout-established-1
```

The control sold 60 days later is `--name holdout-placebo --param waitDays=63 --volume-share off`, the development run is `--period development`, and a changed rule is, for example, `--period development --name hold45 --param holdDays=45`.

</details>

## Data

[Binance Vision](https://data.binance.vision), USD-M futures, monthly 1-hour candles and funding rates, 2024-08 to 2026-03 for the shipped run. `checksums.csv` pins each contract's files by one SHA-256 over their bytes, candles first, then funding, in month order. The data is under CC BY-NC-SA 4.0 and may not be redistributed, so this directory contains none of it.
