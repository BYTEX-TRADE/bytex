# Dual Clearance

**How much downside did BTC and ETH absorb on the way up?** Both markets have to clear their own loss hurdle before the account can hold a crypto position. Otherwise only a positive-trending gold token is eligible. Keeping both hurdles earned +42.20% in this replay. Requiring positive returns alone earned +32.49%. Removing the market partition earned +10.96%.

![Net return with and without the downside hurdle, followed by the dates and contribution of each holding](replay.png)

## Signal

1. For each of BTC and ETH, compute its 70-day gain and its 70 daily simple returns. The hurdle is half the square root of the sum of **squared negative** daily returns. The gain must exceed the hurdle. The code checks for a positive gain and compares squared quantities.
2. When both markets pass, admit BTC, ETH, BNB and TRX. Otherwise admit only PAXG. Cash remains an option in either case. An admitted asset also needs positive 70-day growth.
3. Buy the highest squared gain divided by the sum of all squared daily returns. Sell if the holding's group loses permission, its gain becomes nonpositive, or it breaches the common trailing rule below.

The positive-only control retains the partition and replaces both loss hurdles with zero. The unrestricted control lets all five compete every day. Neither changes the sizing rule.

**A decision to inspect.** On 20 January 2025 BTC was up 26.08% over 70 days and ETH was up 1.00%. ETH's hurdle was 9.99%. Its failure allowed a PAXG entry even though both crypto returns were positive. The gold token had gained just 0.68% in the window. That trade earned 1,219.84 USDT.

PAXG accounted for 2,438.15 USDT of the 4,219.86 USDT profit. There were no BNB purchases. The final equity remained below its January 2026 peak.

## Orders and risk

Binance spot in configuration order, **BTCUSDT, ETHUSDT, BNBUSDT, TRXUSDT, PAXGUSDT**. Use a dedicated cash account with 10,000 USDT and no other holdings. Read completed hourly bars from 23 September 2024 for warmup. Trade from 1 January 2025 through 30 November 2026 UTC. The scheduled final sale is at 00:00 UTC on 1 December 2026.

- Decide at 00:00 UTC after all markets close. Resolve equal positive scores in configuration order. Hold at most one asset. Never add to it, borrow, sell short or earn interest on cash. A continuing winner can qualify again at the next decision after a sale.
- Sell on the signal rule above or a decline of at least 12% from the highest midnight close since the entry decision. This test runs once a day. A gap or delayed execution can produce a larger loss.
- Let L be the worst peak-to-trough loss among the last 71 midnight closes. The cash fraction is the smaller of 50% and `0.05 / L`. A 20% loss allows 25%. A zero estimate uses the cap. Size at the delayed close, round down to lots of 0.00001 BTC, 0.0001 ETH, 0.001 BNB, 0.1 TRX, 0.0001 PAXG and skip buys below 5 USDT. Simulated ticks are 0.00001 USDT for TRX and 0.01 USDT otherwise. Execution prices and fees can move actual cost above the nominal allocation.
- Wait one hour after each signal. A missed buy expires. An exit waits for an aligned liquid hour. A missing midnight resets signal history. The trailing check resumes at the next common midnight. Ignore provisional, stale and duplicate updates in the strategy.
- Market orders pay 10 basis points (0.10%) per fill. Use OHLC path, seed 42, zero probability of an extra tick, and a cap of 10% of hourly volume. A new buy pays halfway from close to high, a sale halfway to low. A remainder can fill at later opens. Cancel any unfinished purchase on an exit. A scheduled closing sale needs only the held market. Verify that the replay ends flat.

## What the replay shows

The [Engine report](result.json) ends flat at **14219.86077935 USDT**, after 263.25425605 USDT in commissions. 13 of 23 positions were profitable. Return is cumulative after costs. Drawdown is the largest percentage decline from any earlier peak of hourly marked equity.

| Change from the main run | Fills | Closed | Net return | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| Dual Clearance | 46 | 23 | +42.20% | 10.09% |
| Positive returns only | 43 | 21 | +32.49% | 13.22% |
| Remove partition | 40 | 20 | +10.96% | 15.62% |
| Fixed 50% sizing | 46 | 23 | +52.64% | 13.63% |
| 30 bp per fill | 46 | 23 | +36.58% | 10.73% |
| Six-hour delay | 47 | 23 | +44.03% | 8.61% |
| 30 bp and six-hour delay | 47 | 23 | +38.34% | 8.78% |
| 1% participation | 62 | 23 | +42.40% | 10.09% |
| 63 days | 39 | 19 | +41.34% | 9.62% |
| 77 days | 38 | 19 | +26.99% | 12.26% |

[Trade ledger](trades.csv) · [Scenario results](runs.csv) · [One- and two-position omissions](omissions.csv)

Omitting each completed position in turn left at least **+27.27%**. Omitting every pair in turn left at least **+14.81%**. These 276 counterfactuals hold other trade dates fixed, then resize and charge fees again. They describe concentration, with no predictions about missing a signal in real trading.

**Selection matters.** The rule is one of five choices from a retrospective search. The initial grid had 3,120 configurations, followed by 2,460 focused rows and 160 regime variations. These overlap. Nearby settings and controls also informed selection. This period was visible during selection. The fixed universe includes surviving assets. PAXG also introduces issuer risk and may be thinly traded. No queues, order book depth, taxes or exchange outages are modeled. The C# plugin accepts backtests only.

## Reproduce from the BYTEX repository root

Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Use .NET 10, Python 3.11+ with the standard library, and a POSIX shell. Tested on Linux with SDK 10.0.116. No account, API keys or additional packages are necessary. Fetching the public candles requires internet access on the first run.

```sh
sh examples/community/astrorehan-dual-clearance/verify.sh
```

The script builds the [plugin](DualClearance.cs) and CLI, runs [synthetic checks](Checks.cs), verifies the inputs, prepares the catalog and runs 11 CLI scenarios. Add `--primary` to run just the submitted replay after the synthetic checks. The full script verifies the reversed feed order and every CSV above. The [decimal reference](audit.py) derives the [signal](Signal.cs) independently from the candles, checks every order, fill, commission and hourly equity point and requires zero open inventory. The main and reversed reports must equal the saved JSON after excluding only `runStarted`, `runFinished` and `elapsedSeconds`. The 108 assertions include 17 synthetic engine paths covering late or missing bars, partial orders, canceled remainders and exits at the end.

[fetch.py](fetch.py) fetches 135 monthly [Binance spot archives](https://github.com/binance/binance-public-data) at `1h`, September 2024 through November 2026. It verifies both the publisher's and the [pinned ZIP digests](months.sha256), converts millisecond and microsecond open times to the next hourly boundary and checks [normalized digests](hourly.sha256). Each market supplies 19,704 consecutive hours. The [configuration](backtest.json) uses 19,176, including warmup.

To build and load the primary configuration manually on a fresh checkout, run the following commands. Omit the catalog build if both catalogs already exist.

```sh
ex=examples/community/astrorehan-dual-clearance
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/DualClearance.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/manual"
```

The CLI writes `$ex/obj/manual/dual-clearance/result.json`. Compare its `currencies` entry for USDT, `trades`, `fills` and `equityCurves.USDT` with the submitted report.
