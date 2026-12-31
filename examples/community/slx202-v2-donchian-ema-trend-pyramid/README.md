# Donchian EMA Trend Pyramid

**Binance SOLUSDT spot · 4h · 2024–2025 · 100,000 USDT cash**

The [V2 graph](strategy.json) starts small on a new high. More exposure requires a profitable retest of the fast EMA and then a separate higher breakout. It sells in stages and permanently disables additions for that position after the first reduction. The [configuration](backtest.json) runs one long-only net position at a time.

## What did the adds contribute?

The [Engine run](result.json) earned **3,688.16621471 USDT** after 508.43397529 USDT of fees. Running the same rules with additions disabled earned 3,625.78394257 USDT. The extra 62.38227214 USDT came with a larger drawdown.

| Run on the same 4,386 bars | Fills | Net USDT | Commissions in USDT | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| Starter only | 81 | +3,625.78394257 | 371.99814743 | 1.01281369% |
| Up to two adds | 103 | +3,688.16621471 | 508.43397529 | 1.60449238% |
| Up to two adds and double fees | 103 | +3,170.96765922 | 1,014.41583078 | 1.67154004% |

| Adds actually filled in the submitted run | Closed positions | Net USDT |
| --- | ---: | ---: |
| 0 | 13 | −1,364.96412501 |
| 1 | 10 | +452.00662899 |
| 2 | 6 | +4,601.12371073 |

Only trades already moving in the strategy's favor qualify for larger size. This selection explains why the six full pyramids look much better than the starter group. The first table is the more relevant comparison for the value of allowing adds.

**Account reconciliation.** The USDT row ends at 103,688.16621471, a 3.68816621471% return. Maximum drawdown at sampled closes was 1,666.37540013 USDT. The run closed 14 winners and 15 losers with nothing left open. Of 122 orders, 103 filled and 19 unneeded stops were canceled. Engine 1.0.3 canceled each of those stops at the position close, one bar earlier than in 1.0.1. The report now counts 677 events, down from 679, with the same fills and equity curve. No strategy fault, denial, rejection or volume-capped fill occurred.

There were 29 starters, 16 first adds and 6 second adds. Of the 52 sales, 23 were partial reductions. Ten positions ended at a stop and 19 by market close. All were takers. Fees were 252.11868755 USDT on buys, 203.73121832 USDT on market sales and 52.58406942 USDT on stop sales. The account was flat at 2025-01-01 00:00 UTC. The 17 positions closed through that boundary earned 2,084.17999579 USDT. The following 12 earned 1,603.98621892 USDT.

## Decision sequence

1. **Search.** Flat and permitted by the daily guard, require a close above the highest high of the **previous** 30 bars with EMA(8) > EMA(34) > EMA(144). The current candle is excluded from the Donchian window. Buy at market. Size to 0.35% of free USDT over 2.5 × ATR(14), capped at 12% of free cash and 12,000 USDT estimated notional.
2. **Test.** Require a low at or below EMA(8) and a close back above it, with at least +0.35R on the starter. Buy half the current SOL quantity.
3. **Press.** After the retest buy fills, require another 30-bar closing breakout above the retest fill price, a close above EMA(8) and at least +1.25R. Buy one sixth of inventory, about a quarter of the original size.
4. **Capped.** Hold without further buying. With the submitted single-fill orders the maximum quantity is 1.75 times the starter, before downward lot rounding.
5. **Residual.** From any holding stage, two consecutive closes at or below EMA(8) sell half once. After this reduction, four further consecutive closes at or below EMA(8) exit the remainder. A close at or below EMA(34) has full-exit priority in all holding stages. No new add is allowed after a reduction.

A single native `risk.exit` owns the reduce-only stop, initially 2.5 ATR below the actual starter fill. It keeps that first fill and the initial tick-rounded risk distance as the R reference, resizing coverage when inventory changes. At +1R the stop can start ratcheting to three current ATRs below the close. It never loosens. There is no fixed target.

## Limits on new risk

- `risk.dailyLoss` gates the starter and both adds. It tests the instrument's realized P&L since 00:00 UTC against −250 USDT, without blocking exits. A loss can cross the threshold on one fill.
- Each add needs the EMA stack, the correct phase, a long position and the expected number of growth fills. In this Engine `data.position:adds` includes the opening fill. The first and second add therefore require counts **1** and **2**. The `maxAdds` parameter can disable either or both.
- For current units Q, average entry A, active stop S, signal close C and proposed units q, require **Q × (A − S) + q × (C − S) ≤ 650 USDT** and **(Q + q) × C ≤ 25,000 USDT**. A stop above average entry credits locked-in gains in this estimate. Each add connects the computed quantity to `act.order`, overriding its required fixed-size field. The two limits apply before fees, slippage and gaps.

An independent pass over the 22 additions reconstructed the high, EMA and risk tests. The largest projected loss to the active stop was 642.68878 USDT. The largest projected combined notional was 16,407.36 USDT, below the ceiling. Every final stop size matched the quantity left to sell.

## Execution assumptions

Use all closes from 2024-01-01 04:00 through 2026-01-01 00:00 UTC inclusive. The account has no leverage or forced end liquidation. The price tick is 0.01 USDT and the size step is 0.001 SOL. The simulator uses an OHLC path, available-size fills and a 1% bar-volume limit. Latency is zero, seed 101, limit-fill probability 1 and market slippage probability 1 (one adverse tick). Both maker and taker assumptions are 10 bp per side. The saved run uses the document defaults.

## What can go wrong

- The risk estimate assumes a fill at the stop. A gap through it can erase assumed gains precisely when the largest position is on.
- Risk increases on profitable trades and the position can become largest just before a reversal. A choppy market can also cut the starter repeatedly without ever adding.
- Four-hour bars hide the path of prices, order priority and intrabar drawdown. Current-close execution and immediate protection changes may be optimistic.
- Six completed full pyramids provide little evidence about this behavior across future markets. The guard monitors realized losses and cannot limit unrealized drawdown.

## Reproduce the run

Use the repository root with this submission present, **BYTEX Engine 1.0.3** at [`3019939`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) (`3019939dab7045b6fc9102ba1a93f1e6407f760e`), the .NET 10 SDK and Python 3.10+ with the standard library. Run the blocks in one Bash session, with `python` on PATH, assertions enabled and fresh `catalog` and `reports` paths. The raw market data stay outside Git.

### 1. Verify the public candles and import the catalog

Source — [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints). The script keeps exchange decimal strings, checks the full UTC grid and hashes ASCII CSV with CRLF line endings. It verifies the open-stamped bytes, then adds 14,400,000 ms to each open to stamp the **exclusive** end of the bar. Only that second file enters the Engine. A change upstream stops the run. The instrument values below freeze the replay assumptions, including precision and fee rates, independently of today's exchange metadata.

```bash
set -euo pipefail
test ! -e ./catalog
test ! -e ./reports
example=examples/community/slx202-v2-donchian-ema-trend-pyramid
tmp=$(mktemp -d)
dotnet restore tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj
dotnet build src/Bytex.Cli --no-restore
cli=src/Bytex.Cli/bin/Debug/net10.0/bytex.dll
python - "$tmp" <<'PY'
import sys, csv, hashlib, io, json, time
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request, urlopen

tmp = sys.argv[1]

def get(url, **query):
    req = Request(url + "?" + urlencode(query), headers={"User-Agent": "Bytex-replay/1.0"})
    for attempt in range(5):
        try:
            with urlopen(req, timeout=45) as response:
                return json.load(response)
        except (OSError, ValueError):
            if attempt == 4:
                raise
            time.sleep(2 ** attempt)

def binance(url, symbol):
    rows = {}
    cursor = start
    while cursor < end:
        page = get(url, symbol=symbol, interval=interval, startTime=cursor,
                   endTime=end - 1, limit=1000)
        if not isinstance(page, list) or not page:
            raise ValueError((symbol, cursor, page))
        for k in page:
            if k[0] != cursor or k[6] != cursor + step - 1:
                raise ValueError(("Unexpected Binance bar", cursor))
            rows[cursor] = k[1:6]
            cursor += step
    return rows

def save(name, rows, open_hash, close_hash):
    grid = range(start, end, step)
    if sorted(rows) != list(grid):
        raise ValueError("Missing or out-of-window bars")
    for offset, expected in [(0, open_hash), (step, close_hash)]:
        buf = io.StringIO(newline="")
        writer = csv.writer(buf, lineterminator="\r\n")
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows([t + offset, *rows[t]] for t in grid)
        raw = buf.getvalue().encode("ascii")
        digest = hashlib.sha256(raw).hexdigest()
        print(name, len(rows), "close" if offset else "open", digest)
        if digest != expected:
            raise ValueError("Data revision or formatting mismatch")
        if offset:
            Path(tmp, name).write_bytes(raw)

start, end, step = 1704067200000, 1767225600000, 14400000
interval = "4h"
save("binance-spot-SOLUSDT-4h-2024-2025.csv",
     binance("https://data-api.binance.vision/api/v3/klines", "SOLUSDT"),
     "fcc521850c278926414bc88198b93676e07092868ab6ab767d02030d9d7268d1",
     "da48e211d803b6e1cef6e78fd7fe5228c7459ca8292c7ae1beed200d28218b54")

Path(tmp, "SOLUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/SOLUSDT","rawSymbol":"SOLUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"SOL","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":3,"priceIncrement":"0.01","sizeIncrement":"0.001","multiplier":"1","lotSize":"0.001","maxQuantity":"90000.000","minQuantity":"0.001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"10000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/SOLUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-SOLUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/SOLUSDT" \
  --candle-series "bx-candle:v2/BINANCE/SOLUSDT/hour/4/last/provider"
```

### 2. Run twice and check the shipped examples

```bash
dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json"
dotnet run --project src/Bytex.Cli --no-restore -- documents validate --document "$example/strategy.json" --catalog ./catalog
dotnet run --project src/Bytex.Cli --no-restore -- backtest --config "$example/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli --no-restore -- backtest --config "$example/backtest.json" --output "$tmp/repeat"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

### 3. Compare the evidence

Both local runs matched byte for byte after removing only the three timing lines. The SHA-256 of those bytes with Windows line endings was `0549fdbc8db2467aaef3d70751ec7608060ce226a21721c87659f5324efc8541`. The first assertion below makes the same strict comparison. A separate comparison tolerates Git checkout line endings for the submitted file. The original [result.json](result.json) retains all three fields.

```bash
python - "$example" "$tmp" <<'PY'
import hashlib, json, re, sys
from decimal import Decimal as D
from pathlib import Path

example, tmp = map(Path, sys.argv[1:])
cfg = json.loads((example / "backtest.json").read_bytes(), parse_float=D)
leaf = Path(cfg["engine"]["runId"]) / "result.json"

def strip_time(path):
    raw = path.read_bytes()
    result, n = re.subn(rb'^  "(?:runStarted|runFinished|elapsedSeconds)": [^\r\n]*\r?\n',
                        b'', raw, flags=re.M)
    assert n == 3
    return result

first = strip_time(Path("reports") / leaf)
assert first == strip_time(tmp / "repeat" / leaf)
print("Timing fields removed, original line endings", hashlib.sha256(first).hexdigest())
lf = first.replace(b"\r\n", b"\n")
assert lf == strip_time(example / "result.json").replace(b"\r\n", b"\n")
assert hashlib.sha256(lf).hexdigest() == "35b3bf58e212e69c49628e8fef429bd9143db0b52b80cddd7ccf694f1df8305f"
r = json.loads(first, parse_float=D)
c = next(x for x in r["currencies"] if x["currency"] == "USDT")
assert not r["faultedStrategies"] and not r["trades"]["openPositions"]
assert not r["participation"]["boundedFills"]
orders = {o["clientOrderId"]: o for o in r["orders"]}
assert all(o["status"] in ("filled", "canceled") for o in orders.values())
fees = {v["venue"]: v["fees"] for v in cfg["venues"]}
total = D(0)
unit = D("0.00000001")
for f in r["fills"]:
    order = orders[f["clientOrderId"]]
    assert order["status"] == "filled" and D(f["lastQty"]) == D(order["quantity"])
    rate = fees[f["marketKey"].split("/")[1]][f["liquiditySide"]]
    value = (D(f["lastQty"]) * D(f["lastPx"])).quantize(unit)
    charge = D(f["commission"].split()[0])
    assert charge == (value * rate).quantize(unit)
    total += charge
assert total == c["totalCommissions"]
assert sum(D(p["realizedPnl"].split()[0]) for p in r["positions"]) == c["totalPnl"]
print(len(r["fills"]), c["endingBalance"], c["totalPnl"], total, c["maxDrawdownPercent"])
PY
```

### 4. Recreate the controls

The following writes separate configurations and reports under the temporary directory.

```bash
python - "$example" "$tmp" <<'PY'
import json, subprocess, sys
from pathlib import Path

example, tmp = map(Path, sys.argv[1:])
cmd = ["dotnet", "src/Bytex.Cli/bin/Debug/net10.0/bytex.dll"]
for label in ("noAdds", "stress"):
    cfg = json.loads((example / "backtest.json").read_bytes())
    payload = cfg["strategies"][0]["payload"]
    if label == "noAdds":
        payload["parameterOverrides"] = {"maxAdds": 0}
    else:
        for v in cfg["venues"]:
            for side in ("maker", "taker"):
                v["fees"][side] *= 2
    config = tmp / (label + "-backtest.json")
    config.write_text(json.dumps(cfg))
    subprocess.run(cmd + ["backtest", "--config", config, "--output", tmp / label], check=True)
PY
```

### 5. Check the pyramids and reductions

The replay has single-fill orders and non-overlapping positions. This checks the number, order and size of the legs and the final working size of each stop.

```bash
python - "$example" <<'PY'
import json, sys
from collections import Counter
from decimal import Decimal as D
from pathlib import Path

r = json.loads((Path(sys.argv[1]) / "result.json").read_bytes(), parse_float=D)
counts, net = Counter(), Counter()
stops = {o["createdTime"]: o for o in r["orders"] if o["type"] == "stopMarket"}
for p in r["positions"]:
    fills = [f for f in r["fills"] if p["tsOpened"] <= f["eventTime"] <= p["tsClosed"]]
    buys = [D(f["lastQty"]) for f in fills if f["side"] == "buy"]
    sells = [D(f["lastQty"]) for f in fills if f["side"] == "sell"]
    assert [f["side"] for f in fills] == ["buy"] * len(buys) + ["sell"] * len(sells)
    assert 1 <= len(buys) <= 3 and 1 <= len(sells) <= 2
    assert sum(buys) == D(p["peakQuantity"]) == sum(sells)
    if len(buys) >= 2:
        assert buys[1] == (buys[0] * 1000 // 2) / 1000
    if len(buys) == 3:
        assert buys[2] == (sum(buys[:2]) * 1000 // 6) / 1000
    if len(sells) == 2:
        assert abs(sells[0] - sells[1]) <= D("0.001")
    assert D(stops[p["tsOpened"]]["quantity"]) == sells[-1]
    adds = len(buys) - 1
    counts[adds] += 1
    net[adds] += D(p["realizedPnl"].split()[0])
print(counts, net)
PY
```
