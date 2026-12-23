# Multi-instrument cross-asset relative strength on Binance Spot

**BTCUSDT benchmark · LINKUSDT long or cash · 4h · 2024–2025**

Original C# plugin `slx202.btc-alt-rs-rotation` under [Apache-2.0](../../../LICENSE).
Tested on Bytex 0.11.0 at `a0e400c3438e29dd0839bca6b081491c097606b2` with .NET SDK 10.0.405.

A rally in LINK can come entirely from a rising market. This strategy asks whether LINK is also gaining against BTC while BTC's own trend is healthy. One `Strategy<BtcAltRsRotationConfig>` subscribes to both streams. BTC is the regime filter and the denominator of the signal. **All orders are in LINKUSDT**, with no BTC hedge, leverage or short leg.

## Verified results

[The engine report](result.json) covers 8,772 events from the input feeds, 4,386 matched closes and zero strategy faults. The account started with 100,000 USDT and ended flat.

| Measure | Two-year result |
| --- | ---: |
| Ending cash | 104,208.36394118 USDT |
| Net realized P&L | +4,208.36394118 USDT |
| Cumulative return | +4.2083639411800% |
| Commissions already deducted | 1,789.08749882 USDT |
| Maximum drawdown at sampled closes | 6,173.47752097 USDT (5.8911347934502263595840794600%) |
| Orders / fills | 96 / 76 |
| Closed longs / open positions | 38 / 0 |
| Winners / losers | 14 / 24 (36.8421% won) |
| Profit factor | 1.2095149335698322526693496983 |
| Sharpe / Sortino | 0.2709773362154542 / 0.4697884734900152 |

Read the USDT row in `currencies`, the `trades` summary and the length of `fills`. There were 38 entry fills, 18 stop fills and 20 market exits that canceled their protective stops.

### Why LINK

Both candidates used the same parameters over the entire period. Selection favored positive net P&L and smaller drawdowns in **each** year. The table splits each continuous run at the 2025-01-01 00:00 UTC close. No position spanned that boundary. Returns use each year's opening equity. Drawdowns restart the running peak at that equity and use `equityCurves.USDT`.

| Asset | Year | Wins / closed | Net P&L (USDT) | Return | Peak-to-trough loss |
| --- | ---: | ---: | ---: | ---: | ---: |
| LINK | 2024 | 6 / 18 | +2,250.19311198 | +2.2502% | 5.7189% |
| LINK | 2025 | 8 / 20 | +1,958.17082920 | +1.9151% | 5.8911% |
| SOL | 2024 | 8 / 26 | −8,510.46982169 | −8.5105% | 10.6398% |
| SOL | 2025 | 7 / 22 | +26.32661579 | +0.0288% | 6.0805% |

LINK ended 2024 at 102,250.19311198 USDT. The trade from November 30 to December 3 alone earned 5,441.34730550 USDT. In 2025 the July 15–18 trade earned 3,536.47433664 USDT and the last exit was September 14. Each year's largest win exceeded its net gain.

SOL had higher median four-hour turnover estimated by close × base volume in both years. Its 2025 recovery barely covered costs and left the two-year result at −8,484.14320590 USDT. OHLCV cannot identify institutional buying. Comparing these assets on the reporting window introduces selection bias, and 38 trades offer limited evidence about future performance.

## Signal and execution

1. **Join on the close.** Both provider series use the same UTC grid. Bytex dispatches the ordered streams one event at a time. Buffer the first leg and process one pair only when the other leg has the identical `bar.EventTime`. A newer timestamp replaces an unmatched leg. Ignore duplicates, revisions, stale bars and nonpositive closes. Never forward-fill the benchmark. All indicator updates, including warm-up, use complete pairs only.
2. **Check BTC.** Wait for 100 matched closes and all indicators to initialize. Require BTC EMA(50) above EMA(100), BTC close above EMA(100) and BTC ATR(14) divided by close below 0.025.
3. **Check LINK and relative strength.** Require LINK close above EMA(50) and ADX(14) ≥ 22. Feed the decimal ratio `LINK close / BTC close` into EMA(12), EMA(48) and ROC(18). Both the ratio and its fast EMA must exceed its slow EMA. ROC must exceed 2 percentage points over 18 bars (72 hours with continuous data).
4. **Size one long.** With free USDT balance F, set R to 2.5 × LINK ATR(14) in USDT per LINK. Buy the smaller of `0.015 × F / R` and `0.60 × F / (close × (1 + taker fee))`. Apply venue limits, floor to the 0.01 LINK size increment and skip trades below the minimum quantity or 5 USDT notional. Entry is an immediate-or-cancel market order.
5. **Protect the fill.** Place a reduce-only stop-market order at the entry fill minus R, rounded up to a 0.001 USDT tick. Start the peak at the fill price. On subsequent paired closes, raise the stop to at least the highest high since entry minus 3.5 × current ATR. Once the peak reaches entry + 1.5R, use 2 × ATR for the rest of the position. The stop never falls.
6. **Exit and pause.** Exit immediately at market on a paired close if BTC fails any regime check, the ratio drops below EMA(48), or the newly raised stop is already at or above the close. Cancel the resting stop first. Never re-enter at the exit timestamp. A net loss blocks the next 12 paired closes.

The simulated venue processes a bar's price path **before** the strategy receives that bar. Only a previously resting stop can use that path. A stop raised from the completed high cannot fill against an earlier low in that bar. The close-stamped join prevents using an unfinished candle. Zero-latency market fills at the signal close are still optimistic. `ohlcPath` assumes the extreme nearer the open comes first. Gaps, fees and limited volume can make a loss exceed the 1.5% sizing target.

The [run configuration](backtest.json) uses a netting cash account, a 10% bar participation cap, seed 42, no added slippage and catalog taker fees of 0.10% per fill. No fill hit the cap. The run uses one instrument metadata snapshot throughout, with no historical fee tiers, order book or market impact.

### Restart behavior

`OnSave` persists a versioned snapshot with the strategy settings, last processed time, unmatched leg, loss cooldown, exit time, original stop distance, peak and stop. The built-in indicators have recursive state. Replaying the saved high, low and close values into reset indicators preserves the decimal history without resubmitting orders. Snapshot size and reload time grow linearly with the number of pairs. JSON numeric serialization is culture invariant.

Restore the matching engine account, orders and positions along with the strategy. The backtest starts with persistence disabled. Replacing the strategy at eight points while retaining the engine cache, including during a trade and between legs, reproduced the orders, fills, positions and currency metrics. Reversing equal-time arrivals gave the same results.

## Reproduce the run

Use a clean checkout at the revision above. The commands use Bash, .NET 10 and Python 3 with its standard library. Run from the repository root with fresh `plugins` and `catalog` directories. An existing catalog containing the verified close-stamped data can be used directly at `./catalog`.

### Build and load only the plugin DLL

```bash
example=examples/community/slx202-btc-alt-rs-rotation
dotnet build "$example/Slx202BtcAltRsRotation.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
mkdir -p ./plugins
cp "$example/bin/Release/net10.0/Slx202BtcAltRsRotation.dll" ./plugins/
```

Bytex supplies the shared assemblies. Keep only that DLL in the plugin directory. The built-in `bytex.importable` provider resolves the strategy by its full type name.

### Fetch and close-stamp the candles

Use [Binance public monthly spot klines](https://github.com/binance/binance-public-data#spot). Normalize the 2025 archive's microsecond open times to milliseconds. Write the first six fields as ASCII CSV with CRLF endings, keeping the original OHLCV strings. Add **14,400,000 ms** to the open time to stamp the next four-hour boundary. The first close is 2024-01-01 04:00 UTC. The last 2025 candle closes at 2026-01-01 00:00 UTC, included by the configuration. SOL is included for the comparison only.

```bash
python3 - <<'PY'
from csv import reader, writer
from hashlib import sha256
from io import BytesIO, TextIOWrapper
from pathlib import Path
from urllib.request import urlopen
from zipfile import ZipFile

step = 14_400_000
for symbol in ("BTCUSDT", "LINKUSDT", "SOLUSDT"):
    rows = []
    for year in (2024, 2025):
        for month in range(1, 13):
            name = f"{symbol}-4h-{year}-{month:02d}"
            url = f"https://data.binance.vision/data/spot/monthly/klines/{symbol}/4h/{name}.zip"
            with urlopen(url, timeout=60) as response:
                data = response.read()
            with ZipFile(BytesIO(data)) as archive, archive.open(name + ".csv") as file:
                for row in reader(TextIOWrapper(file, encoding="ascii")):
                    t = int(row[0]) // (1000 if year == 2025 else 1)
                    if t != 1_704_067_200_000 + len(rows) * step:
                        raise ValueError((symbol, name, t))
                    rows.append((t, *row[1:6]))
    if len(rows) != 4386:
        raise ValueError((symbol, len(rows)))
    for folder, shift in (("csv", 0), ("csv-closed", step)):
        path = Path(folder) / f"binance-spot-{symbol}-4h-2024-2025.csv"
        path.parent.mkdir(exist_ok=True)
        with path.open("w", newline="", encoding="ascii") as file:
            output = writer(file, lineterminator="\r\n")
            output.writerow(["timestamp", "open", "high", "low", "close", "volume"])
            output.writerows((t + shift, *values) for t, *values in rows)
        print(sha256(path.read_bytes()).hexdigest(), path)
PY
```

Each file has 4,386 data rows, with 2,196 bars in 2024 and 2,190 in 2025. These SHA-256 digests match the supplied dataset manifest. Verify them before import because public archives and venue metadata can change.

| Symbol | Timestamps | CSV SHA-256 |
| --- | --- | --- |
| BTCUSDT | Open | `15f555240d6921f29fb5ee9b23d1321b2007c714dc9d41cde5d8a1343b8e86b8` |
| BTCUSDT | Close | `c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0` |
| LINKUSDT | Open | `b272295aa4cc43b78d00e2053ac98ae0421fc1c45fd715608f21f0011ad35335` |
| LINKUSDT | Close | `e57822fe3b52f03bcfcec267c0ea9dc95101da4cf5d0f33bf6ab865b55fa03fb` |
| SOLUSDT | Open | `fcc521850c278926414bc88198b93676e07092868ab6ab767d02030d9d7268d1` |
| SOLUSDT | Close | `da48e211d803b6e1cef6e78fd7fe5228c7459ca8292c7ae1beed200d28218b54` |

### Create the catalog and run Bytex

```bash
dotnet run --project src/Bytex.Cli -- catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
for symbol in BTCUSDT LINKUSDT SOLUSDT; do
  dotnet run --project src/Bytex.Cli -- catalog import-csv --path ./catalog \
    --file "./csv-closed/binance-spot-${symbol}-4h-2024-2025.csv" --kind bars \
    --instrument "bx-market:v2/BINANCE/$symbol" \
    --candle-series "bx-candle:v2/BINANCE/$symbol/hour/4/last/provider" --timestamp-format unix_ms
done

dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/slx202-btc-alt-rs-rotation/backtest.json --output ./reports
```

The report is `reports/slx202-btc-alt-rs-rotation/result.json`. To repeat the SOL comparison, change both occurrences of `LINKUSDT` in a copy of the config and use a separate output directory.

### Check reproducibility

Use fresh CLI processes. At this revision, `BacktestEngine.Reset()` retains earlier equity samples, which can change drawdown and risk statistics when reusing an engine. The two independent CLI runs matched byte for byte after excluding only the three wall-clock fields.

```bash
dotnet run --project src/Bytex.Cli -- --plugins ./plugins backtest --config examples/community/slx202-btc-alt-rs-rotation/backtest.json --output ./reports-again
python3 - <<'PY'
from hashlib import sha256
from pathlib import Path
import re

def stable(directory):
    data = (Path(directory) / "slx202-btc-alt-rs-rotation/result.json").read_bytes()
    data, n = re.subn(rb'^  "(runStarted|runFinished|elapsedSeconds)": [^\r\n]+\r?\n',
                      b"", data, flags=re.MULTILINE)
    assert n == 3
    return data

first = stable("reports")
assert first == stable("reports-again")
print(sha256(first).hexdigest())
PY
```

The verified Windows digest after these exclusions is `09f60f62510c99b7da18c53e4ad8e3da09467ccca4c76ed510a003f2df4c53e1`. Different line endings change the digest.

**Repository test note.** At the pinned revision `ShippedExampleTests` tries to parse community `result.json` as a strategy document and rejects `runId`. [Issue #4](https://github.com/BYTEX-TRADE/bytex/issues/4) and [PR #5](https://github.com/BYTEX-TRADE/bytex/pull/5) track this. The submitted file is the unmodified engine report.
