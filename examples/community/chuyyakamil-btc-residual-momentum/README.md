# BTC residual momentum

**Result: it made 45.7% in-sample (2021 to 2023) and lost 25.4% on the holdout (January 2024 to November 2026). Do not trade it.** The entry is a complete, tested long/short strategy and a record of an idea that failed its one out-of-sample test.

## Idea

Most of what an altcoin does is BTC. Ranking coins by their own past return therefore mostly ranks their beta. This strategy asks what is left: does a coin that has been drifting up *after its BTC part is removed* keep drifting?

Every day, for each coin, one least squares fit over the lookback window:

`coin return = alpha + beta * BTC return + residual`

That single fit supplies all four decisions.

| Output of the fit | Used for |
| --- | --- |
| t-statistic of alpha | direction: long, short or flat |
| beta | size of the BTC hedge |
| residual volatility | position size and stop distance |
| R squared, averaged over coins | regime: when BTC explains nearly everything there is little left to trade |

## Rules

Market: 16 Binance USDT perpetuals, 4h candles. BTC is the hedge; the other 15 are traded. They are the largest by December 2020 volume among contracts that already traded through October 2020, so the list uses nothing from after the test starts. EOS, delisted in May 2025, is included.

- **Entry**, at the 00:00 UTC close: long at t >= 1, short at t <= -1, while mean R squared is at most 0.60. Lookback is 90 days.
- **Exit**: t crosses zero. A closed regime gate blocks new positions and leaves open ones to this exit.
- **Size**: 15% yearly residual volatility for the book, split evenly over 15 coins, at most 10% of equity per coin. BTC takes the opposite of the summed beta. Coins plus hedge stay under 2x equity when set. A leg is resized when 30% off target, the hedge when 5% of equity off.
- **Stop**, checked every 4h: the coin has lost 4 daily residual deviations against its hedge. It may re-enter only after |t| has been under 1.
- **Brake**, checked every 4h: equity 15% under its peak closes everything for 14 days. The peak then restarts from current equity, so several falls can add up to more than 15%.
- **Missing data**: a coin without a fresh candle is closed and not traded. One missing day also keeps it out until the lookback window is complete again.

`strategy/BookRules.cs` and `strategy/MarketModel.cs` hold the signal, sizing, hedge, stop and brake rules as plain functions. `ResidualMomentumStrategy.cs` connects them to the Engine and handles re-entry, missing data and the resize bands.

## Results

100,000 USDT start. Each fill pays 0.10% of its value: 0.05% taker fee and 0.05% for slippage. Historical funding is charged. Return, drawdown and the first Sharpe are the Engine's figures (it annualises with 252 days); the second Sharpe uses 365.

| | Return | Max drawdown | Sharpe (Engine) | Sharpe (365) | Orders |
| --- | ---: | ---: | ---: | ---: | ---: |
| In-sample, 2021-01 to 2023-12 | 45.70% | 30.14% | 0.63 | 0.75 | 636 |
| **Holdout, 2024-01 to 2026-11** | **-25.36%** | **41.26%** | **-0.37** | **-0.49** | 646 |
| BTC price, holdout | 40.58% | 52.99% | | 0.48 | |
| 16 markets held equally, holdout | -33.24% | 69.43% | | 0.08 | |

`result.json` is the holdout run, shortened from the Engine's 11.6 MB output to about 160 KB. It keeps the run data, all statistics, all 155 positions and the last equity value of each day. The order, fill, account and funding tables are empty in it; `omitted` gives their row counts and SHA-256, and those of the full equity curve. To check: final balance 74,639.21 USDT, 646 orders, 658 fills, 155 positions, 4,790.43 USDT costs, -1,190.16 USDT funding, maximum drawdown 41.26%. The two holding rows are prices less costs, without funding, and their drawdowns use daily closes.

Holdout by year: 2024 +1.97%, 2025 -9.21%, 2026 to November -19.38%. By leg: short coins -51,317, long coins -10,837, BTC hedge +37,983, funding -1,190 USDT.

### How the parameters were chosen

The rules, 27 grid points and the selection rule were written down before the first backtest (`evidence/plan.md`; the date is the author's word, nothing outside proves it): lookback 30/60/90, entry 1.0/1.5/2.0, gate 0.60/0.75/off. The winner is the point with the best in-sample Sharpe averaged with its direct grid neighbours. The holdout was then run once with that point. Everything below came afterwards and changed nothing.

Three rules are missing from that text: no re-entry after a stop until |t| has been under the entry level, the brake peak restarting from current equity, and the missing-data rule. They were in the first version of the code, before any data was downloaded. The missing-data rule had the bug described below.

The in-sample case was already thin. Only 11 of 27 points made money, and the winner sits in a corner of the grid.

### Checks after the holdout

| Variant | In-sample return | Holdout return |
| --- | ---: | ---: |
| As submitted | 45.70% | -25.36% |
| No BTC removal, no hedge | -11.65% | -9.51% |
| Regime gate off | 48.24% | -23.85% |
| No stop | 57.79% | -32.14% |
| No drawdown brake | 43.41% | -25.04% |
| Zero cost | 55.58% | -25.67% |
| 0.20% per fill | 46.24% | -29.85% |
| 0.30% per fill | 39.68% | -31.69% |
| Engine's fill at the closing candle | 15.81% | -50.59% |
| Lookback 67 / 112 days | 13.96% / 34.01% | -33.98% / -3.11% |
| Entry 0.75 / 1.25 | 40.10% / 27.60% | -34.27% / -12.07% |
| Gate 0.55 / 0.65 | 42.27% / 54.24% | -16.21% / -21.88% |

- The holdout loss is not a cost problem: it is as large with free trading. The signal showed no edge there.
- 25 of the 27 grid points lose on the holdout, and the chosen one was among the worst: 22 of the other 26 did better, 4 did worse. The range is -46.9% to +3.6%, and the two winners gained 1.2% and 3.6%.
- Whether removing BTC helps is inconclusive. It gained 57 points in-sample and lost 16 on the holdout, and 16 points is inside the swings listed next.
- The gate did little in either period. The stop reduced the holdout loss and cost return in-sample.
- Results are very sensitive to small choices. Filling at the closing candle instead of the next open costs 30 points in-sample and 25 on the holdout. Moving the lookback from 90 to 112 days adds 22 points on the holdout, moving it to 67 removes 32 in-sample. A small change can move a stop or a brake by days, which is also why 0.20% cost beats 0.10% in-sample. Differences of 20 to 30 points between variants say little.

Three code changes came after the holdout had been seen. None changes a parameter of the submitted runs.

- What is saved across a live restart, plus an upper bound of 365 on the lookback.
- A bug fix for the missing-data rule. A coin whose candles stopped during the day was closed, reopened at midnight at the old price and closed again. Now it stays closed. In this data only EOS on 21 May 2025 can trigger it.
- The defaults for lookback, entry and gate now equal the submitted values. The committed configs already set all three.

After the bug fix both periods and all sweeps were run again, and after the new defaults both periods once more. The base runs are identical apart from the clock fields, and all six files in `evidence/` are unchanged.

100 backtests were run in total, not counting the identical reruns after the fix: 1 tooling run and 27 grid points in-sample, 1 holdout, then 49 holdout and 22 in-sample checks. All rows are in `evidence/`.

## Reproduce

Engine 1.0.1, commit `0cc833d`. Needs the .NET 10 SDK, Python 3.11 or later, and about 200 MB of disk for data and results (the sweeps write another 2 GB). Run from the repository root.

```sh
dotnet build -c Release examples/community/chuyyakamil-btc-residual-momentum/strategy
dotnet run -c Release --project examples/community/chuyyakamil-btc-residual-momentum/data -- data/residual-momentum examples/community/chuyyakamil-btc-residual-momentum/data/manifest.csv
dotnet run -c Release --project src/Bytex.Cli -- --plugins examples/community/chuyyakamil-btc-residual-momentum/strategy/bin/Release/net10.0 backtest --config examples/community/chuyyakamil-btc-residual-momentum/backtest.json --output ./reports
python3 examples/community/chuyyakamil-btc-residual-momentum/tools/report.py same reports/residual-momentum/result.json examples/community/chuyyakamil-btc-residual-momentum/result.json
```

The second command downloads 2,350 monthly files from data.binance.vision (allow ten minutes), checks each against Binance's checksum, and stops if the set differs from `data/manifest.csv`. The last one compares your full output with the committed file, including the hashes of the omitted tables, and must report only `elapsedSeconds, runFinished, runStarted` as different. Those three are wall-clock times, so the full file has no fixed checksum.

`result.json` itself was written from the full output with `report.py compact reports/residual-momentum/result.json OUT`.

Tests, the in-sample run, and the balance rebuilt from fills and funding:

```sh
dotnet test examples/community/chuyyakamil-btc-residual-momentum/tests
dotnet run -c Release --project src/Bytex.Cli -- --plugins examples/community/chuyyakamil-btc-residual-momentum/strategy/bin/Release/net10.0 backtest --config examples/community/chuyyakamil-btc-residual-momentum/backtest-in-sample.json --output ./reports
python3 examples/community/chuyyakamil-btc-residual-momentum/tools/report.py check reports/residual-momentum/result.json
```

The leg and year split, the two holding rows, and every file in `evidence/`:

```sh
D=examples/community/chuyyakamil-btc-residual-momentum
python3 $D/tools/report.py parts $D/result.json
python3 $D/tools/report.py hold data/residual-momentum/raw 2024-01 2026-11
python3 $D/tools/report.py hold data/residual-momentum/raw 2021-01 2023-12
python3 $D/tools/sweep.py $D/backtest-in-sample.json grid
python3 $D/tools/sweep.py $D/backtest-in-sample.json controls
python3 $D/tools/sweep.py $D/backtest-in-sample.json neighbours
python3 $D/tools/sweep.py $D/backtest.json grid
python3 $D/tools/sweep.py $D/backtest.json controls
python3 $D/tools/sweep.py $D/backtest.json neighbours
```

## No lookahead

The archive stamps candles with their open; the data tool restamps them with their close, so the strategy sees one only when it is finished. Orders go out 5 seconds after the close and fill at the open of the next candle, recorded by the Engine at that candle's close. Closing orders for a coin whose candles have stopped fill at its last known price (EOS at its delisting, and any position open when the 2022 archive gaps begin), as do the final closing orders. One test rewrites all prices after a date and checks that earlier orders stay the same; another checks the fill price against the next open.

## Limits

- One holdout of 35 months and 155 positions on correlated coins. The standard error of a yearly Sharpe ratio over three years is about 0.58, so neither the in-sample 0.75 nor the holdout -0.49 is statistically different from zero.
- The monthly archive has no candles for XRP, LTC, SUSHI, XLM, YFI and ZIL on 26 to 28 February and 1 to 2 April 2022. With a 90-day lookback these six are not traded from 26 February to 2 July 2022.
- 0.05% slippage is an assumption. There is no order book in the test.
- Funding uses the last 4h close as mark price.
- Tick and lot sizes come from the decimals in the archive, not from exchange rules at the time. Margin rates are placeholders (5% initial, 2.5% maintenance); no run was liquidated.
- For live or paper use set `fillAtNextOpen` to `false`, which sends plain market orders. That path was only backtested, never run live.
- There is no JSON version: the graph format cannot regress one instrument on another.
