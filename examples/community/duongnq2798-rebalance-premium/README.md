# A volatility-managed coin basket, and no rebalancing premium

Hold the twelve most traded Binance spot coins, give calm coins more weight, and size the whole basket to 25% yearly volatility. Halve it when the account is 20% below its peak while BTC is below its 200-day average.

The folder is named after the question I started with: does rebalancing such a basket earn a premium? It did not. Putting the coins back to equal weights earned less than leaving them alone in both periods: +274.7% against +484.2% in development, -46.8% against -41.8% in the holdout. The difference is not statistically significant, so I claim no more than "no sign of a premium". [STUDY.md](STUDY.md) has the measurement.

| Return and maximum drawdown | Development 2020 to 2023 | Holdout 2024-01 to 2026-11, run once |
| --- | --- | --- |
| **Submitted basket**, after costs | **+166.7%**, drawdown 34.4% | **+4.4%**, drawdown 28.7% |
| The same coins, bought each January and held, after costs | +484.2%, drawdown 87.2% | -41.8%, drawdown 73.9% |
| BTC and cash at about the same volatility, BTC share chosen afterwards, no costs | +136.8%, drawdown 39.0% | +28.0%, drawdown 30.4% |

The basket did not beat BTC in the holdout: BTC alone made +41.0%, and BTC mixed with cash to about the same volatility made +28.0%. Before the holdout I froze four pass criteria on risk and on rebalancing ([list](STUDY.md#protocol)). All four were met, but none of them compares the basket with BTC, and one and a half of them mostly check the implementation.

![Growth of 100 in each period on a log scale. Holding the same coins ends highest in development after falling 87.2% from its peak, and lowest in the holdout. The submitted basket stays close to BTC and cash in development and ends below it in the holdout.](chart.svg)

The risk rules cut the drawdown from 87% to 34% and from 74% to 29%, mostly by holding less: on average 34% of equity was in coins.

## Run it

From the root of a checkout that contains this folder (it is built on Engine 1.0.1, commit `9a6856b`), with the .NET 10 SDK and a network connection:

```bash
dotnet run --project examples/community/duongnq2798-rebalance-premium/tool -c Release -- prepare
dotnet build examples/community/duongnq2798-rebalance-premium/strategy -c Release -o ./data/rebalance-premium/plugins/rebalance-premium
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/rebalance-premium/plugins backtest --config examples/community/duongnq2798-rebalance-premium/backtest.json
dotnet run --project src/Bytex.Cli -c Release -- --plugins ./data/rebalance-premium/plugins backtest --config ./data/rebalance-premium/study/ablation.json
dotnet run --project examples/community/duongnq2798-rebalance-premium/tool -c Release -- verify
dotnet test examples/community/duongnq2798-rebalance-premium/tests -c Release
```

The same lines work in PowerShell. From an empty data directory they take 5 to 7 minutes on a busy 8-core Windows desktop, including an 11 MB download; a first NuGet restore comes on top. A repeat with the data in place took 10 minutes on a fully loaded one.

On a GitHub-hosted Ubuntu 26.04 machine (4 cores, SDK 10.0.405) the six commands took 149 seconds, and every check of `verify` passed: the same result as on Windows.

The third command is the submitted run. The fourth runs the ladder below; without it, `verify` checks the submitted run only.

`verify` prints PASS or FAIL per check and exits non-zero on failure. It compares the fresh `result.json` with the submitted one except for `runStarted`, `runFinished` and `elapsedSeconds`. It rebuilds the equity curve from the fills and candles alone, and checks that cash never goes negative and that every fill is at an open. It also recomputes `study.csv` and `premium.csv`, the source of the tables here unless noted.

To check by eye in `result.json` (USDT): 748 fills, `totalPnl` 178,435.47 on 100,000, `totalCommissions` 3,985.53, `maxDrawdownPercent` 34.36.

## Rules

Binance spot in USDT, 4-hour candles, long only, no leverage. One decision a day at 00:00 UTC.

| Part | Rule |
| --- | --- |
| Universe | Each 1 January, the 12 USDT pairs with the largest traded value in the previous October to December, from every pair in the archive, delisted ones included (LUNA is in for 2022). A pair must have traded in all three months. No stablecoins, fiat, gold or leveraged tokens. |
| Entry | A coin gets a weight proportional to 1 / its 60-day volatility, at most 20%. |
| Size | All weights are scaled so that the basket's 60-day volatility, correlations included, is 25% a year. Never above 99% of equity; the rest is cash. |
| Rebalance | Only when some coin is 25% of its target *and* 1% of equity away from it. Then every gap of at least 1% of equity is traded. |
| Exit | A coin is sold when it is not selected again, on an announced end of trading (MATIC, 2024-09-09), or by the collapse guard. |
| Collapse guard | A coin that loses half its value against the median coin in 7 days is sold and stays out until the next January. |
| Drawdown brake | Exposure is halved when equity is 20% below its peak and BTC is below its 200-day average. It is restored when BTC is back above it, and the peak then restarts from that day's equity. |
| Halted coin | No candle for a day: no orders, no weight, and its value is not counted when the others are sized. |
| Engine limits | Second layer, in `orderPolicy`: exposure at most 100%, and everything is sold for good at a 50% drawdown. Neither acted on the submitted run. |

**Costs.** 0.15% per fill: 0.10% taker fee and 0.05% assumed slippage. Spot pays no funding.

**Orders.** `MarketToLimit` with `AtTheOpen` fills at the next candle's open. Sells go first; buys follow one candle later and spend only cash that has arrived.

## Evidence

Each run of the ladder (`layer` in the configuration) adds one rule to the one above it, so every rule has to show what it adds.

| Ladder | Dev. return | Sharpe | Max DD | Holdout return | Sharpe | Max DD |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `drift`: equal parts each January, then held, an announced exit aside | +484.2% | 0.96 | 87.2% | -41.8% | 0.04 | 73.9% |
| + `rebalance`: back to equal parts at the band | +274.7% | 0.83 | 90.5% | -46.8% | 0.02 | 75.7% |
| + `collapseGuard` | +345.8% | 0.88 | 88.9% | -46.3% | 0.03 | 75.4% |
| + `inverseVolatility` | +432.4% | 0.93 | 85.8% | -29.9% | 0.09 | 67.0% |
| + `volatilityTarget` | +148.4% | 0.97 | 43.5% | +1.8% | 0.15 | 34.7% |
| **+ `drawdownBrake` (submitted)** | **+166.7%** | **1.11** | **34.4%** | **+4.4%** | **0.18** | **28.7%** |
| submitted, double cost | +164.8% | 1.11 | 34.5% | +2.8% | 0.16 | 29.9% |
| submitted, plain market orders | +151.5% | 1.06 | 35.3% | -0.4% | 0.11 | 29.8% |
| BTC and cash, no costs | +136.8% | 0.98 | 39.0% | +28.0% | 0.48 | 30.4% |
| BTC alone, no costs | +487.7% | 1.00 | 77.0% | +41.0% | 0.48 | 54.8% |

<details>
<summary>How these figures are measured</summary>

One continuous run from 100,000 USDT on 2020-01-01: 266,732.63 at the end of 2023, 278,435.47 at the end. Sharpe ratios use daily returns, 365 days and no interest; drawdowns use 4-hour closes. The submitted run turns its equity over 0.8 times a year.

In `result.json`, `endingBalance` leaves out unrealised losses, and `sharpeRatio` uses the Engine's own sampling, so it is lower than the daily one here.

The comparison runs have the Engine limits removed, because the 50% stop would sell `drift` out for good in March 2020. The submitted strategy trades the same with and without them.

The Engine fills a plain market order sent after a candle closes halfway to that candle's extreme; that is why the strategy uses orders at the open. A timer 1 ns after midnight makes sure the last candle of every coin is known and no later one is.

</details>

<details>
<summary>One setting moved at a time (development only)</summary>

Sharpe / maximum drawdown. As submitted: 1.11 / 34.4%. In this table Coins, Cap and Trend move only below the submitted value; the last row was added after the freeze.

| Setting (submitted value) | Other value 1 | Other value 2 |
| --- | --- | --- |
| Coins (12) | 8: 1.18 / 35.9% | 10: 1.18 / 34.1% |
| Band (25%) | 10%: 1.11 / 34.6% | 50%: 1.18 / 33.5% |
| Minimum trade (1%) | 0.5%: 1.14 / 35.1% | 2%: 1.00 / 39.3% |
| Volatility window (60 days) | 30: 1.04 / 40.8% | 90: 1.00 / 34.0% |
| Cap per coin (20%) | 10%: 1.10 / 35.3% | 15%: 1.11 / 34.4% |
| Volatility target (25%) | 20%: 1.08 / 32.3% | 30%: 1.15 / 39.6% |
| Guard drop (50%) | 40%: 1.11 / 34.5% | 60%: 1.11 / 34.5% |
| Brake drawdown (20%) | 15%: 1.11 / 34.1% | 25%: 1.00 / 39.9% |
| Trend (200 days) | 100: 0.96 / 42.6% | 150: 0.94 / 44.5% |
| Trend, added after the freeze | 250: 1.11 / 34.5% | |

These rows, and the double-cost and market-order rows above, come from the optional runs in [STUDY.md](STUDY.md#optional-runs). `verify` checks them once those are done, except the last one, which is [described there](STUDY.md#trend-length-of-250-days-added-after-the-freeze).

</details>

**Protocol.** Every choice was made on 2020 to 2023. I then froze the strategy, configuration, coin data and study definition by SHA-256 in `freeze.txt`, together with four pass criteria, and ran the holdout once. No rule or parameter was changed afterwards. The order cannot be proven from this repository, because rules and results arrived in one commit. Run counts and what the criteria test are in [STUDY.md](STUDY.md#protocol).

## Limits

- **It is long crypto.** It lost 21% in 2022, 11% in 2025 and 10% in January to November 2026. BTC alone earned more in both periods, and in the holdout also at equal risk. The BTC share of the mix (37%, then 49%) is only known afterwards.
- **Few days and coins matter.** Without its 10 best days of 1,065 the holdout is -34% instead of +4%. BNB, XRP, LINK and BTC made 76% of the total profit.
- **The holdout gain is thin.** With plain market orders it is -0.4%.
- **The brake may be luck.** With a 100 or 150-day trend it is no better than no brake. 250 days does as well as 200, but trades the same until January 2023, so it is the same bear market again and not a second test.
- **The collapse guard is insurance** that paid in one event, LUNA. It also sold XRP on 29 December 2020, three days before the January selection bought it back. In the holdout it never acted. The 20% cap hardly ever binds with twelve coins.
- **The three-month rule for the coin lists flatters the holdout a little:** without it the basket makes +2.2% ([details](STUDY.md#the-three-month-rule)).
- Slippage is an assumption; no order reached 10% of a candle's volume. Old lot sizes are not archived, so they are approximated from the first price. Cash earns nothing.

## Data and licence

Binance Vision, `data.binance.vision`: monthly spot 4h klines of 36 coins, 1,103 files, June 2019 to November 2026, pinned by SHA-256 in `dataset.csv`. They are by Binance, under the Binance Vision dataset terms v1.1 (CC BY-NC-SA 4.0): non-commercial use, and the files may not be rehosted. No market data is in this repository; `prepare` downloads it to the git-ignored `./data`. `result.json`, `study.csv`, `premium.csv` and `chart.svg` are computed from it, and those terms ask that derived work credits Binance Vision and keeps the same licence. More in [STUDY.md](STUDY.md#data-notes).
