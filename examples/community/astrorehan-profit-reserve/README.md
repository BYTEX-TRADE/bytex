# Profit Reserve

When a trend strategy has a good year, how much of that gain should it put back at risk?

This example uses three price channels to decide when to hold spot and a separate cash rule to decide how much to hold. You can turn off the cash rule without changing a single signal. **Keeping 40% of peak profits in reserve reduced maximum drawdown in 82 of 84 rolling two-year BTC windows. It improved ending cash in only 18.**

![BTC account values and worst hourly drawdowns within each month, with the same three channel signals](evidence/paths.svg)

## Check the result

[The original test plan](PROTOCOL.md), [C# implementation](Reserve.cs) and [scenario definitions](scenarios.py) were pushed in [the first commit](https://github.com/astrorehan/bytex/commit/dd6cbaab2627dcd7118f5a3c51da81acac3d9870) before retrieving the archives for this test. Earlier projects used some of the same markets. All of this is historical evidence.

For a short review, start with [the submitted 2020 backtest](backtest.json) and its [saved result](result.json). The account starts flat with 100,000 USDT. Across 8,767 BTC hourly observations it fills 19 orders, pays 612.24984711 USDT, closes both positions and finishes at **244,597.07614599 USDT** with 14.93% maximum drawdown. One of those positions accounts for the entire net gain. This single year is a convenient reproduction case and an unusually profitable one. Fresh starts in 2018 and 2022 lost 24.08% and 20.21% respectively.

### Three tests fixed before the run

The primary series is Binance BTCUSDT from January 2018 through November 2026 inclusive. Each return below is cumulative, after costs. Drawdown measures the drop from the highest equity seen so far, sampled on hourly closes.

| Test | Finding |
| --- | --- |
| Reduce full-period drawdown against the same rule without a reserve | **Pass.** 38.90% fell to 31.52%. Ending cash fell from 1,464,474 to 794,949 USDT. |
| Exceed +195.4% return while keeping drawdown below 29.78% | **Fail.** +694.95% cleared the return threshold. Drawdown missed by 1.74 percentage points. |
| Reduce drawdown in more than half of 84 rolling windows | **Pass.** 82 lower, two ties and zero higher. Median drawdown fell from 30.12% to 24.24%. |

The second test uses [published BTC results](https://github.com/BYTEX-TRADE/bytex/pull/3844) as fixed thresholds. That experiment targets a rolling 30-day floor and uses different execution rules. I did not rerun its code. Profit Reserve allows much deeper short-term losses. Its worst drop from a trailing 30-day peak was **24.54%**, on 17 July 2019.

### What the reserve costs

| BTC rule | Fills | Return | Maximum drawdown | Fees in USDT |
| --- | ---: | ---: | ---: | ---: |
| Same channels, no reserve | 153 | +1,364.47% | 38.90% | 38,217 |
| **40% reserve, primary** | **164** | **+694.95%** | **31.52%** | **14,655** |
| 40% reserve, 30 bp per fill | 164 | +648.45% | 32.04% | 42,299 |
| 40% reserve, six-hour delay | 162 | +701.65% | 32.43% | 14,665 |
| Rebalance to 40% in BTC | 67 | +183.36% | 43.86% | 770 |
| Buy 40% once and hold | 2 | +132.50% | 59.40% | 213 |
| Buy 95% once and hold | 2 | +314.70% | 78.39% | 506 |

The passive controls start at the first scheduled execution. All runs close at the final timestamp. On ETHUSDT the primary rule returned +783.33% with 39.86% drawdown. The same signals without a reserve returned +1,649.00% with 48.95% drawdown.

**Exploratory runs.** After seeing the full BTC result, I ran the other reserve fractions from the rolling grid over the entire BTC and ETH histories. The 60% variant returned +506.21% with 29.46% BTC drawdown. At 30 bp its drawdown moved to 30.23%, above the comparison threshold. At six hours it reached 29.68%. The original 40% configuration remains the submission. See [all 27 engine reports in one table](evidence/engine.csv), including the annual resets and all exploratory runs.

## How to trade the rule

At each available 00:00 UTC close, compare the price with the **previous** 28, 63 and 112 midnight closes. Each window has its own switch. It stays off until it has enough history. For each switch, let the prior minimum be L and the prior range be W.

- Switch off at or below L + 0.35 W. Otherwise switch on at or above L + 0.80 W. In between, keep the old state. In a flat window the price must rise to switch on.
- Record the highest equity seen at a midnight observation, starting at initial cash. Reserve 40% of that high's gain over initial cash. The reserve target never falls.
- Each active switch targets 30% of the equity left after reserving cash. With initial cash of 100,000, peak equity of 160,000 and current equity of 140,000, the reserve is 24,000. Two switches target 69,600 in spot. Three target 104,400.
- Skip changes smaller than 5% of equity except when leaving the position entirely or short of the reserve. Freeze the target in USDT. At the next hourly close, size the difference using that close and round down to a whole lot. Buy sizing leaves a 3% buffer on spendable cash. A missed execution hour or a zero-volume execution bar discards the pending order.
- Use a dedicated cash account and a single long position. Sells are reduce-only. There is no shorting, leverage, stop or yield on idle cash. The final bar takes priority over pending orders and closes the position.

**What can break.** The reserve is an allocation target inside one account. It is neither segregated cash nor a guaranteed drawdown limit. Early in a run there may be little profit to reserve. If BTC had instantly halved after the 26 March 2019 13:00 UTC mark, the primary account would have been 60.06% below peak before another order could trade. [The gap test](evidence/shocks.csv) shocks each hourly holding separately, without assuming any stop fill or subsequent recovery.

## Reproduce from the repository root

Tested on Linux with Engine 1.0.1 at `0cc833d`, .NET SDK 10.0.116 and Python 3.12. Use Python 3.11 or newer and a fresh example directory. Only the standard library and existing project references are needed.

```sh
ex=examples/community/astrorehan-profit-reserve
sh "$ex/verify.sh"
```

This verifies the frozen files, builds the CLI and plugin, runs offline checks, verifies the archives, prepares two catalogs, executes the matrix and compares the regenerated evidence byte for byte. The catalog builder refuses to overwrite an existing catalog. The full experiment takes several minutes. To reproduce only the submitted example in a fresh checkout, use these commands instead of the full script.

```sh
ex=examples/community/astrorehan-profit-reserve
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/Reserve.csproj" -c Release -m:1
dotnet run --file "$ex/Checks.cs" -c Release
python3 "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj" 10
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/sample"
```

The saved report appears under `obj/sample/profit-reserve/result.json`. With catalogs built, `python3 "$ex/run.py" btc unreserved btc60` runs the three lines in the chart.

### Data and execution

- [fetch.py](fetch.py) gets 107 monthly ZIP files per pair from [Binance spot archives](https://data.binance.vision/?prefix=data/spot/monthly/klines/). It checks the publisher's SHA-256 and the [pinned manifest](months.sha256). [Catalog.cs](Catalog.cs) verifies the [normalized input hashes](hourly.sha256).
- Each pair has 78,024 bars. Time is open plus one hour, with microseconds converted to milliseconds where necessary. Some early bars start off the hour. A zero-volume row on 21 December 2020 has a closing field earlier than its opening field on both markets. The nominal timestamp rule retains it. There are 27 intervals longer than an hour per pair. No price is synthesized. Missing midnight observations extend the lookback in calendar time.
- The simulated spot venue uses 0.01 USDT ticks, 0.00001 BTC or 0.0001 ETH lots, a 5 USDT minimum buy and a 10% participation cap. The engine uses the OHLC path with seed 42 and no random extra slippage. Market fills move halfway from close toward high for buys and low for sells, rounded to the nearest tick. Fees are 10 bp per fill unless stressed. These are fixed study assumptions. Historical tier changes and order-book queues are outside the model.

### Audit trail

- [Checks.cs](Checks.cs) exercises boundary inclusivity, warm-up, the flat range, invalid configurations and six simulated paths including a gap, delayed entry and crash.
- [audit.py](audit.py) and [reference.py](reference.py) reconstruct decisions and fills with decimal arithmetic. They verify all 2,492 fills, fees, final cash and 1,413,199 hourly equity observations across the 27 runs. The two sample reports match the saved JSON after excluding three timing fields. No cap-bound fill occurred. [Primary ledger](evidence/btc-fills.csv) · [60% ledger](evidence/btc60-fills.csv)
- [rolling.py](rolling.py) uses the independent full-fill model for [1,260 scenarios](evidence/rolling.csv). Each of 84 monthly starts from January 2018 through December 2024 gets a fresh account, two years, five reserve fractions and three delays. Adjacent windows share 23 months. They do not provide independent trials.
- [risk.py](risk.py) computes both peak conventions and draws the chart. [shock.py](shock.py) reconstructs holdings directly from the fill ledgers and tests instantaneous shocks. No future price is used to size a trade.
