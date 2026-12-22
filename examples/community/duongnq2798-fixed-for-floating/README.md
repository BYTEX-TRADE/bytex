# Fixed for floating: a funding swap built from futures

A quarterly future's premium over the perpetual is a funding rate fixed until expiry, and the perpetual pays the floating one. The strategy forecasts floating funding to expiry and, when it beats the fixed rate by more than all costs, buys the quarterly and shorts the perpetual in equal size.

**Result: it made 9.2% on the development years and lost 3.4% on a holdout that was kept back until the rules were frozen. It failed two of the four criteria set in advance.** I am submitting it as a tested idea with a negative answer, not as something to trade.

| USDT, 10 bp cost per fill | Return | Max drawdown | Sharpe | Fills | Price legs | Funding | Costs |
|---|---|---|---|---|---|---|---|
| Development, 2021-01 to 2024-12 | +9.17% | 5.93% | 0.74 | 663 | -8,027 | +22,581 | -5,381 |
| **Holdout, 2025-01 to 2026-11** | **-3.35%** | 3.98% | -0.97 | 215 | -9,079 | +7,140 | -1,723 |
| Whole run (`result.json`) | +5.51% | 5.93% | 0.35 | 878 | -17,106 | +29,720 | -7,104 |

To check in `result.json`: 878 fills, final equity 105,510.51 USDT from 100,000, maximum drawdown 6,206.25 USDT. `endingBalance` (112,205.83) leaves out the open legs, which stand at -6,695.32.

| Criterion on the holdout, fixed before it was downloaded | Result | |
|---|---|---|
| Return above zero at 10 bp per fill | -3.35% | FAIL |
| Drawdown below 10%, account halt not reached | 3.98%, no halt | PASS |
| Return not below zero at 15 bp per fill | -4.13% | FAIL |
| Sharpe ratio above the "always receive floating" control | -0.97 against -0.99 | PASS, but really a tie |

What it is good for: a worked example of dated futures against perpetuals on this engine, which none of the repository's examples covers, and evidence that funding did not go back to its 10.95% neutral rate in 2025 and 2026.

## Why it might work

Leveraged longs push funding up in bursts. Binance's funding formula has a fixed interest part of 0.01% every 8 hours, 10.95% a year, and in 2021 to 2024 funding tended to fall back towards it with a half-life of about two weeks. If the quarterly premium misprices that decay, the two rates can be traded like the legs of an interest rate swap, instead of collecting funding whenever it is high.

## Rules

| | |
|---|---|
| Market | Binance USD-M: BTCUSDT and ETHUSDT perpetuals and all 50 of their quarterly futures from 2021 to 2026 |
| Timeframe | 1-hour bars, one decision a day at 01:00 UTC, funding every 8 hours |
| Fixed rate | (quarterly / perpetual - 1) x 365 / days to expiry |
| Floating forecast | The last 14 days' funding, decaying to 10.95% a year with a 14-day half-life, averaged over the days to expiry |
| Entry | Expected carry above four fills (0.40%) plus a 0.50% hurdle, at least 21 days to expiry; the contract with the most carry |
| Exit | Expected carry below -0.40%, or 3 days before expiry |
| Roll | At expiry, into the next contract if its carry clears two fills plus the hurdle. Only the quarterly leg trades |
| Size | Each leg 50% of equity per coin, reset at each entry and roll |
| Orders | Market-to-limit at the next hour's open, both legs together, at most 5% of the contract's average hourly volume and 10% of equity an hour |

### Risk rules

| Layer | Rule | In this run |
|---|---|---|
| Strategy | Swap stop: flat after a loss of 3% of one leg, funding and costs included, then 14 days out | Twice, ETH in February and May 2021 |
| Strategy | Account halt: everything closed for good 10% below peak equity | Never |
| Strategy | Unhedged gap: the perpetual follows what the quarterly really holds, and a gap counts against the next order, so it stays within one hourly order | 6.3% of equity at most |
| Strategy | Broken leg: a gap above a tenth of a leg for 6 hours closes the swap | Never |
| Strategy | A leg above 75% of equity at the daily decision is cut back to 50% | Seven times |
| Strategy | Last day of a contract: what is left is sold whole, if it still trades | Never; the closest was 1.8 days |
| Strategy | No trade in a contract that did not trade in the hour just closed | Delayed some entries by hours |
| Engine (`orderPolicy`) | No new order above 300% gross exposure, 10% daily loss limit, 8 positions, 6 working orders | No order refused |

Each strategy rule has a unit test that fails when the rule is removed. The engine's loss limit does not see funding and can mark one leg an hour before the other, so it is a wide backstop. The strategy's own halt counts everything.

## Reproduce

Needs only the .NET 10 SDK and internet access. Run from the repository root; the same lines work in PowerShell if the first one is written `$E = "examples/..."`.

```sh
E=examples/community/duongnq2798-fixed-for-floating

dotnet test $E/tests/FixedForFloating.Tests.csproj -c Release
dotnet build $E/FixedForFloating.csproj -c Release -o data/fixed-for-floating/plugin
dotnet run -c Release --project $E/tool/FixedForFloating.Tool.csproj -- prepare
dotnet run -c Release --project src/Bytex.Cli -- --plugins data/fixed-for-floating/plugin --log-level Warning backtest --config $E/backtest.json --output data/fixed-for-floating/reports
dotnet run -c Release --project $E/tool/FixedForFloating.Tool.csproj -- verify
```

- `prepare` downloads 562 files (14 MB), checks each against the SHA-256 pinned in `data.sha256`, and builds a catalog in the git-ignored `data/` directory. Expect 266,148 bars, 12,960 funding rates and content digest `94d71d89...f9e028`.
- `verify` compares the fresh result with the committed one, except `runStarted`, `runFinished` and `elapsedSeconds`. It then takes only the fill rows and the catalog's prices and rates, checks that every fill is at the open after its order, and rebuilds every funding payment, the hourly equity curve and the drawdown. It prints PASS or FAIL for each check and exits non-zero on a failure.
- `study` in place of `verify` reprints the development tables below (about 4 minutes). Add `--window holdout` for the holdout ones.

The five commands took 3.5 to 12 minutes in three runs from a clean checkout on a shared 8-core Windows machine with the NuGet packages already cached, nearly all of it compiling and downloading. The backtest itself takes about 15 seconds. I have not run them on Linux.

## Does the rule add anything?

| 10 bp per fill | Development | By year 2021-24 | Max DD | Sharpe | Holdout | Holdout Sharpe |
|---|---|---|---|---|---|---|
| Shipped rule | +9.17% | 3.1, -1.3, 4.5, 2.6 | 5.93% | 0.74 | -3.35% | -0.97 |
| Control: always receive floating | +19.38% | 18.0, -2.4, 6.4, -2.5 | 9.79% | 0.65 | -3.47% | -0.99 |
| Trailing funding without the decay | +13.51% | 10.1, -2.5, 7.7, -1.9 | 9.63% | 0.51 | -0.81% | -0.33 |
| Both directions | +6.10% | -2.8, -1.3, 3.4, 6.9 | 7.82% | 0.30 | -0.74% | -0.18 |

The control picks contracts, stops and rolls like the shipped rule; only the entry, roll and exit thresholds are gone. All four rows run without the account halt, which is permanent and would cut a control short.

**Not convincingly.** On development data the rule had the smaller drawdown but half the return of always receiving floating, whose profit came almost entirely from 2021. On the holdout the two are level, and both other variants lost less.

## Cost per fill

Shipped: a 5 bp taker fee plus 5 bp assumed slippage, charged together as the venue fee. The rule always assumes 10 bp; only the charge changes here.

| Charged per fill | 5 bp | **10 bp** | 15 bp | 20 bp (double) | 25 bp | Plain market orders, 5 bp |
|---|---|---|---|---|---|---|
| Development | +12.03% | **+9.17%** | +6.37% | +3.60% | +0.94% | -12.96%, halted 2021-05 |
| Holdout | -2.57% | **-3.35%** | -4.13% | -4.91% | -5.66% | no trades after the halt |

- Since 1.0.1 the engine fills a plain market order sent after a bar closes halfway to that bar's extreme, about 8 to 40 bp here, on both legs. Orders at the next open avoid that charge, so the 5 bp of slippage stands in for it.
- The evidence for 5 bp is thin. On ten sampled contract-days between June 2023 and February 2024 the quarterlies' median half-spread was below 1 bp, but only 250 to 610 USDT stood at the best price, and a typical order here is 10,000 USDT. No day from 2021 or the holdout was sampled. Read the columns to the right for a cautious view.

## Sensitivity, development only

| Change | Return, % |
|---|---|
| Half-life 7, 10, **14**, 21, 28 days | 10.3, 9.3, **9.2**, 9.5, -1.6 (halted 2021-05) |
| Funding look-back 7, **14**, 28 days | 15.2, **9.2**, 9.2 |
| Entry hurdle 0, 0.25, **0.50**, 0.75, 1.00% | 9.9, 8.0, **9.2**, 4.3, 4.7 |
| Exit band 0, 0.2, **0.4**, 0.6, 0.8% | 4.9, 7.9, **9.2**, 11.4, 11.7 |
| Leave 2, **3**, 5, 7 days before expiry | 8.8, **9.2**, 8.4, 8.2 |
| Decide at **01**, 05, 09, 13, 17, 21 UTC | **9.2**, 8.9, 8.3, 9.7, 11.8, 7.9 |
| Swap stop 2, **3**, 5% | 8.9, **9.2**, 10.0 |

Mostly positive, with one cliff: half-life 21 survives only because the halt is at 10%. At 8% it would have stopped in 2021 and lost 1.7%; the shipped rule is the same at either. None of this protected the holdout, because every row shares the assumption that failed. Bar order cannot matter, since every fill is at an open; `highFirst` and `lowFirst` give identical fills.

## When it loses

- **When funding stays low.** The rule expects a return to 10.95% a year. In 2025 and 2026 funding averaged 2 to 5%, so it held a swap on each coin 93% of the time and paid more fixed than it received, before any costs. 2022 was the same on a smaller scale.
- **When a funding boom collapses.** In early 2021 the premium fell faster than funding came in, and three swaps lost 1.0 to 1.9% of the account each within 2 to 16 days.
- **Profit is concentrated.** One 10-day ETH swap in February 2021 made 4,255 USDT, 46% of the development profit. The best two of 17 development trades made 77%.

## Assumptions and limits

- Two coins that move together and 20 trades are a small sample. Neither the development profit (t = 1.8) nor the holdout loss (t = -1.6) is statistically strong.
- Gross exposure is about 2 times equity. Price drift took it to 3.1 for a few hours in September 2021, because the limits refuse new orders but do not shrink positions between daily decisions.
- The simulator does not deliver expired futures, so the strategy always leaves early. If a contract stopped trading for good before that, it would be stuck; a real account would be paid out at delivery.
- Free margin in the simulator ignores open gains, so the leverage setting is 10 to let rolls through.
- Two swaps are still open on 2026-11-30 and are valued at their last close. Closing them would cost about 140 USDT more.
- Both legs sit on one exchange. Exchange failure, auto-deleveraging and margin changes are not modelled.
- Orders "at the open" are a simulator convenience. Live trading would need marketable limit orders on both legs.

## How it was tested

Every choice was made on 2021 to 2024. Strategy source, configuration and criteria were then frozen, and only after that was the holdout downloaded. Two things changed later, neither to improve a result:

1. The first holdout run stopped with an error at the final close and wrote no result, so `closePositionsAtEnd` was set to false.
2. A review found that the unhedged gap could grow to a full leg, 50% of equity, if the perpetual stopped trading while the quarterly went on. It never happened in the data, but the rule promised one hourly order, so I fixed it and reran everything. The holdout went from -3.33% to -3.35%.

[RESEARCH.md](RESEARCH.md) summarises what was tried, with counts, the mistakes found on the way, and how to recover the frozen files from the shipped ones. The 34 unit tests include one that changes all data after an hour and checks that no earlier order moves, and one that fails if the funding sign is wrong.

## Data and version

Source: [Binance Vision](https://data.binance.vision), USD-M monthly 1-hour klines and funding rates, 2021-01 to 2026-11. The data belongs to Binance and is offered under its dataset terms v1.1 (CC BY-NC-SA 4.0, no redistribution), so none of it is in this directory: `data.sha256` lists paths and checksums only. If Binance reissues a file, `prepare` stops and names it. Instrument details that are not in the archive (tick and lot size, 5% initial margin) are set in `tool/Archive.cs`.

Engine commit `9a6856b`. Original work, for research only; not financial advice.
