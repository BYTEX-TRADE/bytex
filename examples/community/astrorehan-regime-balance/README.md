# Regime Balance

**Can a coin earn its return on both sides of a Bitcoin trend?** Split 28 daily returns by the state of BTC at each close. Compounding each group separately produced +53.67% in this replay. Pooling all 28 returns produced +24.92%. Moving the BTC classification back one day cut the result to +18.80%.

![Net return of the two-group rule and the pooled control above a timeline of holdings](replay.png)

## Signal

1. For each of the last 28 completed days, compare that day's BTC close to its close seven days earlier. Assign the day's return to the rising group if BTC is higher and to the other group otherwise. The overlapping weeks label daily returns. Each daily return enters exactly one group.
2. For each candidate, multiply its one-day price ratios within each group and subtract one. An empty group earns zero. The smaller of these two returns is the score. A market must have gained in both groups to qualify.
3. Buy the highest strictly positive score. Exit when the holding's pooled 28-day return is zero or negative, or on the common trailing rule below. Losing support in just one group blocks a fresh entry, but does not force an exit.

The first seven observations provide extra history for the lagged control. Both versions read 36 midnight closes. Classification uses information available when the decision is made. The lagged control asks whether the result survives knowing each label **before** the day whose return it classifies.

**A decision to inspect.** On 13 August 2026 BNB had gained 1.06% on the 15 days when BTC's week was positive and 4.04% on the remaining 13. The weaker group still cleared zero. The resulting trade earned 1,339.83 USDT. On 26 July ETH qualified with just 0.048% in the weaker group and ultimately lost 7.73 USDT. No BTC purchase occurred in the main run. The reference asset also helps define its own eligibility.

## Orders and risk

Binance spot in configuration order, **BTCUSDT, ETHUSDT, BNBUSDT, TRXUSDT, PAXGUSDT**. Use a dedicated cash account with 10,000 USDT and no other holdings. Read completed hourly bars from 23 September 2024 for warmup. Trade from 1 January 2025 through 30 November 2026 UTC. The scheduled final sale is at 00:00 UTC on 1 December 2026.

- Decide at 00:00 UTC after all markets close. Resolve equal positive scores in configuration order. Hold at most one asset. Never add to it, borrow, sell short or earn interest on cash. A continuing winner can qualify again at the next decision after a sale.
- Sell on the signal rule above or a decline of at least 12% from the highest midnight close since the entry decision. This test runs once a day. A gap or delayed execution can produce a larger loss.
- Let m be the mean absolute daily simple return over the same window. The cash fraction is the smaller of 50% and `0.005 / m`. A 2% mean move allows 25%. A zero estimate uses the cap. Size at the delayed close, round down to lots of 0.00001 BTC, 0.0001 ETH, 0.001 BNB, 0.1 TRX, 0.0001 PAXG and skip buys below 5 USDT. Simulated ticks are 0.00001 USDT for TRX and 0.01 USDT otherwise. Execution prices and fees can move actual cost above the nominal allocation.
- Wait one hour after each signal. A missed buy expires. An exit waits for an aligned liquid hour. A missing midnight resets signal history. The trailing check resumes at the next common midnight. Ignore provisional, stale and duplicate updates in the strategy.
- Market orders pay 10 basis points (0.10%) per fill. Use OHLC path, seed 42, zero probability of an extra tick, and a cap of 10% of hourly volume. A new buy pays halfway from close to high, a sale halfway to low. A remainder can fill at later opens. Cancel any unfinished purchase on an exit. A scheduled closing sale needs only the held market. Verify that the replay ends flat.

## What the replay shows

The [Engine report](result.json) ends flat at **15367.46890324 USDT**, after 137.32831176 USDT in commissions. 8 of 13 positions were profitable. Return is cumulative after costs. Drawdown is the largest percentage decline from any earlier peak of hourly marked equity.

| Change from the main run | Fills | Closed | Net return | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| Regime Balance | 26 | 13 | +53.67% | 9.66% |
| One pooled return | 46 | 23 | +24.92% | 12.83% |
| Classify one day earlier | 40 | 20 | +18.80% | 11.65% |
| Fixed 50% sizing | 26 | 13 | +54.39% | 10.64% |
| 30 bp per fill | 26 | 13 | +50.17% | 9.83% |
| Six-hour delay | 28 | 13 | +57.73% | 8.27% |
| 30 bp and six-hour delay | 28 | 13 | +54.13% | 8.43% |
| 1% participation | 49 | 13 | +53.68% | 9.66% |
| 21 days | 37 | 17 | +72.48% | 9.44% |
| 35 days | 26 | 13 | +45.71% | 8.62% |

[Trade ledger](trades.csv) · [Scenario results](runs.csv) · [One- and two-position omissions](omissions.csv)

Omitting each completed position in turn left at least **+40.28%**. Omitting every pair in turn left at least **+29.28%**. These 91 counterfactuals hold other trade dates fixed, then resize and charge fees again. They describe concentration, with no predictions about missing a signal in real trading.

**Selection matters.** The rule is one of five choices from a retrospective search. The initial grid had 3,120 configurations, followed by 2,460 focused rows and 160 regime variations. These overlap. Nearby settings and controls also informed selection. This period was visible during selection. The fixed universe includes surviving assets. PAXG also introduces issuer risk and may be thinly traded. No queues, order book depth, taxes or exchange outages are modeled. The C# plugin accepts backtests only.

## Reproduce from the BYTEX repository root

Engine 1.0.1 at `0cc833dadc17d5e616a2109f1c7f184541184ab8`. Use .NET 10, Python 3.11+ with the standard library, and a POSIX shell. Tested on Linux with SDK 10.0.116. No account, API keys or additional packages are necessary. Fetching the public candles requires internet access on the first run.

```sh
sh examples/community/astrorehan-regime-balance/verify.sh
```

The script builds the [plugin](RegimeBalance.cs) and CLI, runs [synthetic checks](Checks.cs), verifies the inputs, prepares the catalog and runs 11 CLI scenarios. Add `--primary` to run just the submitted replay after the synthetic checks. The full script verifies the reversed feed order and every CSV above. The [decimal reference](audit.py) derives the [signal](Signal.cs) independently from the candles, checks every order, fill, commission and hourly equity point and requires zero open inventory. The main and reversed reports must equal the saved JSON after excluding only `runStarted`, `runFinished` and `elapsedSeconds`. The 106 assertions include 17 synthetic engine paths covering late or missing bars, partial orders, canceled remainders and exits at the end.

[fetch.py](fetch.py) fetches 135 monthly [Binance spot archives](https://github.com/binance/binance-public-data) at `1h`, September 2024 through November 2026. It verifies both the publisher's and the [pinned ZIP digests](months.sha256), converts millisecond and microsecond open times to the next hourly boundary and checks [normalized digests](hourly.sha256). Each market supplies 19,704 consecutive hours. The [configuration](backtest.json) uses 19,176, including warmup.

To build and load the primary configuration manually on a fresh checkout, run the following commands. Omit the catalog build if both catalogs already exist.

```sh
ex=examples/community/astrorehan-regime-balance
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/RegimeBalance.csproj" -c Release -m:1
python3 -B "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex"
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/manual"
```

The CLI writes `$ex/obj/manual/regime-balance/result.json`. Compare its `currencies` entry for USDT, `trades`, `fills` and `equityCurves.USDT` with the submitted report.
