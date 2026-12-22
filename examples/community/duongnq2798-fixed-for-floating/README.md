# Fixed for floating: a funding swap built from futures

Buy a bitcoin or ether future that expires on a set date, and sell the same amount of the perpetual future, which never expires, so that moves in the coin's price nearly cancel out. The dated future costs a known premium that is gone by expiry; the short perpetual collects a fee called funding every 8 hours. Once a day the strategy forecasts the funding up to expiry, and it opens the trade only if the forecast beats the premium by more than 0.90%: 0.40% of costs and a 0.50% margin.

**It made 9.17% in total over the four development years, 2021 to 2024, and lost 3.35% on the holdout, the 23 months kept back until the rules were frozen.** The forecast expects funding to return to 10.95% a year, and in the holdout it stayed at 2 to 5%. It failed two of the four criteria set in advance and only tied a third, so I submit it as a tested idea with a negative answer, not as something to trade. None of the repository's own examples trades dated futures against perpetuals; this one shows how to size, roll and unwind the two legs with real funding.

| Percent of equity at the start of the window, rounded | Premium and price moves | Funding | Costs | Return | Max drawdown, % of peak |
|---|---|---|---|---|---|
| Development, 2021-01 to 2024-12 | -8.03 | +22.58 | -5.38 | **+9.17** | 5.93 |
| Holdout, 2025-01 to 2026-11 | -8.32 | +6.54 | -1.58 | **-3.35** | 3.98 |
| Whole run, in `result.json` | -17.11 | +29.72 | -7.10 | +5.51 | 5.93 |

Costs are 0.10% per fill: a 0.05% fee and 0.05% of assumed slippage.

## Reproduce

From the repository root, with the .NET 10 SDK and internet access, in sh or PowerShell. The first line needs no market data, but it compiles the engine first, which took up to 5 minutes on a busy machine.

```sh
dotnet run -c Release --project examples/community/duongnq2798-fixed-for-floating/tool -- verify --offline
dotnet test -c Release examples/community/duongnq2798-fixed-for-floating/tests
dotnet build -c Release examples/community/duongnq2798-fixed-for-floating/FixedForFloating.csproj -o data/fixed-for-floating/plugin
dotnet run -c Release --project examples/community/duongnq2798-fixed-for-floating/tool -- prepare
dotnet run -c Release --project src/Bytex.Cli -- --plugins data/fixed-for-floating/plugin --log-level Warning backtest --config examples/community/duongnq2798-fixed-for-floating/backtest.json --output data/fixed-for-floating/reports
dotnet run -c Release --project examples/community/duongnq2798-fixed-for-floating/tool -- verify
```

- `verify --offline` reads only `result.json` and `backtest.json`. It checks every commission and funding row, that price legs, funding and costs add up to the final equity, and the drawdown of the reported equity curve. It prints the table above, but it takes the split between development and holdout from that reported curve. It cannot show that the curve or the prices are real; `verify` rebuilds both from the market data.
- `prepare` downloads 562 files (13 MB), checks each against `data.sha256` and builds a catalog in the git-ignored `data/`. Expect 266148 bars, 12960 funding rates and digest `94d71d89...f9e028`. A second run keeps a finished catalog and rebuilds an interrupted one.
- `verify` checks the strategy against `freeze.sha256`, compares the fresh result with the committed one (all but `runStarted`, `runFinished` and `elapsedSeconds`), then rebuilds fill prices, funding and hourly equity from the catalog. Any FAIL line gives a non-zero exit code.

Four runs from a clean checkout took 3.5 to 14 minutes on a shared 8-core Windows machine with NuGet packages cached, the first three without `verify --offline`. Most of that is compiling and downloading; the backtest itself takes 12 to 20 seconds.

On a GitHub-hosted Ubuntu 26.04 machine (4 cores, SDK 10.0.405) the six commands took 85 seconds, and every check of `verify` passed: the same result as on Windows.

To check by eye in `result.json`: 878 fills, final equity 105,510.51 USDT from 100,000, maximum drawdown 6,206.25 USDT, Sharpe ratio 0.35 for the whole run. `endingBalance` (112,205.83) leaves out the open legs, worth -6,695.32.

## Idea

Leveraged buyers push funding up in bursts. In 2021 to 2024 it tended to fall back towards 10.95% a year, the fixed part of Binance's funding formula, with a half-life of about two weeks. If the quarterly premium misprices that decay, the two rates can be traded like the legs of an interest rate swap.

## Rules

| | |
|---|---|
| Market | Binance USD-M: BTCUSDT and ETHUSDT perpetuals and all 50 of their quarterly futures from 2021 to 2026 |
| Timeframe | 1-hour bars, one decision a day at 01:00 UTC |
| Fixed rate | (quarterly / perpetual - 1) x 365 / days to expiry |
| Floating forecast | The last 14 days' funding, decaying to 10.95% a year with a 14-day half-life, averaged over the days to expiry |
| Entry | Expected carry (forecast minus fixed rate, to expiry) above four fills (0.40%) plus a 0.50% hurdle, at least 21 days to expiry; the contract with the most carry |
| Exit | Expected carry below -0.40%, or 3 days before expiry |
| Roll | At expiry, into the next contract if its carry clears two fills plus the hurdle. Only the quarterly leg trades |
| Size | Each leg 50% of equity per coin, reset at each entry and roll |
| Orders | Market-to-limit at the next hour's open, both legs together, at most 5% of the contract's average hourly volume and 10% of equity an hour |

| Risk rule | In this run |
|---|---|
| Swap stop: flat after a loss of 3% of one leg, funding and costs included, then 14 days out | Twice, ETH in February and May 2021 |
| Account halt: everything closed for good 10% below peak equity | Never |
| Unhedged gap: the perpetual follows what the quarterly really holds, within one hourly order | 6.3% of equity at most |
| Broken leg: a gap above a tenth of a leg for 6 hours closes the swap | Never |
| A leg above 75% of equity at the daily decision is cut back to 50% | Seven times |
| Last day of a contract: what is left is sold whole | Never; the closest was 1.8 days |
| No trade in a contract that did not trade in the hour just closed | Delayed some entries by hours |
| Engine backstop (`orderPolicy`): 300% gross exposure, 10% daily loss, 8 positions, 6 working orders | No order refused |

Each strategy rule has a test that fails when the rule is removed. The engine's loss limit does not see funding and can mark one leg an hour before the other, so it is only a wide backstop; the strategy's own halt counts everything.

## Why it lost

![Average funding by year for BTC and ETH against the 10.95% the forecast assumed. 2021 was far above it, 2024 slightly above, and 2022, 2023, 2025 and 2026 below.](chart.svg)

In 2025 and 2026 funding stayed at 2 to 5% a year. The rule kept expecting 10.95%, held a swap on each coin 93% of the time, and paid more fixed than it received, before any costs.

| Criterion on the holdout, fixed before it was downloaded | Result | |
|---|---|---|
| Return above zero at 0.10% per fill | -3.35% | FAIL |
| Drawdown below 10%, account halt not reached | 3.98%, no halt | PASS |
| Return not below zero at 0.15% per fill | -4.13% | FAIL |
| Sharpe ratio above the "always receive floating" control | -0.97 against -0.99 | PASS, but really a tie |

## Does the rule add anything?

| | Development | By year 2021-24 | Max drawdown | Sharpe | Holdout | Holdout Sharpe |
|---|---|---|---|---|---|---|
| Shipped rule | +9.17% | 3.1, -1.3, 4.5, 2.6 | 5.93% | 0.74 | -3.35% | -0.97 |
| Control: always receive floating | +19.38% | 18.0, -2.4, 6.4, -2.5 | 9.79% | 0.65 | -3.47% | -0.99 |
| Trailing funding without the decay | +13.51% | 10.1, -2.5, 7.7, -1.9 | 9.63% | 0.51 | -0.81% | -0.33 |
| Both directions | +6.10% | -2.8, -1.3, 3.4, 6.9 | 7.82% | 0.30 | -0.74% | -0.18 |

**Not convincingly.** On development data the control made twice as much. It earned 18.0 points in 2021; from 2022 to 2024 the rule made about 5.9% and the control about 1.2%. So the rule had a smaller drawdown and leaned less on one boom, but did not earn more. On the holdout the two are level, and both other variants lost less.

The control picks contracts, stops and rolls like the shipped rule; only the entry, roll and exit thresholds are gone. All rows run without the account halt, which would cut a control short for good.

<details>
<summary>Cost per fill: with plain market orders the result is gone</summary>

The rule always assumes 0.10%; only the charge changes here. `study` in place of `verify` reprints this table, the one above and the one below on development data (about 4 minutes); add `--window holdout` for the holdout.

| Charged per fill | 0.05% | **0.10%** | 0.15% | 0.20% (double) | 0.25% | Plain market orders, 0.05% |
|---|---|---|---|---|---|---|
| Development | +12.03% | **+9.17%** | +6.37% | +3.60% | +0.94% | -12.96%, halted 2021-05 |
| Holdout | -2.57% | **-3.35%** | -4.13% | -4.91% | -5.66% | no trades after the halt |

- Since 1.0.1 the engine fills a plain market order sent after a bar closes halfway to that bar's extreme, about 0.08 to 0.40% here, on both legs. Orders at the next open avoid that charge, so the 0.05% of slippage stands in for it.
- The evidence for 0.05% is thin. On ten sampled contract-days between June 2023 and February 2024 the quarterlies' median half-spread was below 0.01%, but only 250 to 610 USDT stood at the best price, and a typical order here is 10,000 USDT. No day from 2021 or the holdout was sampled. Read the columns to the right for a cautious view.

</details>

<details>
<summary>Sensitivity on development data: mostly positive, with one cliff</summary>

| Change | Return, % |
|---|---|
| Half-life 7, 10, **14**, 21, 28 days | 10.3, 9.3, **9.2**, 9.5, -1.6 (halted 2021-05) |
| Funding look-back 7, **14**, 28 days | 15.2, **9.2**, 9.2 |
| Entry hurdle 0, 0.25, **0.50**, 0.75, 1.00% | 9.9, 8.0, **9.2**, 4.3, 4.7 |
| Exit band 0, 0.2, **0.4**, 0.6, 0.8% | 4.9, 7.9, **9.2**, 11.4, 11.7 |
| Leave 2, **3**, 5, 7 days before expiry | 8.8, **9.2**, 8.4, 8.2 |
| Decide at **01**, 05, 09, 13, 17, 21 UTC | **9.2**, 8.9, 8.3, 9.7, 11.8, 7.9 |
| Swap stop 2, **3**, 5% | 8.9, **9.2**, 10.0 |

Half-life 21 survives only because the halt is at 10%. At 8% it would have stopped in 2021 and lost 1.7%; the shipped rule is the same at either. None of this protected the holdout, because every row shares the assumption that failed. Bar order cannot matter, since every fill is at an open; `highFirst` and `lowFirst` give identical fills.

</details>

<details>
<summary>How it was tested, and the two changes made after the freeze</summary>

Every choice was made on 2021 to 2024. Strategy source, configuration and criteria were then frozen, and only after that was the holdout downloaded. Two things changed later, neither to improve a result:

1. The first holdout run stopped with an error at the final close and wrote no result, so `closePositionsAtEnd` was set to false.
2. A review found that the unhedged gap could grow to a full leg, 50% of equity, if the perpetual stopped trading while the quarterly went on. It never happened in the data, but the rule promised one hourly order, so I fixed it and reran everything. The holdout went from -3.33% to -3.35%.

Undoing these two edits gives back the frozen hashes of `backtest.json` and `SwapBook.cs`, and the other four frozen files are unchanged. `verify` checks this and prints a line for each file. The hashes cannot prove the order of events, because the frozen hashes and the holdout result reached Git in the same commit.

There are 58 tests. One changes all data after an hour and checks that no earlier order moves, and one fails if the funding sign is wrong. Others spoil a copy of the result, or of a frozen file, and check that `verify --offline` or the frozen-file check notices. The full `verify` has no unit test for its checks against the market data. [RESEARCH.md](RESEARCH.md) lists what was tried, with counts, and the mistakes found on the way.

</details>

## Limits

- **It loses when funding stays low**, as in the holdout and in 2022, and when a boom collapses: in early 2021 three swaps lost 1.0 to 1.9% of the account each within 2 to 16 days.
- **Profit is concentrated.** One 10-day ETH swap in February 2021 made 46% of the development profit, and the best two of 17 trades made 77%.
- **The sample is small**: two coins that move together and 20 trades. Neither the development profit (t = 1.8) nor the holdout loss (t = -1.6) is statistically strong.
- **Fills at the open are a simulator convenience.** With plain market orders development ends at -12.96%.
- Gross exposure is about 2 times equity. Price drift took it to 3.1 for a few hours in September 2021, because the limits do not shrink a position between daily decisions.
- Both legs sit on one exchange. Its failure, auto-deleveraging and margin changes are not modelled.

<details>
<summary>Smaller limits of the simulation</summary>

- The simulator does not deliver expired futures, so the strategy always leaves early. A contract that stopped trading for good before that would be stuck; a real account would be paid out at delivery.
- Free margin in the simulator ignores open gains, so the leverage setting is 10 to let rolls through.
- Live trading would need marketable limit orders on both legs.
- Tick size, lot size and the 5% initial margin are not in the archive; they are set in `tool/Archive.cs`.
- Two swaps are still open on 2026-11-30 and are valued at their last close. Closing them would cost about 140 USDT more.

</details>

## Data and version

[Binance Vision](https://data.binance.vision), USD-M monthly 1-hour klines and funding rates, 2021-01 to 2026-11. The data belongs to Binance (dataset terms v1.1, CC BY-NC-SA 4.0, no redistribution), so `data.sha256` lists paths and checksums only. If Binance reissues a file, `prepare` stops and names it.

Engine 1.0.1, commit `9a6856b`. Original work, for research only; not financial advice.
