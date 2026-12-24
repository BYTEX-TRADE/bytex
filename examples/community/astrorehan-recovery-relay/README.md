# Recovery Relay

**Can a shallow decline last too long?** This C# spot strategy races BTC and ETH to a new high. Once it owns a coin, it measures both the depth of its decline and the time it has spent below its peak. The control removes the time component and keeps everything else.

In 65 of 84 two-year BTC/ETH windows, enabling the exit clock improved both ending cash and maximum drawdown. The effect did not carry over cleanly to BNB/LTC. On that pair the clock cut drawdown but also reduced the final balance.

![Monthly starts comparing the relay with the depth-only exit](evidence/paired.svg)

## One trade explains the exit

On 2 April 2019 at 00:00 UTC, BTC broke above its previous 112 midnight closes. The strategy bought 14.44686 BTC an hour later at 4,159.08 USDT. Its highest subsequent midnight close was 8,756.32. On 12 June the price was 7,884.90, down only 9.95% from that peak. The sum of daily shortfalls since the peak had reached **104.53 percentage points**. The clock expired. Selling at 7,799.02 an hour later left 52,412.95 USDT in net profit.

Of 23 exits, 19 came from accumulated shortfall alone, three from depth alone and one from both. [Signal trace](evidence/decisions.csv) · [Executed trades](evidence/full-trades.csv) · [Depth-only trades](evidence/depth-trades.csv)

## Rules

1. Use finalized one-hour spot bars on a dedicated USDT cash account. At each shared 00:00 UTC close, compare each market with its **prior** 112 observations. Enter only from cash on a strict new high. If both qualify, prefer the larger cumulative shortfall just erased. Exact ties go to the first market. For entry scoring each day's shortfall is measured against its own preceding rolling high, resetting when the market reaches or beats that high.
2. Wait one hour. Size to 60% of available cash at the execution close, rounding down to whole lots. Hold the units unchanged. No leverage, shorting, additions or switching while invested. A new signal after liquidation is required.
3. Start the exit peak at the signal close. On each following shared midnight, a close at or above the peak sets a new peak and clears the clock. Otherwise add `1 − close / peak`. Sell all units when the sum reaches 1 or a single decline reaches 20%. Ten observations 10% down use the same budget as twenty 5% down. This is a daily decision with a delay. A gap can cause a much larger loss.
4. Signals require both feeds at the same timestamp. Missed or zero-volume entries expire. Exits wait for the next shared executable hour. Suppress new decisions while orders are outstanding. Liquidate at the configured final timestamp. The supplied series share that timestamp.

## Frozen tests and outcomes

The [first commit](https://github.com/astrorehan/bytex/commit/b6c6ff508987a4aec722361e68da3a8edf518076) fixes the [protocol](PROTOCOL.md), [plugin](Relay.cs), [configuration](backtest.json) and [cases](scenarios.py). A simplified screen on 2018–2022 guided the lookback, exit budget and allocation. I froze them before evaluating this rule on the later period and downloading the BNB/LTC pair. Other studies used BTC and ETH over these dates. The full history includes the development sample.

| Criterion | Outcome |
| --- | --- |
| Improve return and drawdown against the earlier BTC-only [Profit Reserve](https://github.com/BYTEX-TRADE/bytex/pull/3882) result | **Pass.** +893.86% and 30.09% versus +694.95% and 31.52%. The relay can also buy ETH. See the single-market controls below. |
| Positive later return with less drawdown than depth alone | **Pass.** Starting fresh in January 2023, +87.72% with 19.76% drawdown versus +25.89% with 26.89%. |
| Beat the depth-only return on BNB/LTC | **Miss.** From 10,000 USDT, +572.14% with 44.42% drawdown versus +720.77% with 55.11%. BNB alone also did better, at +775.00% with 39.06% drawdown. |
| Reduce drawdown in a majority of paired two-year windows | **Pass.** 78 lower, six higher, zero ties. Ending cash improved in 67. Median drawdown fell from 24.22% to 19.76%. |

### Engine controls

Binance spot, January 2018 through November 2026 inclusive. Each account starts flat with 100,000 USDT. Returns are cumulative after fees. Drawdown uses all observed hourly equity marks and the running high.

| Entry and exit settings | Fills | Return | Max drawdown |
| --- | ---: | ---: | ---: |
| BTC/ETH relay | 46 | +893.86% | 30.09% |
| Depth exit only | 30 | +357.72% | 36.59% |
| Only BTC eligible | 44 | +297.18% | 34.94% |
| Only ETH eligible | 34 | +376.28% | 36.79% |
| Reverse simultaneous choices | 46 | +642.67% | 26.16% |
| Fee raised from 10 to 30 bp | 46 | +840.86% | 30.87% |
| Delay raised from one to six hours | 46 | +839.05% | 26.33% |

Three simultaneous entry choices affected the primary run. The choice of asset matters. Removing the October 2020 BTC trade and resizing the remaining trades at the original dates cuts final cash from 993,862.56 to 480,377.52 USDT. The [omission study](evidence/omissions.csv) holds trading dates fixed, so it cannot model substitute entries. A fresh 2026 start lost 2.67% through November. Fresh starts in 2018 and 2022 stayed in cash. Year resets discard all history, so their returns cannot be chained to recreate the full run.

[All 33 runs](evidence/engine.csv) · [Later period](evidence/later-trades.csv) · [Transfer trades](evidence/transfer-trades.csv)

## Reproduce

Use the repository root, Linux, .NET 10 SDK and Python 3.11+ with the standard library. Tested with SDK 10.0.116 on Engine 1.0.1 at `0cc833d`. Start with fresh catalogs. The builder refuses to overwrite existing paths. The complete comparison downloads and verifies public archives, runs the engine and reference studies, scores the four criteria and compares the outputs to the submitted evidence.

```sh
ex=examples/community/astrorehan-recovery-relay
sh "$ex/verify.sh"
```

For a shorter review use the following commands in a fresh directory. The saved [result.json](result.json) is the 2023 reset, the first calendar year after development. Expect four fills, fees of 249.72152461 USDT, final cash of **111,962.27225459 USDT** and maximum drawdown of 5.73%.

```sh
ex=examples/community/astrorehan-recovery-relay
dotnet build src/Bytex.Cli -c Release -m:1
dotnet build "$ex/Relay.csproj" -c Release -m:1
dotnet run --file "$ex/Checks.cs" -c Release
python3 "$ex/fetch.py"
dotnet run --file "$ex/Catalog.cs" -c Release -- "$ex/obj" 10
src/Bytex.Cli/bin/Release/net10.0/bytex --plugins "$ex/bin/Release/net10.0" \
  backtest --config "$ex/backtest.json" --output "$ex/obj/sample"
python3 -B "$ex/audit.py" sample
```

The report is under `obj/sample/recovery-relay/`. To reproduce the long run and main control with this catalog, run `python3 -B "$ex/run.py" full depth` followed by `python3 -B "$ex/audit.py" full depth`.

### Inputs and execution

- [fetch.py](fetch.py) verifies 428 [Binance monthly ZIP files](https://data.binance.vision/?prefix=data/spot/monthly/klines/) against the publisher's SHA-256 and [pinned digests](months.sha256). [Catalog.cs](Catalog.cs) verifies the [normalized inputs](hourly.sha256). Each market has 78,024 bars and 27 intervals longer than one hour. Keep gaps. Convert microsecond timestamps to milliseconds. Stamp each bar at open plus one hour, including a zero-volume row with an irregular close field in December 2020.
- In the primary run, 77,981 timestamps coincide and 78,067 distinct timestamps mark the account. The difference comes from off-grid early archive records. The engine sees 156,048 bars. Missing midnight pairs extend the calendar lookback.
- Fixed assumptions are a 0.01 USDT tick, 0.00001 BTC, 0.0001 ETH or 0.001 BNB/LTC lots, a 5 USDT minimum buy and 10 bp per fill. Use OHLC path execution, seed 42, no extra random slippage and at most 10% of each bar's volume. The simulated closing market fill is halfway toward the high for buys or low for sells, rounded to the nearest tick. The historical order book and fee tiers are unknown.

### Independent checks and limits

- [Checks.cs](Checks.cs) tests strict highs, recoveries, clock arithmetic, invalid settings and eleven synthetic engine paths. [audit.py](audit.py) compares the two sample runs and a reversed-feed replay to the saved report, ignoring only three wall-clock fields. It checks 900 fills and 1,603,748 equity marks across 33 runs against a separate [decimal model](reference.py).
- [rolling.py](rolling.py) uses that full-fill model for 84 fresh monthly starts, January 2018 through December 2024, at three lookbacks, three budgets plus depth-only and two execution delays. The [2,016 rows](evidence/rolling.csv) share history. Adjacent windows overlap by 23 months. Use the [paired summary](evidence/matched.csv) as a sensitivity check.
- Twelve rows exceed the volume cap, all at the 84-day lookback with a six-hour delay and budget 1. [cap.py](cap.py) replays these separately in the engine. One window's ETH sale on 3 March 2019 filled 351.3611 units at 06:00 and 13.7356 the next hour. The greatest absolute change in ending cash across the [12 comparisons](evidence/participation.csv) was under 7 USDT. No primary window exceeded the cap.
