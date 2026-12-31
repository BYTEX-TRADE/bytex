# Keltner RSI Regime Pullback

**OKX spot BTC-USDT · 4h · 2024–2025 · long only**

The [V2 document](strategy.json) buys the first confirmed recovery after a shallow pullback. A dip alone cannot place an order. A recovery that arrives too late, fails to regain the midline or jumps through the upper band consumes the setup. The [cash backtest](backtest.json) uses 4,386 public candles and starts flat with 100,000 USDT.

## What the run shows

The [Engine report](result.json) shows a **4,075.74998850 USDT** net gain. The two largest winners contributed 4,290.55817268 USDT together. Removing them arithmetically leaves a loss of 214.80818418 USDT. With only 18 closed positions and a loss in the second year, this is weak evidence of a durable edge.

| Engine measure | Value |
| --- | ---: |
| Ending cash in USDT | 104,075.74998848 |
| Return on starting cash | 4.07574998848% |
| Commissions included in P&L, USDT | 605.42234564 |
| Maximum drawdown at sampled closes | 1,904.68837415 USDT (1.81539036%) |
| Orders / fills / canceled stops | 46 / 44 / 2 |
| Wins / losses / open positions | 8 / 10 / 0 |
| Strategy faults / rejected orders / volume-capped fills | 0 / 0 / 0 |

Read `currencies` for USDT. The final equity sample is 104,075.74998850 USDT. Position P&L and cash balances round separately, accounting for the 0.00000002 USDT difference. All 44 fills were takers. The 18 buys cost 300.37058665 USDT, 16 stop sales cost 206.55190214 USDT and 10 discretionary sales cost 98.49985685 USDT.

| Continuous run, split at the 2025-01-01 00:00 UTC close | Wins / closed | Net P&L in USDT |
| --- | ---: | ---: |
| 2024 | 5 / 8 | +4,322.88186912 |
| 2025 | 3 / 10 | −247.13188062 |

The account was flat at the split. The first interval includes the boundary close. This is a descriptive split of one historical run with no reinitialization.

## From impulse to exit

The six phases keep the observations in sequence. All comparisons use provider closes. The Keltner center is the 20-bar EMA of **(high + low + close) / 3**. Its bands are 1.75 × ATR(14) away. The macro EMA uses closing prices.

1. **Impulse.** While flat, require two consecutive closes above the center. Each must have both the center and close above EMA(120), with EMA(120) higher than 12 bars ago.
2. **Pullback.** Wait for a close from the lower band through the center, inclusive, with RSI(14) below 48. Losing the macro conditions or closing below the lower band cancels the setup here and during recovery.
3. **Reclaim.** Give RSI six subsequent closes to cross above 50. That first cross must close strictly between the center and upper band with the macro filter intact. A valid sixth close takes precedence over expiry. A failed cross requires a new impulse. The pinned 50 is the oscillator reference.
4. **Initial position.** Submit one market buy. Budget 0.40% of free USDT over a 2 × ATR distance. Cap the estimated notional at the lesser of 20% of free USDT and 20,000 USDT. Round to the instrument lot. The native reduce-only stop is two ATR below the actual entry, rounded to a tick. One R is the distance from that fill to the initial rounded stop.
5. **Runner.** At the first close at or above +1.25R, sell 50% by quantity once and trail the residual stop 2.5 ATR behind closes, tightening only. Exit the remainder on two subsequent consecutive closes at or below the center. Two closes at or below the macro EMA trigger a full exit in either holding phase and take precedence over a trim.
6. **Cooldown.** After a position closes, wait for six flat evaluations before looking for a new two-close impulse. The order tracker and protection remain active across phases.

Recomputing the indicators and phase rules against the candles and reported exits gave 54 impulses, 46 qualifying dips, 11 invalidations after a dip, 11 expiries and 6 failed crosses. The other 18 produced the reported entry times. Eight positions reached the trim. Sixteen positions ended at a stop (including trailed stops), two by a discretionary market sale.

## Counterfactual runs

| Same candles and starting cash | Fills | Net USDT | Maximum drawdown |
| --- | ---: | ---: | ---: |
| Keep full size until the runner exits | 36 | +7,377.38305886 | 2.49086978% |
| Submitted half sale | 44 | +4,075.74998850 | 1.81539036% |
| Half sale with doubled fee rates | 44 | +3,475.61604485 | 1.99176463% |

The first control enters the runner phase at exactly the same condition but omits the partial sale. Taking half off cost upside on this sample and reduced drawdown. Doubling fees also changes later risk budgets because they use free cash.

## Execution assumptions

Use every 4h close from 2024-01-01 04:00 to 2026-01-01 00:00 UTC, including the last boundary. One OKX cash account, netting, no pyramiding, no borrowing and no forced end liquidation. The price tick is 0.1 USDT and the quantity step is 0.00000001 BTC.

The venue uses the Engine's OHLC path, zero added latency, available-size fills and a 1% bar-volume cap. Limit fill probability is 1. The slippage probability is 1 (one adverse tick on market execution), with seed 101. Maker and taker assumptions are 8 and 10 basis points per side. No overrides are applied. These are simulated executions on historical candles.

## What can go wrong

- A long drift below the center can exhaust the six-close window. A fast reversal after the reclaim can go straight to the stop.
- The 0.40% figure is a sizing input. Fees, gaps, lot rounding and fill slippage can increase the realized loss.
- A close-based signal can trade at that close in this zero-latency simulation. Live signal processing takes time. Four-hour OHLC cannot reveal the true order of intrabar prices, depth or drawdown between samples.
- The native stop can be resized after a trim. In this replay Engine 1.0.3 canceled both unused stops at the discretionary exits, one bar earlier than in 1.0.1. A live venue's reservations and cancellation timing may differ.

## Reproduce the run

Use the repository root with this submission present, **BYTEX Engine 1.0.3** at [`3019939`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) (`3019939dab7045b6fc9102ba1a93f1e6407f760e`), the .NET 10 SDK and Python 3.10+ with the standard library. Run the blocks in one Bash session, with `python` on PATH, assertions enabled and fresh `catalog` and `reports` paths. The raw market data stay outside Git.

### 1. Verify the public candles and import the catalog

Source — [OKX history candles](https://www.okx.com/docs-v5/en/#rest-api-market-data-get-candlesticks-history). The script keeps exchange decimal strings, checks the full UTC grid and hashes ASCII CSV with CRLF line endings. It verifies the open-stamped bytes, then adds 14,400,000 ms to each open to stamp the **exclusive** end of the bar. Only that second file enters the Engine. A change upstream stops the run. The instrument values below freeze the replay assumptions, including precision and fee rates, independently of today's exchange metadata.

```bash
set -euo pipefail
test ! -e ./catalog
test ! -e ./reports
example=examples/community/slx202-v2-keltner-rsi-regime-pullback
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

def okx(symbol):
    rows = {}
    cursor = end
    while cursor > start:
        page = get("https://www.okx.com/api/v5/market/history-candles",
                   instId=symbol, bar="4H", limit=300, after=cursor)
        if page["code"] != "0" or not page["data"]:
            raise ValueError((symbol, cursor, page.get("msg")))
        for k in page["data"]:
            t = int(k[0])
            if t >= cursor or k[8] != "1" or t in rows:
                raise ValueError(("Unexpected OKX bar", t))
            if t >= start:
                rows[t] = k[1:6]
        cursor = min(int(k[0]) for k in page["data"])
        time.sleep(0.25)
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
save("okx-spot-BTC-USDT-4h-2024-2025.csv",
     okx("BTC-USDT"),
     "c3747251f4d0f4dae0a3c1c4f4d1598f3605724981d38a197f5d1814df597b3a",
     "9f9330efa3ddf13ae6ac0a96e6de9de8f4d82e38ae81b4dea25e22368a6aafe6")

Path(tmp, "BTC-USDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/OKX/BTC-USDT","rawSymbol":"BTC-USDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"BTC","settlementCurrency":"USDT","isInverse":false,"pricePrecision":1,"sizePrecision":8,"priceIncrement":"0.1","sizeIncrement":"0.00000001","multiplier":"1","lotSize":"0.00000001","maxQuantity":"9999999999.00000000","minQuantity":"0.00001000","maxNotional":"20000000.00000000 USDT","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.0008,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/BTC-USDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/okx-spot-BTC-USDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/OKX/BTC-USDT" \
  --candle-series "bx-candle:v2/OKX/BTC-USDT/hour/4/last/provider"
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

Both local runs matched byte for byte after removing only the three timing lines. The SHA-256 of those bytes with Windows line endings was `ae90eff3f5b95df0060662787863b1d3730207980f4da157e64f0bc1da626fcb`. The first assertion below makes the same strict comparison. A separate comparison tolerates Git checkout line endings for the submitted file. The original [result.json](result.json) retains all three fields.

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
assert hashlib.sha256(lf).hexdigest() == "fef2f610dc44ad72c59f9de8d92fa8dd3fa58d0dab50f2047db1adc4a062458b"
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
for label in ("full", "stress"):
    cfg = json.loads((example / "backtest.json").read_bytes())
    payload = cfg["strategies"][0]["payload"]
    if label == "full":
        doc = json.loads((example / "strategy.json").read_bytes())
        doc["nodes"] = [n for n in doc["nodes"] if n["id"] != "bankHalf"]
        doc["edges"] = [e for e in doc["edges"] if e["to"] != "bankHalf:trigger"]
        for t in doc["transitions"]:
            if t["on"] == "bankHalf:done":
                t["on"] = "trimOnly:out"
        path = tmp / "full.json"
        path.write_text(json.dumps(doc))
        payload["documentPath"] = str(path.resolve())
    else:
        for v in cfg["venues"]:
            for side in ("maker", "taker"):
                v["fees"][side] *= 2
    config = tmp / (label + "-backtest.json")
    config.write_text(json.dumps(cfg))
    subprocess.run(cmd + ["backtest", "--config", config, "--output", tmp / label], check=True)
PY
```
