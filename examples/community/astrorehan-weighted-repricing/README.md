# Weighted Repricing

**Where did the largest price moves finish?** Compare a simple average of daily closes with an average that gives more weight to days when the price moved far in either direction. The extra condition made little difference in this sample. The strategy earned +53.43% and the simple-mean control earned +52.68%.

![Nearly overlapping returns for the movement-weighted and ordinary-mean rules, with separate BNB and PAXG holding periods](replay.png)

## Signal

1. Use 71 consecutive midnight closes. For each of 70 changes, give the ending close weight equal to the absolute simple return for that day. Divide the sum of weighted closes by the sum of weights. A constant series cannot qualify.
2. Require a positive 70-day gain and a strict ordering. Today's close must exceed the weighted mean, which must exceed the simple mean of the same 70 closing marks.
3. Rank eligible markets by the square of the 70-day gain divided by the sum of squared daily returns. Only positive gains enter this ranking. Exit at or below the simple mean, or on the common trailing rule below.

The two controls remove one part of the ordering. One requires only a close above the simple mean, the other a close above the movement-weighted mean. Both keep positive momentum, the ranking and the same exit. They produced identical figures here.

**A decision to inspect.** On 4 August 2025 BNB closed at 751.21 USDT, above a movement-weighted 707.96 and an ordinary 688.84. Its 1.33% mean absolute daily move limited the purchase to 37.67% of cash. That trade earned 1,917.28 USDT. On 6 May 2026 the two means differed by only 0.61 USDT. That BNB purchase lost 145.00 USDT.

Only nine positions closed. The three PAXG positions supplied 2,441.86 USDT of profit. The modest difference between rules offers limited evidence that the extra calculation improves the result.

## Orders and risk

Binance spot in configuration order, **BNBUSDT, PAXGUSDT**. Use a dedicated cash account with 10,000 USDT and no other holdings. Read completed hourly bars from 23 September 2024 for warmup. Trade from 1 January 2025 through 30 November 2026 UTC. The scheduled final sale is at 00:00 UTC on 1 December 2026.

- Decide at 00:00 UTC after all markets close. Resolve equal positive scores in configuration order. Hold at most one asset. Never add to it, borrow, sell short or earn interest on cash. A continuing winner can qualify again at the next decision after a sale.
- Sell on the signal rule above or a decline of at least 12% from the highest midnight close since the entry decision. This test runs once a day. A gap or delayed execution can produce a larger loss.
- Let m be the mean absolute daily simple return over the same window. The cash fraction is the smaller of 50% and `0.005 / m`. A 2% mean move allows 25%. A zero estimate uses the cap. Size at the delayed close, round down to lots of 0.001 BNB, 0.0001 PAXG and skip buys below 5 USDT. Simulated ticks are 0.01 USDT. Execution prices and fees can move actual cost above the nominal allocation.
- Wait one hour after each signal. A missed buy expires. An exit waits for an aligned liquid hour. A missing midnight resets signal history. The trailing check resumes at the next common midnight. Ignore provisional, stale and duplicate updates in the strategy.
- Market orders pay 10 basis points (0.10%) per fill. Use OHLC path, seed 42, zero probability of an extra tick, and a cap of 10% of hourly volume. A new buy pays halfway from close to high, a sale halfway to low. A remainder can fill at later opens. Cancel any unfinished purchase on an exit. A scheduled closing sale needs only the held market. Verify that the replay ends flat.

## What the replay shows

The [Engine report](result.json) ends flat at **15342.69450128 USDT**, after 96.91206472 USDT in commissions. 5 of 9 positions were profitable. Return is cumulative after costs. Drawdown is the largest percentage decline from any earlier peak of hourly marked equity.

| Change from the main run | Fills | Closed | Net return | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| Weighted Repricing | 18 | 9 | +53.43% | 10.75% |
| Simple mean only | 20 | 10 | +52.68% | 10.83% |
| Weighted mean only | 20 | 10 | +52.68% | 10.83% |
| Fixed 50% sizing | 18 | 9 | +60.19% | 12.02% |
| 30 bp per fill | 18 | 9 | +51.23% | 10.97% |
| Six-hour delay | 18 | 9 | +60.04% | 9.92% |
| 30 bp and six-hour delay | 18 | 9 | +57.76% | 10.32% |
| 1% participation | 24 | 9 | +53.46% | 10.75% |
| 63 days | 24 | 12 | +47.72% | 12.36% |
| 77 days | 22 | 11 | +31.73% | 16.42% |

[Trade ledger](trades.csv) · [Scenario results](runs.csv) · [One- and two-position omissions](omissions.csv)

Omitting each completed position in turn left at least **+31.57%**. Omitting every pair in turn left at least **+18.96%**. These 45 counterfactuals hold other trade dates fixed, then resize and charge fees again. They describe concentration, with no predictions about missing a signal in real trading.

**Selection matters.** The rule is one of five choices from a retrospective search. The initial grid had 3,120 configurations, followed by 2,460 focused rows and 160 regime variations. These overlap. Nearby settings and controls also informed selection. This period was visible during selection. The fixed universe includes surviving assets. PAXG also introduces issuer risk and may be thinly traded. No queues, order book depth, taxes or exchange outages are modeled. The C# plugin accepts backtests only.

## Reproduce from the BYTEX repository root

Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Use .NET 10, Python 3.11+ with the standard library, and a POSIX shell. Tested on Linux with SDK 10.0.116. No account, API keys or additional packages are necessary. Fetching the public candles requires internet access on the first run.

```sh
sh examples/community/astrorehan-weighted-repricing/verify.sh
```

The script builds the [plugin](WeightedRepricing.cs) and CLI, runs [synthetic checks](Checks.cs), verifies the inputs, prepares the catalog and runs 11 CLI scenarios. Add `--primary` to run just the submitted replay after the synthetic checks. The full script verifies the reversed feed order and every CSV above. The [decimal reference](audit.py) derives the [signal](Signal.cs) independently from the candles, checks every order, fill, commission and hourly equity point and requires zero open inventory. The main and reversed reports must equal the saved JSON after excluding only `runStarted`, `runFinished` and `elapsedSeconds`. The 107 assertions include 17 synthetic engine paths covering late or missing bars, partial orders, canceled remainders and exits at the end.

[fetch.py](fetch.py) fetches 54 monthly [Binance spot archives](https://github.com/binance/binance-public-data) at `1h`, September 2024 through November 2026. It verifies both the publisher's and the [pinned ZIP digests](months.sha256), converts millisecond and microsecond open times to the next hourly boundary and checks [normalized digests](hourly.sha256). Each market supplies 19,704 consecutive hours. The [configuration](backtest.json) uses 19,176, including warmup.

To build and load the primary configuration manually on a fresh checkout, run the following commands. Omit the catalog build if both catalogs already exist.

```sh
ex=examples/community/astrorehan-weighted-repricing
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/WeightedRepricing.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/manual"
```

The CLI writes `$ex/obj/manual/weighted-repricing/result.json`. Compare its `currencies` entry for USDT, `trades`, `fills` and `equityCurves.USDT` with the submitted report.
