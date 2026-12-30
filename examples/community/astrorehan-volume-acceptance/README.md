# Volume Acceptance

**Do the busiest days support a move beyond the old range?** A majority of estimated turnover must fall on days closing above that range. Giving all days equal weight reduced the return here from +31.67% to +21.79%. The seven completed positions make the estimate sensitive to individual trades.

![Net return with turnover weights and with equal day weights, with the dates of the seven positions](replay.png)

## Signal

1. Use 42 daily observations. The first 32 closing prices fix an old high and low. For each of the last ten days, sum hourly close times hourly base volume to estimate turnover in USDT. A day counts if its midnight close is strictly above the old high. This is a proxy for activity on those days. It does not locate individual trades within the range.
2. Counted days must represent **more than half** the estimated turnover over the ten days. Require today's close to exceed the high by less than the larger of 2% or three times the mean absolute daily return over all 42 days. This distance limit avoids buying far beyond the range.
3. Buy the largest qualifying turnover share on a new signal. Exit when a midnight close is at or below the midpoint of the old range as it rolls forward, or on the common trailing rule below.

The equal-days control replaces daily turnover with one. The uncapped control drops the distance limit. The price-only control keeps the distance limit, drops the volume requirement and ranks by distance above the high. With a different window, the recent block uses the whole number of days in its last quarter, rounded down.

**A decision to inspect.** On 13 July 2025 only three of ten TRX closes exceeded 0.2927 USDT, yet those days represented 57.29% of recent turnover. TRX finished 3.25% above the old high, inside the 3.84% limit. The entry earned 450.90 USDT. On 15 October BNB had 74.88% support but lost 212.53 USDT in three days.

## Orders and risk

Binance spot in configuration order, **BTCUSDT, ETHUSDT, BNBUSDT, TRXUSDT**. Use a dedicated cash account with 10,000 USDT and no other holdings. Read completed hourly bars from 23 September 2024 for warmup. Trade from 1 January 2025 through 30 November 2026 UTC. The scheduled final sale is at 00:00 UTC on 1 December 2026.

- Decide at 00:00 UTC after all markets close. Resolve equal positive scores in configuration order. Hold at most one asset. Never add to it, borrow, sell short or earn interest on cash. Only a new winner can trigger a buy. The previous decision must have selected a different market or none. Warmup and invested days count.
- Sell on the signal rule above or a decline of at least 12% from the highest midnight close since the entry decision. This test runs once a day. A gap or delayed execution can produce a larger loss.
- Let m be the mean absolute daily simple return over the same window. The cash fraction is the smaller of 50% and `0.005 / m`. A 2% mean move allows 25%. A zero estimate uses the cap. Size at the delayed close, round down to lots of 0.00001 BTC, 0.0001 ETH, 0.001 BNB, 0.1 TRX and skip buys below 5 USDT. Simulated ticks are 0.00001 USDT for TRX and 0.01 USDT otherwise. Execution prices and fees can move actual cost above the nominal allocation.
- Wait one hour after each signal. A missed buy expires. An exit waits for an aligned liquid hour. A missing midnight resets signal history. The trailing check resumes at the next common midnight. Ignore provisional, stale and duplicate updates in the strategy. Only observed hourly volume contributes to the daily estimate.
- Market orders pay 10 basis points (0.10%) per fill. Use OHLC path, seed 42, zero probability of an extra tick, and a cap of 10% of hourly volume. A new buy pays halfway from close to high, a sale halfway to low. A remainder can fill at later opens. Cancel any unfinished purchase on an exit. A scheduled closing sale needs only the held market. Verify that the replay ends flat.

## What the replay shows

The [Engine report](result.json) ends flat at **13167.20468161 USDT**, after 55.55397639 USDT in commissions. 5 of 7 positions were profitable. Return is cumulative after costs. Drawdown is the largest percentage decline from any earlier peak of hourly marked equity.

| Change from the main run | Fills | Closed | Net return | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| Volume Acceptance | 14 | 7 | +31.67% | 8.74% |
| Equal day weights | 18 | 9 | +21.79% | 8.41% |
| Remove distance cap | 12 | 6 | +24.56% | 6.07% |
| Price only | 16 | 8 | +24.03% | 8.46% |
| Fixed 50% sizing | 14 | 7 | +47.25% | 16.61% |
| 30 bp per fill | 14 | 7 | +30.39% | 8.91% |
| Six-hour delay | 14 | 7 | +31.96% | 8.25% |
| 30 bp and six-hour delay | 14 | 7 | +30.68% | 8.49% |
| 1% participation | 14 | 7 | +31.67% | 8.74% |
| 35 days | 16 | 8 | +27.98% | 8.43% |
| 49 days | 14 | 7 | +18.23% | 7.44% |

[Trade ledger](trades.csv) · [Scenario results](runs.csv) · [One- and two-position omissions](omissions.csv)

Omitting each completed position in turn left at least **+19.93%**. Omitting every pair in turn left at least **+11.13%**. These 28 counterfactuals hold other trade dates fixed, then resize and charge fees again. They describe concentration, with no predictions about missing a signal in real trading.

**Selection matters.** The rule is one of five choices from a retrospective search. The initial grid had 3,120 configurations, followed by 2,460 focused rows and 160 regime variations. These overlap. Nearby settings and controls also informed selection. This period was visible during selection. The fixed universe includes surviving assets. No queues, order book depth, taxes or exchange outages are modeled. The C# plugin accepts backtests only.

## Reproduce from the BYTEX repository root

Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Use .NET 10, Python 3.11+ with the standard library, and a POSIX shell. Tested on Linux with SDK 10.0.116. No account, API keys or additional packages are necessary. Fetching the public candles requires internet access on the first run.

```sh
sh examples/community/astrorehan-volume-acceptance/verify.sh
```

The script builds the [plugin](VolumeAcceptance.cs) and CLI, runs [synthetic checks](Checks.cs), verifies the inputs, prepares the catalog and runs 12 CLI scenarios. Add `--primary` to run just the submitted replay after the synthetic checks. The full script verifies the reversed feed order and every CSV above. The [decimal reference](audit.py) derives the [signal](Signal.cs) independently from the candles, checks every order, fill, commission and hourly equity point and requires zero open inventory. The main and reversed reports must equal the saved JSON after excluding only `runStarted`, `runFinished` and `elapsedSeconds`. The 108 assertions include 17 synthetic engine paths covering late or missing bars, partial orders, canceled remainders and exits at the end.

[fetch.py](fetch.py) fetches 108 monthly [Binance spot archives](https://github.com/binance/binance-public-data) at `1h`, September 2024 through November 2026. It verifies both the publisher's and the [pinned ZIP digests](months.sha256), converts millisecond and microsecond open times to the next hourly boundary and checks [normalized digests](hourly.sha256). Each market supplies 19,704 consecutive hours. The [configuration](backtest.json) uses 19,176, including warmup.

To build and load the primary configuration manually on a fresh checkout, run the following commands. Omit the catalog build if both catalogs already exist.

```sh
ex=examples/community/astrorehan-volume-acceptance
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/VolumeAcceptance.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/manual"
```

The CLI writes `$ex/obj/manual/volume-acceptance/result.json`. Compare its `currencies` entry for USDT, `trades`, `fills` and `equityCurves.USDT` with the submitted report.
