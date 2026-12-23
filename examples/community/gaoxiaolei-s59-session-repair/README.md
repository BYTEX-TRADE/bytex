# Session repair

Can the first recovery of a session's opening price be isolated without repeatedly trading noisy recrosses? The running low remembers the downside excursion. A short confirmation window filters single-bar rebounds. The one-shot gate limits turnover even when a stop is hit early.

## Rules

- Evaluate each completed SIM BTCUSDT spot one-minute bar. The engine starts a session at the first bar stamped on each UTC date and stores that bar's open.
- Require the running low to be at least 0.30% below that open. Compute the signed gap as 100 × (low − open) / open. The low is the minimum observed so far. No final daily low enters the decision.
- Require three consecutive closes strictly above the open with the excursion already satisfied on each bar. A close at or below the open resets the count. The third qualifying close must occur by session bar 960 inclusive. The session-start pulse resets the one-shot gate, so a second recovery cannot trigger a second entry that day.
- When flat, buy 0.05 BTC at market. Place a stop 0.6% below the fill and a target 1.2% above it. Close after 360 bars if still open. No trailing stop, shorting, leverage or scaling in. Only the BTC quantity is fixed. The USDT at risk varies with price and execution.

## Reproduction

Tested with Bytex 0.11.0 at `a0e400c3438e29dd0839bca6b081491c097606b2`, macOS 26.2 arm64, .NET SDK 10.0.405. Use the repository root and a fresh `session-catalog`. The configuration resolves paths from the current directory.

```sh
entry=examples/community/gaoxiaolei-s59-session-repair
dotnet build -c Release
dotnet run -c Release --no-build --project examples/Bytex.Examples -- write-sample-catalog ./session-catalog 43200
dotnet run -c Release --no-build --project src/Bytex.Cli -- documents validate --document "$entry/strategy.json" --catalog ./session-catalog
dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config "$entry/backtest.json" --output ./session-reports
dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config "$entry/backtest.json" --output ./second
```

The sample generator uses `TestData.RandomWalkBars` with seed 7, starting price 50,000 USDT and 43,200 minute bars, stamped 2025-01-01 00:01 through 2025-01-31 00:00 UTC. Cash starts at 100,000 USDT and zero BTC. Both maker and taker rates are 0.1% of notional per fill. The run uses the SIM venue's default bar matching, including the default 10% volume participation limit. No fills hit the cap. No custom slippage, latency model or parameter overrides.

## Checks

| Metric | Observed |
| --- | ---: |
| Orders / fills | 51 / 32 |
| Closed / open positions | 16 / 0 |
| Winners / losers | 12 / 4 |
| Fees | 185.26760750 USDT |
| Net P&L | +355.96189250 USDT |
| Ending balance | 100,355.96189250 USDT |
| Maximum drawdown | 223.11252550 USDT (0.22199%) |

Compare both generated `session-repair/result.json` files with the one here, excluding only `runStarted`, `runFinished` and `elapsedSeconds`. All other fields matched locally, including every equity point and fill. The first position on Jan 1 stopped out after 34 minutes. The Jan 4 position lasted exactly 360 minutes. There were 16 distinct entry dates and three six-hour holds.

The data generator has positive drift and this is one short path. The result checks execution and reproducibility. It cannot establish a trading edge. Fees, gaps and fill timing can change the outcome on real data.

AI assistance was used to design and run the document and prepare the evidence.

## UTC boundary regression

`cond.holdFor` can carry a streak across midnight. The daily reset on `cond.once` only reopens the entry gate. Requiring `barsInSession >= confirmBars` as well ensures the last N qualifying closes all belong to the current session, even when the first bar of a new day already meets the excursion threshold.

This separate seven-day fixture starts at 00:00 UTC on January 1, 2025. Every day opens at 50,000 and the first bar dips to 49,800. With three closes required, the following are the observed buy times. The seed-7 backtest above is unchanged.

| UTC date | Case | Before | Fixed |
| --- | --- | --- | --- |
| Jan 1 | Two late closes after the cutoff | None | None |
| Jan 2 | Two qualifying closes just before midnight | 00:00 | 00:02 |
| Jan 3 | One qualifying close just before midnight | 00:01 | 00:02 |
| Jan 4 | Two prior closes, then a close equal to the open at 00:01 | 00:00 | 00:04 |
| Jan 5 | Fresh streak at midnight | 00:02 | 00:02 |
| Jan 6 | Third close on bar 960 | 15:59 | 15:59 |
| Jan 7 | Third close on bar 961 | None | None |

<details>
<summary>Reproduce the fixture and check all buy timestamps</summary>

After the Release build, run this in a fresh checkout from the repository root with a POSIX shell and Python 3. It creates a temporary example project and a separate market catalog. The submitted configuration and result stay unchanged.

```sh
set -e
entry=examples/community/gaoxiaolei-s59-session-repair
mkdir boundary-test
cat > boundary-test/Boundary.csproj <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../examples/Bytex.Examples/Bytex.Examples.csproj" />
  </ItemGroup>
</Project>
XML
cat > boundary-test/Program.cs <<'CS'
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

var btc = TestData.BtcUsdt();
var series = new CandleSeries(btc.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
var start = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
var bars = new List<Bar>();
for (int i = 0; i < 7 * 1440; ++i)
{
    var t = start.AddMinutes(i);
    var ts = UnixNanos.FromDateTimeOffset(t);
    int m = i % 1440;
    bool above = t.Day switch
    {
        1 => m >= 1438,
        2 => m < 5 || m == 1439,
        3 => m < 5 || m >= 1438,
        4 => m == 0 || m is >= 2 and <= 4,
        5 => m < 5,
        6 => m is >= 957 and <= 959,
        _ => m is >= 958 and <= 960
    };
    bars.Add(new Bar(series, btc.MakePrice(50000m), btc.MakePrice(50110m),
        btc.MakePrice(m == 0 ? 49800m : 50000m), btc.MakePrice(above ? 50100m : 50000m),
        btc.MakeQuantity(10m), ts, ts));
}
var catalog = new Bytex.Data.MarketArchive("./boundary-catalog");
await catalog.WriteInstrumentsAsync([btc]);
await catalog.WriteBarsAsync(bars);
CS
dotnet build boundary-test -c Release -m:1
dotnet run -c Release --no-build --project boundary-test
sed 's/session-catalog/boundary-catalog/' "$entry/backtest.json" > boundary.json
dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config boundary.json --output ./boundary-reports
python3 - "boundary-reports/session-repair/fills.csv" <<'PY'
import csv, sys
with open(sys.argv[1]) as f:
    buys = [r["EventTime"][:16] for r in csv.DictReader(f) if r["Side"] == "Buy"]
expected = ["2025-01-02T00:02", "2025-01-03T00:02", "2025-01-04T00:04",
            "2025-01-05T00:02", "2025-01-06T15:59"]
print("Buys:", buys)
if buys != expected:
    raise SystemExit(f"Expected {expected}, got {buys}")
PY
```

</details>

## Intrabar sensitivity

The default OHLC path visits the extreme nearer the open first. On this dataset, forcing each possible order of the extremes yielded byte-identical fill CSVs. Run this after the commands above to check how much the result depends on that assumption.

```sh
for mode in highFirst lowFirst; do
  sed "s/\"accountType\": \"cash\"/\"accountType\": \"cash\", \"barExecution\": \"$mode\"/" "$entry/backtest.json" > "$mode.json"
  dotnet run -c Release --no-build --project src/Bytex.Cli -- backtest --config "$mode.json" --output "./$mode"
  cmp session-reports/session-repair/fills.csv "$mode/session-repair/fills.csv" || exit 1
done
```
