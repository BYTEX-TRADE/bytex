# Multi-Venue ETH Lead-Lag Maker

**Binance ETHUSDT and OKX ETH-USDT spot · 4h · 2024–2025**

[One C# strategy](EthMakerStrategy.cs) observes two matching spot closes. When one venue advances while its peer falls behind relative to their recent spread, the strategy can leave a bid on the cheaper venue. It sells filled inventory on that same venue as the spread normalizes. Each bid or ask gets one subsequent local candle to fill.

There is no short leg, transfer or guaranteed convergence profit. A one- or two-basis-point closing gap is small compared with two maker fees. The strategy seeks a concession in the limit price and takes directional ETH risk while waiting.

## Orders and fills

The [Engine report](result.json) contains **122 maker fills on 199 submitted orders**. All 122 fills were passive. The order fill ratio was 61.3065%, and 38.6935% of submitted orders were canceled. The denominators matter. A 100% maker share means that every execution provided liquidity, even though 77 orders never traded.

| Venue | Bids filled / sent | Asks filled / sent | Filled / sent | Fill ratio | Canceled | Cancel rate |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Binance | 24 / 42 | 24 / 36 | 48 / 78 | 61.5385% | 30 | 38.4615% |
| OKX | 38 / 60 | 36 / 61 | 74 / 121 | 61.1570% | 47 | 38.8430% |
| Total | 62 / 102 | 60 / 97 | 122 / 199 | 61.3065% | 77 | 38.6935% |

Each filled order had exactly one execution. The [plugin source](EthMakerStrategy.cs) sets `postOnly: true` on every order, including reductions. Each bid was below the local signal close and every ask above it. The report independently shows limit order type, maker liquidity and a four-hour delay from submission to fill or cancellation. The two venues reuse local trade IDs. Join the tables on `clientOrderId`.

### Cash, costs and inventory

| USDT | Binance | OKX | Combined |
| --- | ---: | ---: | ---: |
| Starting cash | 50,000 | 50,000 | 100,000 |
| Sales less purchases, before fees | +594.41997600 | +600.84853030 | +1,195.26850630 |
| Buy commissions | 83.53701043 | 103.38960641 | 186.92661684 |
| Sell commissions | 84.13143038 | 103.87028525 | 188.00171563 |
| Total commissions | 167.66844081 | 207.25989166 | 374.92833247 |
| Net P&L | +426.75153519 | +393.58863864 | **+820.34017383** |
| Ending cash | 50,426.75153519 | 50,393.58863864 | **100,820.34017383** |

The [run](backtest.json) returned 0.82034017383%. Maximum drawdown at the 4h samples was 327.75733943 USDT (0.32774593%). It closed 24 positions on Binance and 36 on OKX. Two OKX positions accumulated a second bid. There were 51 winners and 9 losers. An average loss of 144.84 USDT was more than three times the 41.64 USDT average win. The last balances held no ETH or locked funds. No strategy fault, rejection, denial, partial fill or forced liquidation occurred.

The books were flat at 2025-01-01 00:00 UTC. The 37 positions closed through that point earned 184.44028392 USDT, and the following 23 earned 635.89988991 USDT. These figures come from one continuous run.

Engine 1.0.3 reserves the 8 bp maker fee for post-only OKX bids. Using the maker rate in place of the 10 bp taker rate changed the free and locked USDT amounts in 60 account snapshots. Total cash, fills and final balances stayed the same.

## How orders are chosen

1. **Join the two feeds.** Accept each positive final observation once per venue. Wait for exactly matching close timestamps. A gap resets [the spread window](VenueSpread.cs). No bid can use a carried-forward peer price. Once paired data resume, any remaining inventory is offered close to market during warm-up.
2. **Measure relative value.** Let B and O be Binance and OKX closes. Compute the premium P = 10,000 × (B/O − 1) in basis points. Center it on the median of the **prior** 42 paired premiums. Divide the residual by max(0.5 bp, 1.4826 × median absolute deviation). Use the residual, score and change in P as-is for Binance, and reverse all three signs for OKX.
3. **Find the lagging venue.** A bid needs a local residual ≤ −1.5 bp, score ≤ −2.25, a widening discount and a positive one-bar return at the other venue. This identifies relative lag at a completed close. It cannot establish which exchange moved first inside the bar.
4. **Skew the bid.** For each venue let W be the median of (high − low) / close over its previous 42 bars. Let u be local inventory at the current close divided by 8,000 USDT, capped at one. Discount the local close by max(0.20%, 0.30 × W) × (1 + u), rounding the bid down to the tick. Buy at most 3,500 × (1 − u) USDT at the reference close. Also limit projected inventory to 8,000 USDT at that close and check local cash after a fee reserve. A price move can subsequently lift inventory value above the cap.
5. **Offer owned ETH.** When the score recovers to at least −0.5, offer the local position at the higher of the close plus max(0.10%, 0.20 × W × (1 − u)) and average cost plus two instrument maker fees and 10 bp. Round up to a tick. At six bars since the first fill, a 3% adverse close, or full capacity, abandon that floor and offer one tick above the close. Sales are reduce-only and bounded by free ETH. This is an exit request, never a guaranteed stop.
6. **Retire stale orders.** Each venue processes the resting quote before that venue’s next close callback cancels any remainder. A pending order blocks replacement. New quotes use a matched pair and a fixed evaluation order. From 2025-12-30 00:00 UTC, only one-tick exit offers are permitted. The replay was already flat at this cutoff. On shutdown the strategy cancels quotes and does not force a market sale.

## Execution and stress tests

The 8,772 events are two series of 4,386 closed candles each from 2024-01-01 04:00 through 2026-01-01 00:00 UTC. Both venues use separate netting cash accounts, available-size fills, a 1% volume cap, the OHLC path, zero added latency, zero additional slippage, seed 101 and limit-touch fill probability 1. No fill hit the volume cap. Both tick sizes are 0.01 USDT. Quantity steps are 0.0001 ETH for Binance and 0.000001 ETH for OKX. Binance maker/taker rates are 10/10 bp and OKX uses 8/10 bp. No parameter overrides apply.

- **Ignore exact touches.** With `probFillOnLimit` set to 0, the timing-stripped report was identical. All fills traded through their limit in the simulated path. The smallest excursion past a filled limit was 0.49 USDT on Binance and 0.76 USDT on OKX. This test says little about queue priority.
- **Double execution fees.** Holding the instrument assumptions used for quotes fixed, doubling the simulated fee rates cost 749.85666501 USDT in total and left +445.41184129 USDT net, with 0.40966362% maximum drawdown.
- **Reverse the input streams.** The same fills, orders, positions, account records and equity resulted. Two simultaneous fills exchanged their order in the fills array. The original configuration repeats byte for byte after the timing exclusions.

A truncated replay through 2025-01-01 00:00 UTC reproduced the first 121 orders, 76 fills, 37 positions and all corresponding equity points. In separate checks, removing the Binance close at the first OKX signal prevented that bid and forced a fresh warm-up. Moving the reduce-only cutoff to the first fill prevented any further bids while allowing the position to sell.

## What can go wrong

- A bar low through a bid says nothing about queue depth at that price. OHLC may exaggerate passive fills or understate latency and adverse selection. Last trades are imperfect proxies for a contemporaneous cross-venue spread.
- A sustained selloff can strand inventory even when an exit is urgent. Four positions lasted seven bars in the sample after quotes had to wait for a subsequent bar. Exposure can outlive the configured age or the test horizon.
- Venue dislocations can persist during outages. The replay assumes usable local cash, timely cancels and stable fees, with no borrowing or inter-venue transfers. It does not implement live recovery of orders and positions.
- A modest number of completed trades and a high win rate offer limited evidence about tail losses. These results describe a bar-based simulation.

## Reproduce the run

Use the repository root with this submission present, **BYTEX Engine 1.0.3** at [`3019939`](https://github.com/BYTEX-TRADE/bytex/commit/3019939dab7045b6fc9102ba1a93f1e6407f760e) (`3019939dab7045b6fc9102ba1a93f1e6407f760e`), the .NET 10 SDK and Python 3.10+ with the standard library. Run the blocks in one Bash session, with `python` on PATH, assertions enabled and fresh `catalog` and `reports` paths. The raw market data stay outside Git.

### 1. Verify the public candles and import the catalog

Sources — [OKX history candles](https://www.okx.com/docs-v5/en/#rest-api-market-data-get-candlesticks-history) and [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints). The script keeps exchange decimal strings, checks the full UTC grid and hashes ASCII CSV with CRLF line endings. It verifies the open-stamped bytes, then adds 14,400,000 ms to each open to stamp the **exclusive** end of the bar. Only that second file enters the Engine. A change upstream stops the run. The instrument values below freeze the replay assumptions, including precision and fee rates, independently of today's exchange metadata.

```bash
set -euo pipefail
test ! -e ./catalog
test ! -e ./reports
example=examples/community/slx202-multi-venue-eth-lead-lag-maker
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
save("binance-spot-ETHUSDT-4h-2024-2025.csv",
     binance("https://data-api.binance.vision/api/v3/klines", "ETHUSDT"),
     "a886166d564fbad9e5be6efd3997d8a57f502a3f827451951c109eb31dc9c442",
     "f07f8062b407b988d1bf75ff5f5faa70e471598193d6834d8b316f38932317a5")
save("okx-spot-ETH-USDT-4h-2024-2025.csv",
     okx("ETH-USDT"),
     "1af4a705a7d3fb24949bedfe30a6ecb32e33b89c0dfacc06d01888622b6fc8ff",
     "7f9e6a8ea39ccbab06e5b0a9352d0c0fdc510ca0ede3c0e2443ad81f41c77900")

Path(tmp, "ETHUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/ETHUSDT","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":4,"priceIncrement":"0.01","sizeIncrement":"0.0001","multiplier":"1","lotSize":"0.0001","maxQuantity":"9000.0000","minQuantity":"0.0001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
Path(tmp, "ETH-USDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/OKX/ETH-USDT","rawSymbol":"ETH-USDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":6,"priceIncrement":"0.01","sizeIncrement":"0.000001","multiplier":"1","lotSize":"0.000001","maxQuantity":"999999999999.000000","minQuantity":"0.000100","maxNotional":"20000000.00000000 USDT","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.0008,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-ETHUSDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/ETHUSDT" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT/hour/4/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETH-USDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/okx-spot-ETH-USDT-4h-2024-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/OKX/ETH-USDT" \
  --candle-series "bx-candle:v2/OKX/ETH-USDT/hour/4/last/provider"
```

### 2. Run twice and check the shipped examples

```bash
dotnet build "$example/Slx202MultiVenueEthMaker.csproj" -o "$tmp/plugins"
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output "$tmp/repeat"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

### 3. Compare the evidence

Both local runs matched byte for byte after removing only the three timing lines. The SHA-256 of those bytes with Windows line endings was `65274b1105b2bc534124b1845a0ad31848d31932bc146ac09551f6b0bbe99018`. The first assertion below makes the same strict comparison. A separate comparison tolerates Git checkout line endings for the submitted file. The original [result.json](result.json) retains all three fields.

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
assert hashlib.sha256(lf).hexdigest() == "41290362972f0053c42a9163cb18a260116c57b73937707204f05f4d31735c69"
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
cmd += ["--plugins", tmp / "plugins"]
for label in ('noTouch', 'reversed', 'stress'):
    cfg = json.loads((example / "backtest.json").read_bytes())
    payload = cfg["strategies"][0]["payload"]
    if label == "reversed":
        cfg["data"].reverse()
    elif label == "noTouch":
        for v in cfg["venues"]:
            v["probFillOnLimit"] = 0
    else:
        for v in cfg["venues"]:
            for side in ("maker", "taker"):
                v["fees"][side] *= 2
    config = tmp / (label + "-backtest.json")
    config.write_text(json.dumps(cfg))
    subprocess.run(cmd + ["backtest", "--config", config, "--output", tmp / label], check=True)
PY
```

### 5. Reconcile the two books

This checks the original bid conditions, one-bar lifetimes, nonnegative local inventory, order limits against the matching candles, fees and per-venue net cash flows. It also reports each side’s aggregate fill-to-close markout in USDT. This is signed quantity × (the local close of the fill bar − fill price), before fees. It measures the immediate price move, not the complete trade return.

```bash
python - "$example" "$tmp" <<'PY'
import csv, json, sys
from collections import Counter
from decimal import Decimal as D
from pathlib import Path
from statistics import median

example, tmp = map(Path, sys.argv[1:])
r = json.loads((example / "result.json").read_bytes(), parse_float=D)
cfg = json.loads((example / "backtest.json").read_bytes(), parse_float=D)["strategies"][0]["payload"]
files = {"BINANCE": "binance-spot-ETHUSDT-4h-2024-2025.csv",
         "OKX": "okx-spot-ETH-USDT-4h-2024-2025.csv"}
bars = {}
for venue, name in files.items():
    with (tmp / name).open(newline="") as f:
        bars[venue] = {int(b["timestamp"]) * 1_000_000:
                       tuple(D(b[k]) for k in ("low", "high", "close"))
                       for b in csv.DictReader(f)}
grid = sorted(bars["BINANCE"])
assert grid == sorted(bars["OKX"])
index = {t: i for i, t in enumerate(grid)}
spread = [10000 * (bars["BINANCE"][t][2] / bars["OKX"][t][2] - 1) for t in grid]
trades = {f["clientOrderId"]: f for f in r["fills"]}
assert len(trades) == len(r["fills"])
hour = 3600 * 10**9
for venue, sign, other in [("BINANCE", 1, "OKX"), ("OKX", -1, "BINANCE")]:
    orders = [o for o in r["orders"] if o["marketKey"].split("/")[1] == venue]
    counts, cost, marks = Counter(), Counter(), Counter()
    inventory = gross = D(0)
    for o in sorted(orders, key=lambda x: x["createdTime"]):
        t, side, status = o["createdTime"], o["side"], o["status"]
        assert o["type"] == "limit" and status in ("filled", "canceled")
        counts[side, status] += 1
        px = D(o["price"])
        now = bars[venue][t][2]
        if side == "buy":
            assert px < now and t < cfg["reduceOnlyFrom"]
            assert (inventory + D(o["quantity"])) * now <= cfg["inventoryLimit"]
            i = index[t]
            w = spread[i-cfg["lookback"]:i]
            center = median(w)
            scale = max(D("0.5"), D("1.4826") * median(abs(x-center) for x in w))
            gap = sign * (spread[i] - center)
            assert gap <= -cfg["minGapBps"] and gap / scale <= -cfg["entryScore"]
            assert sign * (spread[i] - spread[i-1]) < 0
            assert bars[other][t][2] > bars[other][grid[i-1]][2]
        else:
            assert px > now and D(o["quantity"]) <= inventory
        assert o["tsLast"] == t + 4 * hour
        if status == "canceled":
            assert o["clientOrderId"] not in trades
            continue
        fill = trades[o["clientOrderId"]]
        assert fill["liquiditySide"] == "maker" and fill["eventTime"] == o["tsLast"]
        lo, hi, close = bars[venue][fill["eventTime"]]
        price = D(fill["lastPx"])
        assert (lo <= px and price <= px) if side == "buy" else (hi >= px and price >= px)
        signed = D(fill["lastQty"]) * (1 if side == "buy" else -1)
        inventory += signed
        assert inventory >= 0
        gross -= signed * price
        cost[side] += D(fill["commission"].split()[0])
        marks[side] += signed * (close - price)
    assert inventory == 0
    filled = counts["buy", "filled"] + counts["sell", "filled"]
    print(venue, counts, "fill %", 100 * D(filled) / len(orders),
          "cancel %", 100 * D(len(orders) - filled) / len(orders))
    print("gross", gross, "fees", cost, "net", gross - sum(cost.values()), "markouts", marks)
PY
```
