# 3-Asset Volatility-Parity Trend Rotation Portfolio

**Binance Spot · BTCUSDT, ETHUSDT and SOLUSDT · 4-hour closes · 2024–2025**

One `Strategy<MultiAssetVolParityConfig>` manages three longs and a shared USDT balance. Each asset must establish its own uptrend. The portfolio gives smaller weights to assets with wider trading ranges and cuts risk across all three when the account draws down.

Original [Apache-2.0](../../../LICENSE) C# plugin in `Slx202.MultiAssetVolParity`. Verified with Bytex 0.11.0 at `a0e400c3438e29dd0839bca6b081491c097606b2` and .NET SDK 10.0.405.

## Results

**The strategy earned 49,895.23319109 USDT after fees.** Equal-weight buy-and-hold earned 2,693.57994813 USDT more. The strategy's worst percentage drawdown at four-hour closes was 18.982772%, compared with 49.314636% for holding. Most of the strategy's profit came in 2024.

| Period | Strategy net P&L (USDT) | Return | Worst drawdown | Hold net P&L (USDT) | Return | Worst drawdown |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 2024 | +47,598.19108540 | +47.598191% | 18.982772% | +83,657.23937722 | +83.657239% | 36.295749% |
| 2025 | +2,297.04210569 | +1.556281% | 11.161836% | −31,068.42623800 | −16.916527% | 49.314636% |
| Both years | +49,895.23319109 | +49.895233% | 18.982772% | +52,588.81313922 | +52.588813% | 49.314636% |

Both portfolios started with 100,000 USDT. The split is the **2025-01-01 00:00 UTC close**, the last candle opened in 2024. The strategy was flat with 147,598.19108540 USDT. The benchmark held assets worth 183,657.23937722 USDT including cash. Both continued without a reset. Annual returns use opening equity and annual drawdowns start a new peak at that value. The strategy's internal high-water mark carries across years. Percentages in this comparison are rounded to six places.

### What to check in the engine report

The [unaltered result](result.json) contains 13,158 input events, 4,386 synchronized equity samples and 719 order coordinator events. The figures below come from the USDT row in `currencies`, the `trades` summary and the order and fill tables.

| Measure | Engine value |
| --- | ---: |
| Ending cash and equity (USDT) | 149,895.23319109 |
| Realized / unrealized P&L (USDT) | 49,895.23319109 / 0 |
| Total return | 49.8952331910900% |
| Commissions deducted (USDT) | 3,907.43106921 |
| Maximum loss from a peak (USDT) | 30,817.36739469 |
| `maxDrawdownPercent` at that loss | 18.259157545211505831563750790% |
| Sharpe / Sortino | 0.8213737980695837 / 1.299673988074569 |
| Profit factor | 1.897114608949204138373934618 |
| Expectancy (USDT per closed position) | 1,018.2700651242857142857142857 |
| Orders / fills | 160 / 160 |
| Closed longs / open positions | 49 / 0 |
| Winners / losers / breakeven | 18 / 31 / 0 |
| Win rate (fraction) | 0.3673469387755102040816326531 |

**Why the two drawdown figures differ.** [Bytex's calculation](../../../src/Bytex.Backtest/Results.cs) records the percentage when the largest absolute loss occurs. That decline ran from 168,777.59731457 USDT on December 6, 2024 to 137,960.22991988 on April 20, 2025. The comparison independently maximizes `(running peak − equity) / running peak` for each portfolio. The steepest percentage decline ran from 158,909.85160833 on March 14, 2024 to 128,744.35743562 on October 10, 2024.

| Market | Buys | Sells | Closed longs | Net P&L (USDT) |
| --- | ---: | ---: | ---: | ---: |
| BTCUSDT | 23 | 25 | 18 | +23,299.86328741 |
| ETHUSDT | 33 | 28 | 18 | +5,979.31397177 |
| SOLUSDT | 22 | 29 | 13 | +20,616.05593191 |

The portfolio held all three assets at 1,140 closes and only cash at 2,120. An independent replay of the signals and fills attributed 44 exits to the trailing stop and five to the EMA trend break. Cash plus marked holdings matched every point in `equityCurves.USDT`.

The final sales were BTC and SOL on October 10, 2025 at 20:00 UTC. The account stayed flat through January 1, 2026 at 00:00 UTC with no open orders or locked funds. There was no forced liquidation at the end. All orders filled in full, with zero strategy faults, rejections, denials, insufficient-balance errors or volume-limited fills.

## Portfolio rules

1. **Synchronize first.** In the time-ordered feed, accept the first valid observation for each configured series at a given `EventTime`. A newer timestamp replaces an incomplete set. Ignore stale bars, duplicates, revisions, unrelated series and nonpositive closes. Only a complete triple updates the indicators, stops, equity peak and rebalance clock. A missing leg delays all decisions. No prices carry forward.
2. **Qualify each market.** Use Bytex decimal EMA(60), EMA(180) and Wilder ATR(14) per asset. The EMAs span 10 and 30 days on this grid. Wait for initialization. A positive ATR and fast EMA above slow EMA define an uptrend. A new position also needs the close above its fast EMA. An existing long remains eligible during a pullback below that average.
3. **Exit on any synchronized close.** Initialize each stop at the opening fill minus six ATRs. Raise it to the greater of its previous value and the current close minus six current ATRs. A close at or below the stop or loss of the uptrend triggers an immediate full reduce-only market exit, independent of drift and cadence. A partial exit stays flagged until flat. There is no same-close re-entry.
4. **Mark the whole account.** Before submitting orders, add total USDT cash to the three position quantities times their respective closes. Track the highest such equity. At a drawdown of 10% or more, halve all target weights, reduce overweight positions immediately without the drift filter and skip purchases at that close. Restore the normal scale when drawdown falls to 5% or less. Purchases wait for the regular schedule. The two thresholds reduce repeated switching near the trigger.
5. **Allocate every six complete triples** (daily here). For each eligible market let `s = close / ATR(14)`, the inverse of normalized volatility. Use `weight = scale × min(0.40, 0.90 × s / sum(s))`. Keep capped excess in cash. With no eligible markets hold cash. The normal target limits are 40% per asset and 90% gross, falling to 20% and 45% defensively. Skip ordinary trades with a target gap smaller than 5% of pre-trade equity. These limits apply to targets. Price changes and the drift band let actual weights vary.
6. **Sell before buying.** Freeze the marks, submit exits and reductions first, then budget from confirmed free USDT less the cash reserve. In fixed BTC, ETH, SOL order, bound each purchase by remaining funds including the instrument's taker fee and debit the local budget as orders are sent. Floor to venue lots and respect quantity and notional limits. Skip markets with an outstanding order. Orders are immediate-or-cancel market orders. At all 21 closes with both sides traded, sells preceded buys. Check the numeric suffix of `tradeId` for execution order because the report can reorder equal timestamps.

### Assumptions and limitations

[The configuration](backtest.json) uses a dedicated cash account, netting, `ohlcPath`, 10% bar volume participation, seed 42, zero added slippage and a catalog taker fee of 0.10% per side. The venue processes each bar before the strategy receives it. **Stops are evaluated at synchronized closes only.** Intrabar declines can be larger, and missing bars or gaps can delay exits. Zero-latency fills at the signal close are optimistic. There is no historical spread, impact or fee-tier model.

The same parameters apply to all markets and both years. Inverse ATR weighting ignores correlations. The three assets can fall together. The drawdown rule reduces exposure after losses and can slow recovery. It entered defensive mode five times and was active at 3,340 closes. This two-year example has only 49 completed positions and no independent out-of-sample period.

### State and replay checks

`OnSave` stores the configuration, a versioned book, any partial triple, the high-water mark, defensive mode, stops, exit flags and all complete timestamped high/low/close inputs. The history length determines cadence. `OnLoad` verifies settings and time order, then rebuilds the recursive indicators from the first input without placing trades. JSON decimal tokens are culture invariant. Snapshot size and replay cost grow linearly. The engine must restore the matching account, orders, positions and order ID history. The submitted run starts fresh with automatic persistence disabled.

An external harness exercised all six within-timestamp arrival orders. Two further runs stopped, removed and replaced the strategy at 16 checkpoints each, once in forward order and once in reverse. They retained the engine cache and covered warm-up, partial triples, simultaneous holdings and defensive mode. The complete reports matched after excluding the three timing lines. Separate checks covered missing bars, invalid closes, stale updates, duplicates, revisions, mismatched settings and saving with a decimal comma.

## Reproduce from the repository root

Use Bash, the pinned .NET SDK and Python 3 with the standard library. Start with fresh output directories. Keep the shell variables across steps. A verified catalog at `./catalog` can serve directly for the backtest. The comparison also needs the three close-stamped CSVs.

### Build the CLI and plugin

```bash
set -euo pipefail
example=examples/community/slx202-multi-asset-vol-parity
dotnet build src/Bytex.Cli/Bytex.Cli.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false
dotnet build "$example/Slx202MultiAssetVolParity.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
cli=./src/Bytex.Cli/bin/Release/net10.0/bytex.dll
mkdir ./plugins
cp "$example/bin/Release/net10.0/Slx202MultiAssetVolParity.dll" ./plugins/
```

Keep just that DLL in `./plugins`. The host supplies the shared assemblies. The built-in `bytex.importable` provider loads the strategy by its full type name.

### Download and verify the bars

Read the 72 [Binance Spot monthly kline archives](https://data.binance.vision/?prefix=data/spot/monthly/klines/). The first field is the open time in milliseconds in 2024 and microseconds in 2025. Preserve the next five fields as text, use ASCII with CRLF line endings and add 14,400,000 ms for the close-stamped copy. Verify both versions against the pinned SHA-256 pairs below. Import only the close-stamped files.

```bash
python3 - <<'PY'
from concurrent.futures import ThreadPoolExecutor
from hashlib import sha256
from io import BytesIO
from pathlib import Path
from urllib.request import urlopen
from zipfile import ZipFile

# Expected SHA-256 for the open-stamped and close-stamped CSVs, respectively.
expected = {
    "BTCUSDT": ("15f555240d6921f29fb5ee9b23d1321b2007c714dc9d41cde5d8a1343b8e86b8",
                "c649466e97acba21aec2cdeede99d89111a70622a5fb139bffa1db7f698f10e0"),
    "ETHUSDT": ("a886166d564fbad9e5be6efd3997d8a57f502a3f827451951c109eb31dc9c442",
                "f07f8062b407b988d1bf75ff5f5faa70e471598193d6834d8b316f38932317a5"),
    "SOLUSDT": ("fcc521850c278926414bc88198b93676e07092868ab6ab767d02030d9d7268d1",
                "da48e211d803b6e1cef6e78fd7fe5228c7459ca8292c7ae1beed200d28218b54"),
}
step = 14_400_000
base = "https://data.binance.vision/data/spot/monthly/klines"

def month(key):
    symbol, year, m = key
    stem = f"{symbol}-4h-{year}-{m:02d}"
    with urlopen(f"{base}/{symbol}/4h/{stem}.zip", timeout=60) as response:
        with ZipFile(BytesIO(response.read())) as archive:
            lines = archive.read(stem + ".csv").decode("ascii").splitlines()
    rows = []
    for line in lines:
        fields = line.split(",")
        ms, remainder = divmod(int(fields[0]), 1000 if year == 2025 else 1)
        if remainder:
            raise ValueError(stem)
        rows.append((ms, ",".join(fields[1:6])))
    return rows

with ThreadPoolExecutor(4) as pool:
    for symbol, digests in expected.items():
        keys = [(symbol, y, m) for y in (2024, 2025) for m in range(1, 13)]
        rows = [row for batch in pool.map(month, keys) for row in batch]
        if len(rows) != 4386 or any(t != 1704067200000 + i*step for i, (t, _) in enumerate(rows)):
            raise ValueError(f"Unexpected time grid for {symbol}")
        for folder, offset, digest in zip(("csv", "csv-closed"), (0, step), digests):
            data = "timestamp,open,high,low,close,volume\r\n"
            data += "".join(f"{t+offset},{v}\r\n" for t, v in rows)
            raw = data.encode("ascii")
            path = Path(folder) / f"binance-spot-{symbol}-4h-2024-2025.csv"
            actual = sha256(raw).hexdigest()
            if actual != digest:
                raise ValueError(f"{path} has SHA-256 {actual}, expected {digest}")
            path.parent.mkdir(exist_ok=True)
            path.write_bytes(raw)
            print(actual, path)
PY
```

Each series has 2,196 candles opened in 2024 and 2,190 in 2025. The inclusive close range is 2024-01-01 04:00 through 2026-01-01 00:00 UTC. Instrument metadata can change. The verified snapshot used a 0.01 USDT price tick, 5 USDT minimum notional and BTC, ETH and SOL quantity steps of 0.00001, 0.0001 and 0.001 respectively.

### Import and run twice

```bash
dotnet "$cli" catalog fetch-instruments --path ./catalog --venue BINANCE --instrument-type Spot --quote USDT
for symbol in BTCUSDT ETHUSDT SOLUSDT; do
  dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
    --file "./csv-closed/binance-spot-${symbol}-4h-2024-2025.csv" \
    --instrument "bx-market:v2/BINANCE/$symbol" \
    --candle-series "bx-candle:v2/BINANCE/$symbol/hour/4/last/provider" --timestamp-format unix_ms
done
dotnet "$cli" --plugins ./plugins backtest --config "$example/backtest.json" --output ./reports
dotnet "$cli" --plugins ./plugins backtest --config "$example/backtest.json" --output ./reports-again
python3 - <<'PY'
from hashlib import sha256
from pathlib import Path
import re

def stable(path):
    raw = Path(path).read_bytes()
    data, count = re.subn(rb'^  "(runStarted|runFinished|elapsedSeconds)": [^\r\n]+\r?\n',
                          b"", raw, flags=re.MULTILINE)
    assert count == 3
    return data

name = "slx202-multi-asset-vol-parity"
first = stable(f"reports/{name}/result.json")
assert first == stable(f"reports-again/{name}/result.json")
print(sha256(first).hexdigest())
PY
```

Both fresh CLI processes produced byte-identical reports after removing only those three wall-clock lines. A separate download and import produced the same result. The submitted [result.json](result.json) retains the first run's timing fields. Line ending conversion changes file hashes.

| SHA-256 input | Digest |
| --- | --- |
| Original engine file | `b0b9b289f4288302a3edec567b4953b52f6600595f04be33fb3cedc6cd2ed6c3` |
| Bytes excluding the three timing lines | `17e5ee1fba5280d0562b6cd2e00e26ad6f4e212e9974e07eb9976d0b47eefd2a` |

### Recompute the annual comparison

Buy-and-hold splits the initial cash equally at the first synchronized close, includes entry fees within each third, floors to lots and keeps residual cash. It holds 0.78666 BTC, 14.6450 ETH and 323.081 SOL plus 0.49100722 USDT without rebalancing. The final mark is 152,741.55420242 USDT. Selling at the last close costs 152.74106320 USDT, leaving **152,588.81313922 USDT**. The benchmark uses the same 0.10% fee on both sides and the same four-hour marks. It is a separate calculation from the engine's strategy run.

```bash
python3 - <<'PY'
import csv
import json
from decimal import Decimal as D, ROUND_HALF_EVEN
from pathlib import Path

name = "slx202-multi-asset-vol-parity"
report = json.loads(Path(f"reports/{name}/result.json").read_bytes(), parse_float=D)
curve = report["equityCurves"]["USDT"]
assert len(curve) == 4386 and curve[2195]["timestamp"] == 1735689600000000000
initial = D(100000)
cash = initial
hold = [D(0)] * len(curve)

def fee(value):
    return (value / 1000).quantize(D("0.00000001"), rounding=ROUND_HALF_EVEN)

for symbol, lot in zip(("BTCUSDT", "ETHUSDT", "SOLUSDT"), map(D, ("0.00001", "0.0001", "0.001"))):
    with open(f"csv-closed/binance-spot-{symbol}-4h-2024-2025.csv", encoding="ascii") as f:
        rows = list(csv.DictReader(f))
    assert len(rows) == len(curve)
    qty = (initial // (3 * lot * D(rows[0]["close"]) * D("1.001"))) * lot
    for i, row in enumerate(rows):
        assert int(row["timestamp"]) * 10**6 == curve[i]["timestamp"]
        value = qty * D(row["close"])
        if i == 0:
            cash -= value + fee(value)
        hold[i] += value
    hold[-1] -= fee(value)

def stats(label, values):
    for year, a, b in (("2024", 0, 2196), ("2025", 2196, 4386), ("Both", 0, 4386)):
        start = peak = values[a-1] if a else initial
        worst = D(0)
        for value in values[a:b]:
            peak = max(peak, value)
            worst = max(worst, 100 * (peak - value) / peak)
        pnl = values[b-1] - start
        print(label, year, f"{pnl:+.8f}", f"{100*pnl/start:+.6f}%", f"{worst:.6f}%")

stats("Strategy", [p["equity"] for p in curve])
stats("Hold", [v + cash for v in hold])
PY
```

### Repository checks

```bash
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false --filter "FullyQualifiedName~ShippedArtifactsTests"
```

`ShippedExampleTests` requires [PR #5](https://github.com/BYTEX-TRADE/bytex/pull/5). At the pinned revision it reads community `result.json` files as strategy documents and rejects the report's `runId`.
