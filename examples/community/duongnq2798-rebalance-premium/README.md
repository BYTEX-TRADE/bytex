# A volatility-managed coin basket, and what rebalancing it is worth

The strategy holds the twelve most traded Binance spot coins, gives calm coins more weight, sizes the whole basket to 25% yearly volatility and halves it in a deep drawdown. It is built as a ladder of six runs that differ by one rule each, so every rule has to show what it adds, starting with the one everybody recommends: **rebalancing**.

| | Development 2020-2023 | Holdout 2024-01 to 2026-11, run once |
| --- | --- | --- |
| **Submitted basket, after costs** | **+166.7%**, Sharpe 1.11, max drawdown 34.4% | **+4.4%**, Sharpe 0.18, max drawdown 28.7% |
| BTC and cash at about the same volatility, no costs | +136.8%, Sharpe 0.98, max drawdown 39.0% | +28.0%, Sharpe 0.48, max drawdown 30.4% |
| Rebalancing against holding the same coins* | textbook +86, measured **-44** | textbook +45, measured **-9** |

*100 x log growth, the natural logarithm of end over start.

1. **There was no rebalancing premium.** Putting the coins back to equal weights earned less than leaving them alone.
2. **The risk rules did their job.** They cut the drawdown from 87% to 34% and from 74% to 29%, mostly by holding less: on average 34% of equity was in coins.
3. **The basket did not beat BTC in the holdout.** Half BTC and half cash carried the same risk and earned more.

## Why it exists

"Rebalance volatile assets and collect the volatility" is common advice. The textbook premium is half the gap between the average coin's variance and the basket's variance (Fernholz and Shay 1982, Booth and Fama 1992). It is correct, but it is measured against the log growth of the *average coin*, which nobody can hold. Buying the coins and doing nothing also beats that average, because winners grow into larger weights: by 192 points in development, against 147 for daily rebalancing. Only the difference is money:

| 100 x log growth | 2020 | 2021 | 2022 | 2023 | **Dev.** | 2024 | 2025 | 2026* | **Holdout** |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Textbook premium | +17.3 | +33.3 | +22.9 | +12.8 | **+86.3** | +17.0 | +15.8 | +11.8 | **+44.5** |
| Daily rebalancing less holding, exact, no costs | -2.6 | -4.7 | -22.8 | -15.2 | -45.4 | -9.2 | -10.4 | +1.7 | -17.9 |
| **Measured in the Engine, bands and fees included** | +1.5 | -10.0 | -21.3 | -14.6 | **-44.4** | -4.4 | -7.0 | +2.4 | **-8.9** |

*January to November. Fees explain about one point of the 44 and half a point of the 9; the rest comes from selling winners that kept winning and buying losers that kept losing. The daily difference is not statistically significant (t = -1.6 and -0.5), so the safe claim is "no sign of a premium", not "rebalancing always loses".

## The strategy

Binance spot in USDT, 4-hour candles, long only, no leverage. One decision a day at 00:00 UTC.

| Part | Rule |
| --- | --- |
| Universe | Each 1 January, the 12 USDT pairs with the largest traded value in the previous October-December, from every pair in the archive, delisted ones included (LUNA is in for 2022). A pair must have traded in all three months. No stablecoins, fiat, gold or leveraged tokens. |
| Entry | A coin gets a weight proportional to 1 / its 60-day volatility, at most 20%. |
| Size | All weights are scaled so that the basket's 60-day volatility, correlations included, is 25% a year. Never above 99% of equity; the rest is cash. |
| Rebalance | Only when some coin is 25% of its target *and* 1% of equity away from it. Then every gap of at least 1% of equity is traded. |
| Exit | A coin is sold when it is not selected again, on an announced end of trading (MATIC, 2024-09-09), or by the collapse guard. |
| Collapse guard | A coin that loses half its value against the median coin in 7 days is sold and stays out until the next January. |
| Drawdown brake | Exposure is halved when equity is 20% below its peak and BTC is below its 200-day average. It is restored when BTC is back above it, and the peak then restarts from that day's equity. |
| Halted coin | No candle for a day: no orders, no weight, and its value is not counted when the others are sized. |
| Engine limits | Second layer, in `orderPolicy`: exposure at most 100%, and everything is sold for good at a 50% drawdown. Neither acted on the submitted run. |

**The ladder** (`layer` in the configuration). `drift` is the control: equal parts each January and nothing in between, an announced exit aside. `rebalance` adds the band; `collapseGuard`, `inverseVolatility`, `volatilityTarget` and `drawdownBrake` follow, and the last is the submitted strategy. The comparison runs have the Engine limits removed, because the 50% stop would sell `drift` out for good in March 2020. The submitted strategy trades the same with and without them.

**Orders.** The Engine fills a plain market order sent after a candle closes halfway to that candle's extreme. The strategy uses `MarketToLimit` with `AtTheOpen` instead, which fills at the next candle's open. A timer 1 ns after midnight makes sure the last candle of every coin is known and no later one is. Sells go first; buys follow one candle later and spend only cash that has arrived.

**Costs.** 0.15% per fill: 0.10% taker fee and 0.05% assumed slippage. Spot pays no funding.

## Run it

From the repository root, Engine 1.0.1 at commit `9a6856b`, with only the .NET 10 SDK:

```bash
E=examples/community/duongnq2798-rebalance-premium
W=./data/rebalance-premium
dotnet run --project $E/tool -c Release -- prepare
dotnet build $E/strategy -c Release -o $W/plugins/rebalance-premium
dotnet run --project src/Bytex.Cli -c Release -- --plugins $W/plugins backtest --config $E/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --plugins $W/plugins backtest --config $W/study/ablation.json
dotnet run --project $E/tool -c Release -- verify
dotnet test $E/tests -c Release
```

In PowerShell the first two lines are `$E = "examples/community/duongnq2798-rebalance-premium"` and `$W = "./data/rebalance-premium"`. From an empty data directory all of it takes 5 to 7 minutes on a busy 8-core Windows desktop, including a 14 MB download; a first NuGet restore comes on top.

`verify` prints PASS or FAIL per check and exits non-zero on failure. It compares the fresh `result.json` with the submitted one except for `runStarted`, `runFinished` and `elapsedSeconds`, rebuilds the equity curve from the fills and candles alone, checks that cash never goes negative and that every fill is at an open, and recomputes `study.csv` and `premium.csv`, from which the tables here are taken.

To check by eye in `result.json` (USDT): 748 fills, `totalPnl` 178,435.47 on 100,000, `totalCommissions` 3,985.53, `maxDrawdownPercent` 34.36. `endingBalance` leaves out unrealised losses, and `sharpeRatio` uses the Engine's own sampling, so it is lower than the daily one here.

Optional: `backtest --config $W/study/robustness.json` (28 runs, about 5 minutes; `verify` then checks them too), and `tool -- universe`, which rebuilds the coin lists from about 6,100 monthly files and names the pairs the three-month rule leaves out (7 to 18 minutes; it resumes after a dropped connection).

## Results

One continuous run from 100,000 USDT on 2020-01-01: 266,732.63 at the end of 2023, 278,435.47 at the end. Sharpe ratios use daily returns, 365 days and no interest; drawdowns use 4-hour closes. The submitted run turns its equity over 0.8 times a year.

| Ladder | Dev. return | Sharpe | Max DD | **Holdout return** | Sharpe | Max DD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `drift` (control) | +484.2% | 0.96 | 87.2% | -41.8% | 0.04 | 73.9% |
| + `rebalance` | +274.7% | 0.83 | 90.5% | -46.8% | 0.02 | 75.7% |
| + `collapseGuard` | +345.8% | 0.88 | 88.9% | -46.3% | 0.03 | 75.4% |
| + `inverseVolatility` | +432.4% | 0.93 | 85.8% | -29.9% | 0.09 | 67.0% |
| + `volatilityTarget` | +148.4% | 0.97 | 43.5% | +1.8% | 0.15 | 34.7% |
| **+ `drawdownBrake` (submitted)** | **+166.7%** | **1.11** | **34.4%** | **+4.4%** | **0.18** | **28.7%** |
| submitted, double cost | +164.8% | 1.11 | 34.5% | +2.8% | 0.16 | 29.9% |
| submitted, plain market orders | +151.5% | 1.06 | 35.3% | -0.4% | 0.11 | 29.8% |
| BTC alone, no costs | +487.7% | 1.00 | 77.0% | +41.0% | 0.48 | 54.8% |

**Tighter bands lost more** (`rebalance` in development, 100 x log growth against `drift`): band 10% -55, 25% -44, 50% -39, 100% -20.

**One setting moved at a time** (submitted run, development only, Sharpe / max drawdown; as submitted 1.11 / 34.4%):

| Setting | Lower | Higher | Setting | Lower | Higher |
| --- | --- | --- | --- | --- | --- |
| Coins 8, 10 (12) | 1.18 / 35.9% | 1.18 / 34.1% | Target 20%, 30% (25%) | 1.08 / 32.3% | 1.15 / 39.6% |
| Band 10%, 50% (25%) | 1.11 / 34.6% | 1.18 / 33.5% | Guard 40%, 60% (50%) | 1.11 / 34.5% | 1.11 / 34.5% |
| Min. trade 0.5%, 2% (1%) | 1.14 / 35.1% | 1.00 / 39.3% | Brake 15%, 25% (20%) | 1.11 / 34.1% | 1.00 / 39.9% |
| Window 30, 90 days (60) | 1.04 / 40.8% | 1.00 / 34.0% | Trend 100, 150 days (200) | 0.96 / 42.6% | 0.94 / 44.5% |
| Cap 10%, 15% (20%) | 1.10 / 35.3% | 1.11 / 34.4% | | | |

## Protocol

Every choice was made on 2020-2023, in 169 runs of a rough prototype and 42 Engine runs; 35 of those were repeated after a fix to the sizing around halted coins that left the ladder unchanged. Twelve coins is not the best basket size tried; it was kept because smaller ones leave LUNA out.

Development had already shown no premium. `freeze.txt` holds the SHA-256 of the strategy, configuration, coin data and study definition, written with four pass criteria before the holdout was run, once. All four were met, but the second and the first half of the first follow almost from arithmetic and mainly check the implementation. The open questions were whether rebalancing would lose to holding overall and whether the basket would keep its risk in range; its margin over `drift`'s Sharpe ratio is too small to mean anything.

No rule or parameter was changed afterwards. Added later, as information only: the BTC rows, and the run without the three-month rule described below.

## When it loses, and what this cannot show

- **It is long crypto.** It lost 21% in 2022, 11% in 2025 and 10% in January-November 2026. BTC alone earned more in both periods, and in the holdout also at equal risk. The BTC share of the mix (37%, then 49%) is only known afterwards.
- **Few days matter.** Without its 10 best days of 1,065 the holdout is -34% instead of +4%. BNB, XRP, LINK and BTC made 77% of the total profit.
- **The brake may be luck.** With a 100 or 150-day trend it is no better than no brake.
- **The collapse guard is insurance** that paid in one event, LUNA. It also sold XRP on 29 December 2020, three days before the January selection bought it back. In the holdout it never acted. The 20% cap hardly ever binds with twelve coins.
- **The three-month rule for the coin lists flatters the result a little.** Without it BCH (renamed from BCHABC in November 2019), GRT, ORDI and PNUT replace ETC, DOT, RUNE and SHIB in the lists of 2020, 2021, 2024 and 2025. The ladder run on those lists gave the basket +172.0% in development and +2.2% in the holdout, and rebalancing against holding -43 and -17. It needs candles that are not in `dataset.csv`, so `verify` does not cover it.
- Rebalancing should pay when coins swing around a common trend and lose when a few run away. Seven calendar years of one asset class cannot settle how often each happens.
- Old lot sizes are not archived, so they are approximated from the first price. Slippage is an assumption; no order reached 10% of a candle's volume. Cash earns nothing.
- The account is margin at leverage 1 only because a cash account makes `result.json` 9 MB instead of 2.5. The run `check-cash` in the optional set trades identically.

## Data

Binance Vision, `data.binance.vision`: monthly spot 4h klines of 36 coins, 1,103 files, June 2019 to November 2026. `dataset.csv` pins one SHA-256 per coin segment, taken over the lines `<file> <sha256>` of its monthly files. Binance reused the ticker LUNAUSDT for a new coin on 2022-05-31; `prepare` ends the series at the hole before it, on 2022-05-13.

The dataset is by Binance, under the Binance Vision dataset terms v1.1 (CC BY-NC-SA 4.0): non-commercial use, and the files may not be rehosted. No market data is in this repository; `prepare` downloads it to the git-ignored `./data`. `result.json`, `study.csv` and `premium.csv` are computed from it, and those terms ask that derived work credits Binance Vision and keeps the same licence.
