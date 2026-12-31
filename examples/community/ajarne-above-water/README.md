# Above Water v5.1

How quickly can a long–short portfolio get back to cash when every exit must trade through a passive limit price? Above Water ranks Binance USDT perpetuals by proximity to their 60-day highs. When BTC closes above its 100-day average, the strategy goes long the leaders, shorts the laggards and adds long BTC and ETH exposure. Otherwise it targets cash and retries exits until 23:00 UTC. Orders can expire with a balance still open.

**[Reference backtest](result.json) · May 1, 2020 through November 30, 2026.** The simulated account grew from 100,000 to **5,525,387.31 USDT** (+5,425.39%) with 4,657 fills, a 26.07% maximum hourly drawdown and an engine Sharpe ratio of 1.84.

Leverage, parameter selection and fill assumptions materially affect this result. The chosen retention bias of 0.04 outperformed all five nearby values tested on the same history. Those alternatives ended between 2.65 and 3.90 million USDT. The reference lost 4.08% from January through November 2026. All periods were available during development.

![Simulated USDT equity on a logarithmic scale and hourly drawdown](chart.svg)

## What happens when liquidity falls?

The engine caps the quantity filled per hour at a share of the hourly bar volume. A separate position sizing rule caps each daily target at 0.75% of trailing average daily trading value. The latter uses the mean of daily volume times closing price over the last 30 daily bars.

[Verify.cs](Verify.cs) reconstructs inventory from fills. For each of the 1,017 days when the BTC rule targeted cash, it checks whether any position remained at 07:00 UTC and again at midnight. The last column uses the absolute position value at each available hourly close from 07:00 through midnight, divided by the trailing average for that contract.

| Hourly volume available | Ending USDT | Days still invested at 07:00 | Days still invested at midnight | Largest holding at sampled closes |
|---|---:|---:|---:|---:|
| 10% reference | 5,525,387.31 | 2 | 0 | 0.97% |
| 1% | 4,703,445.77 | 14 | 5 | 0.83% |
| 0.1% | 2,235,225.39 | 35 | 19 | 0.34% |

Every run in this table ended with zero inventory at the end of the simulation. During the two lower-volume runs, some exits took more than a day.

**Prices can push existing positions above 1%.** In the reference run, three days exceeded 1% at 01:00 UTC, with a peak of 1.05%. Even after 07:00, the PIEVERSE short reached 1.0053% at the high of the hour ending June 1, 2026 at 18:00 UTC. Inventory was unchanged during that hour. The verifier checks the 1% threshold at available hourly closes and reports intrahour highs separately for bars with unchanged inventory. It cannot establish continuous compliance or measure exposure during gaps in price coverage.

## Check the ledger first

With the .NET 10 SDK, run this from the repository root. It needs no market download, trading account or engine build.

```sh
dotnet run -c Release --file examples/community/ajarne-above-water/Audit.cs
```

[Audit.cs](Audit.cs) reads just the report. It matches fill quantities to orders, checks commission on every fill and reconstructs inventory at each recorded settlement. It then calculates terminal cash and drawdown from the ledger and equity marks. It checks the one-hour order lifetimes and matches each replacement to a canceled quantity. This checks internal consistency. Run the full replay below to check the strategy against market data.

## Reproduce the result

Run from the root of [BYTEX at 9a6856b](https://github.com/BYTEX-TRADE/bytex/commit/9a6856b11a0cf7aad80eb03e0866953200437563) with this directory in place and the .NET 10 SDK. Verified on macOS with SDK 10.0.405. The first two commands use [Binance public USD-M archives](https://data.binance.vision/?prefix=data/futures/um/monthly/) and build the same catalogs as v4, with the same digests. Skip either builder if its verified catalog already exists.

```sh
d=examples/community/ajarne-above-water
dotnet run -c Release --file "$d/Data.cs"
dotnet run -c Release --file "$d/Hours.cs"
dotnet build -c Release "$d/AboveWater.csproj" -o artifacts/above-water
dotnet run -c Release --project src/Bytex.Cli -- --plugins ./artifacts/above-water --log-level Warning backtest --config "$d/backtest.json"
dotnet run -c Release --file "$d/Verify.cs"
```

The CLI writes `reports/ajarne-above-water/result.json`. [Verify.cs](Verify.cs) runs the strategy again and matches the normalized report digest. It omits three timing fields and rounds Sharpe and Sortino to ten decimals. It checks 14 allocation and threshold cases, the configured riders, volume cap and exit hour, cash, fills, maker crossings, position closure, funding and the reference exposure and exit observations above. This configuration processes candles before tied funding updates.

## Sensitivity to sizing, costs and execution

The baseline budgets 125% of equity per side plus 15.625% each for BTC and ETH before ramping, netting, averaging and caps. The smaller variant uses 50% per side, 6.25% for each extra long and rebalance thresholds of 2% and 1.5%. The v4 control uses those smaller thresholds and side budgets with no extra longs, no daily target cap, a 07:00 exit cutoff and the six original settlement exclusions. The commands below reproduce the rows and check ending balances.

| Run | Ending USDT | Net return | Maximum drawdown | Engine Sharpe |
|---|---:|---:|---:|---:|
| Reference | 5,525,387.31 | +5,425.39% | 26.07% | 1.84 |
| 1.5 times the fee and 1% of hourly volume | 4,135,502.86 | +4,035.50% | 28.30% | 1.74 |
| Twice the fee | 4,467,717.61 | +4,367.72% | 27.89% | 1.74 |
| 1% of hourly volume | 4,703,445.77 | +4,603.45% | 26.90% | 1.79 |
| 0.1% of hourly volume | 2,235,225.39 | +2,135.23% | 27.50% | 1.54 |
| Retention 0.02 | 2,729,655.82 | +2,629.66% | 34.07% | 1.51 |
| Retention 0.03 | 2,650,233.84 | +2,550.23% | 28.72% | 1.51 |
| Retention 0.035 | 3,280,577.39 | +3,180.58% | 29.48% | 1.60 |
| Retention 0.045 | 3,525,007.19 | +3,425.01% | 30.59% | 1.63 |
| Retention 0.05 | 3,896,715.68 | +3,796.72% | 32.31% | 1.66 |
| No extra BTC and ETH positions | 3,511,806.29 | +3,411.81% | 23.43% | 1.72 |
| No daily target cap | 6,267,356.91 | +6,167.36% | 26.07% | 1.89 |
| Smaller variant | 650,425.66 | +550.43% | 10.07% | 1.98 |
| v4 settings | 510,905.98 | +410.91% | 9.87% | 1.84 |

```sh
dotnet run -c Release --file "$d/Verify.cs" -- stress       # twice the fee; 1.5 times the fee with 1% of hourly volume
dotnet run -c Release --file "$d/Verify.cs" -- capacity     # 1% and 0.1% of hourly volume
dotnet run -c Release --file "$d/Verify.cs" -- neighbours   # five retentions, no riders, no volume cap, v4's size, v4 settings
dotnet run -c Release --file "$d/Verify.cs" -- grid         # quotes on a price grid inferred from 30 days of prices
```

The grid mode, which quotes on a price grid inferred from 30 days of prices instead of the static tick, ends at 5,534,616.91 USDT with a 26.01% drawdown.

The retention of 0.04 was chosen for v4 by comparing 0.005, 0.01, 0.02, 0.04 and 0.08 on 2022–2024 of this same history, and it is kept unchanged here. At the smaller size, the reference rules produced a higher Sharpe ratio and a smaller drawdown despite a lower total return.

The first four months supply history. The first fill occurred on September 1, 2020. The reference closed 1,408 positions and paid 369,813.17 USDT in commissions. Its 108,860 funding payments netted −299,965.72 USDT. BTC and ETH cost 321,002.64 USDT in funding, while the other contracts brought in 21,036.92 USDT. The engine reported a Sharpe ratio of 1.84, a Sortino ratio of 3.12 and no faults or liquidations.

The maximum percentage drawdown ran from 788,569.60 USDT on September 5, 2021 to 582,997.80 USDT on February 4, 2023. The largest absolute drawdown came later, when the account fell 1,028,892.95 USDT from its September 2026 peak. It ended 13.3% below that peak.

## What happens to an unfilled order?

A limit posted one second into an hour could receive credit for a price move earlier in that same candle. Here the strategy waits for the last hourly feed at 01:00 UTC and decides in that callback, with zero simulated latency. An exact-hour timer would run before tied data. The configuration puts the BTC hourly feed last among hourly feeds and before funding. This ordering is specific to the pinned engine. The strategy faults on a missing clock bar up to 07:00 on an active day, or on a later hourly callback at a decision timestamp. Later in the day a missing clock bar withdraws whatever is still working: bitcoin has one hour without trades in this archive, on October 28, 2024. Each instrument also needs a fresh bar.

An order submitted at 01:00 can trade only against the bar running from 01:00 to 02:00. At 02:00 the strategy cancels any unfilled quantity and quotes it again from the new close. For instance, if a 100-unit limit fills 70 units, the next limit can request only 30. A routine adjustment ends at 03:00. A full exit, or a cut back to the volume cap, has until 23:00 to work through available volume. Cancel any final remainder and start the next day from the actual holdings.

This run placed 3,911 initial orders and 423 replacement limits. Of the replacements, 416 changed price. 66 sequences ended with an unfilled balance. All fills were simulated maker fills.

The engine requires a strict crossing and uses aggregate hourly volume. The candles cannot show queue priority, order acceptance, the actual amount available on the opposing side beyond the limit, or the effect of this strategy’s own orders on price. Both lower-volume replays retain the same crossing assumption. Actual fills and losses could differ substantially.

## How it trades

1. **Select and rank.** Each month, take the top 30 contracts by prior 30-day quote volume among eligible names with 60 days of candles and funding. Each day divide the midnight close by the highest high of the last 60 days. Add 0.04 to yesterday's long ranks and subtract 0.04 from yesterday's shorts, even while the strategy is flat. Unranked names get no adjustment. This discourages marginal reversals.
2. **Size.** Go long the top half and short the bottom half. Omit an odd middle name. Allocate 125% of the account per side in proportion to inverse sample standard deviation of 30 daily returns. Omit today's pair if either side has zero total weight. Average seven daily targets, counting absent weights as zero. Missing daily bars reset the affected contract's history.
3. **Add BTC and ETH exposure.** Add 15.625% of the account long in BTC and the same in ETH to whatever the book holds in them.
4. **Control exposure.** Each consecutive BTC daily close above its 100-day average increases exposure by one seventh to a maximum of one, for the book and the riders alike. A close at or below trend sets every target to zero. The book can drift from neutrality. There is no individual stop.
5. **Cap by volume.** Shrink any target larger than 0.75% of the coin's average daily trading value over its last 30 daily candles to that size, and request a reduction when the holding is above the cap and the target would shrink it. A trade still requires fresh prices and sufficient order size.
6. **Rebalance at 01:00 UTC.** Use the completed hourly close and current account value. Normally skip trades below 5% of equity. For long targets a fall of at least 2% from midnight narrows the threshold to 3.75% for this decision. For short targets a rise of at least 2% does the same. The rule can add to a losing trade. Full exits and cuts back to the cap bypass both thresholds.
7. **Execute.** Send reductions first. Place post-only limits one tick below the close for buys and one above for sells. Require a strict crossing and cap combined fills at 10% of bar volume. A replacement needs synchronous cancellation of the prior order.

**Settlement risk.** The daily target becomes zero if a configured settlement falls within 55 hours of midnight, so the exit from a contract that settles at 09:00 starts at 01:00 on the day before. The separate ranking check uses 27 hours, preserving other contracts' ranks until the normal exclusion. In the [EOS settlement](https://www.binance.com/en/support/announcement/detail/1e89a9ca957c4b0ca7502e60b993e201) example the exchange scheduled settlement for May 21, 2025 at 09:00 UTC, so the strategy targets zero on May 20. The calendar also contains [LEND](https://www.binance.com/en/support/announcement/detail/17595222999545348c8acdd5dc41c00a) and [FTM](https://www.binance.com/en/support/announcement/detail/aec6fcbc84b749eeab6690e6bcac2f3d). Treat the April 2026 cutoffs for DEGO, DENT and TRU as historical exclusions. The [delisting notice](https://www.binance.com/en/support/announcement/detail/d067b373496c44a4ab8d28f3e90b66ad) alone does not establish exact futures settlement times.

The eight additional historical exclusions below use 09:00 UTC in the configuration. The calendar was reconstructed retrospectively and may be incomplete.

| Contract | Notice or coverage | Configured date |
|---|---|---|
| COCOS | [May 18, 2023](https://www.binance.com/en/support/announcement/detail/45852dc155b641bc9e1c23bc41d8ded6) | May 25, 2023 |
| RNDR | [July 10, 2024](https://www.binance.com/en/support/announcement/d1f2ae8d99b24439a7a900caa9bb6b3b) | July 16, 2024 |
| MATIC | [August 28, 2024](https://www.binance.com/en/support/articles/6a6de383727f4659a3050f7982e1620f) | September 4, 2024 |
| BNX | [February 26, 2025](https://www.binance.com/en/support/announcement/2f963977c7274e0583f16f2e26987b61) | March 17, 2025 |
| ALPACA | [April 24, 2025](https://www.chaincatcher.com/en/article/2178972) | April 30, 2025 |
| HIFI | [September 29, 2025](https://u.today/binance-to-delist-perpetual-contracts-of-these-two-popular-cryptos-in-october) | October 3, 2025 |
| TON | [June 12, 2026](https://crypto.news/binance-drops-ton-ticker-as-gram-trading-starts-july-2/) | June 23, 2026 |
| VANRY | [August 3, 2026](https://fxnewsgroup.com/forex-news/cryptocurrency/binance-to-delist-acx-hft-pivx-pyr-vanry-vic/) | August 7, 2026 |

The last four rows link to press reports of the notice. LUNA is left out on purpose: its contract was settled on May 12, 2022 with a notice of the same day, so a calendar entry would use knowledge nobody had. The strategy held no LUNA then. There is no forced closing trade at shutdown. The verifier rejects stranded positions.

The [configuration](backtest.json) uses netting, 10% initial margin and 5% maintenance. The strategy can take leveraged positions and is exposed to losses on both sides of the portfolio. Each fill costs 0.10% including a spread allowance. Funding uses archived rates and the engine's last price, which can differ from an exchange mark. No random seed is needed.

## Archive and limitations

[Data.cs](Data.cs) covers 280 contracts on 75 monthly lists, with up to four prior months of warm-up and a following month for exits. It verifies 136,664 daily candles and 531,985 settlements against SHA-256 `31480862619c5773bd6b81703babe1fd25787edbb50d5f5c6d6dc1b6cd98dffd`. [Hours.cs](Hours.cs) adds 2,045,981 nonzero-volume hourly bars for selected months and the following month, stopping at November 2026. SHA-256 is `505e7cfd739fafaf89dbaae5a767095e3d5bec3dd3090aa422d18ab60d3ca679`. The optional `dotnet run -c Release --file "$d/Data.cs" -- lists` recomputes all rankings by monthly liquidity.

The reference uses static contract precision, derived from maximum daily price precision and median daily volume precision across the retrieved history. This incorporates later information. The grid comparison quotes strictly below the close for buys and above it for sells using the greatest common divisor of 30 completed days of daily OHLC prices, with the original tick as a floor and fallback. It leaves quantity steps, feed rounding and the settlement calendar unchanged. Neither case reconstructs changing exchange filters or minimum notionals.

The report shows 2,276,851.03 USDT at midnight UTC on January 1, 2025. Carrying positions forward from there, the account gained 142.68% through November 2026. These dates were also used to select the rules and settings. There is no untouched holdout.

AI tools assisted with research, code, documentation and testing.
