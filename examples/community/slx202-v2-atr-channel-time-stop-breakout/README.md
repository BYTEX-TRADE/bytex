# ATR Channel Time Stop Breakout

**Binance spot ETHUSDT · 1h · 2025 · long only**

Can an hourly break above a volatility channel keep moving for 18 hours? The [V2 document](strategy.json) tests the first escape after a return to the center. It compares volume with the **same UTC hour on the previous two days** to allow for intraday variation. The [backtest](backtest.json) starts flat with 100,000 USDT.

## Results and costs

The [Engine report](result.json) shows **+557.49787568 USDT** after 2,148.35265932 USDT in commissions. One winner made 2,250.58417532 USDT, more than the total profit. The volume filter reduced turnover but showed no net advantage over the unfiltered control in this year.

| USDT account, full period | Value |
| --- | ---: |
| Ending cash | 100,557.49787568 USDT |
| Return | 0.55749787568% |
| Maximum drawdown at hourly samples | 2,780.90343239 USDT (2.71700751%) |
| Orders / fills / canceled protective stops | 146 / 128 / 18 |
| Wins / losses / open positions | 28 / 36 / 0 |
| Mean holding time | 11 h 15 min |
| Faults / rejected orders / volume-capped fills | 0 / 0 / 0 |

All fills were takers. Commissions on 64 entries were 1,072.82340440 USDT. The 46 stop executions cost 781.22134438 USDT and the 18 market exits cost 294.30791054 USDT. The buy and sell notionals sum to 2,148,352.659313 USDT.

| Final exit | Positions | Position P&L after both sides’ fees, USDT |
| --- | ---: | ---: |
| Initial stop unchanged | 33 | −10,315.10456576 |
| Stop tightened at least once | 13 | +2,634.03131692 |
| 18-bar clock | 18 | +8,238.57112452 |

The last block below reconstructs this table. Survivors naturally dominate the time-stop group. Its profit cannot establish that the clock improved results. One trade crossed the July boundary. Using `equityCurves.USDT` through 2025-07-01 00:00 UTC, marked equity gained 17.29029994 USDT in the first interval and 540.20757574 USDT thereafter.

## How the three phases work

1. **Balance.** Compute the EMA of 36 closes and ATR(24). Require two consecutive closes inside EMA ± 1 ATR, a flat book and at least 48 bars of volume history. These are location conditions. There is no squeeze or previous-high test.
2. **Watch.** The next 12 closes get one attempt. Buy the first upward cross of EMA + 2 ATR if the volume ratio is at least 1.5. Both EMA and ATR include the completed signal bar. A rejected volume test, a close below EMA − 2 ATR, or expiry consumes the setup. A qualified cross at the deadline wins. A new attempt needs two fresh central closes.
3. **Exposed.** A single market buy feeds `risk.exit`. The hard stop is two entry-bar ATRs below the fill, rounded to a tick. That distance defines R. A close at +1R or more starts a ratcheting trail two current ATRs behind the close. If still open after 18 bars, exit at market and retire the protective order. There is no price target or add-on.

**Volume arithmetic.** For a lag of k hours, `ind.slope` with `percent=false` gives (V[t] − V[t−k]) / k. Subtract k times that slope from current base volume to recover the lag. Apply this for 24 and 48 hours, then divide current volume by the average of the two reconstructed values. A zero denominator yields no signal. With these complete hourly data, the two lags are aligned to the UTC hour.

A separate pass over the candles using reported exit times recovered all 64 entries. Of 413 watch windows, 256 expired, 79 broke down, 13 failed the volume test, 64 led to a buy and one remained armed at the end. Entry volume ratios ranged from 1.505 to 11.721 (median 2.637).

**Sizing.** Divide 0.30% of free USDT by twice ATR(24). Limit the estimated notional to both 20% of free USDT and 20,000 USDT. The quantity step is 0.0001 ETH and tick size is 0.01 USDT. At signal closes the smallest and largest resulting notionals were 6,892.476446 and 19,999.961592 USDT. Fees, rounding and a different fill price change realized risk.

## Execution and sensitivity

Use all 8,760 hourly closes from 2025-01-01 01:00 through 2026-01-01 00:00 UTC, inclusive. One cash venue uses netting, zero added latency, the Engine OHLC path, available-size fills and a 1% bar-volume participation limit. Both fee rates are 10 bp per side. The limit-fill and slippage probabilities are 1, with one adverse tick on market execution and seed 101. No overrides or end-of-run liquidation are used in the saved case.

| Run | Fills | Net P&L in USDT | Commissions in USDT | Max drawdown |
| --- | ---: | ---: | ---: | ---: |
| Volume threshold zero | 152 | +580.58709022 | 2,491.83664078 | 2.37428525% |
| Submitted threshold 1.5 | 128 | +557.49787568 | 2,148.35265932 | 2.71700751% |
| Submitted threshold and double fees | 128 | −1,590.77429372 | 4,258.11799372 | 3.34221621% |

The first control keeps the same history requirement. Removing the threshold changes when the system is flat, so later windows can differ. The high-cost control reruns sizing on the lower cash balance.

## What can go wrong

- Two reference hours are a small sample. An outage or holiday can make ordinary activity look exceptional. A missing candle would also shift the lag comparison.
- An abrupt jump lifts the channel and widens the stop. A later gap can fill well beyond it. The clock limits bar count, with no guarantee of an executable price.
- A signal can fill at its own close plus a tick in this simulation. Real latency and spreads may cost more. OHLC bars cannot establish the intrabar path or queue depth.
- The 2025 sample is short and fee-sensitive. An in-sample positive return this small does not establish live profitability.

## Reproduce the run

Use the repository root with this submission present, **BYTEX Engine 1.0.1** at [`0cc833d`](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8) (`0cc833dadc17d5e616a2109f1c7f184541184ab8`), the .NET 10 SDK and Python 3.10+ with the standard library. Run the blocks in one Bash session, with `python` on PATH, assertions enabled and fresh `catalog` and `reports` paths. The raw market data stay outside Git.

### 1. Verify the public candles and import the catalog

Source — [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints). The script keeps exchange decimal strings, checks the full UTC grid and hashes ASCII CSV with CRLF line endings. It verifies the open-stamped bytes, then adds 3,600,000 ms to each open to stamp the **exclusive** end of the bar. Only that second file enters the Engine. A change upstream stops the run. The instrument values below freeze the replay assumptions, including precision and fee rates, independently of today's exchange metadata.

```bash
set -euo pipefail
test ! -e ./catalog
test ! -e ./reports
example=examples/community/slx202-v2-atr-channel-time-stop-breakout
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

start, end, step = 1735689600000, 1767225600000, 3600000
interval = "1h"
save("binance-spot-ETHUSDT-1h-2025.csv",
     binance("https://data-api.binance.vision/api/v3/klines", "ETHUSDT"),
     "cd103ed6aeef140ef786f5b8f5cd9abb706041fcae842df8a9d93753e17bdc74",
     "7876d719adbfc409768bb855c985be4d5e07fff2774ea90ef50de2ab1c89862d")

Path(tmp, "ETHUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/ETHUSDT","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":4,"priceIncrement":"0.01","sizeIncrement":"0.0001","multiplier":"1","lotSize":"0.0001","maxQuantity":"9000.0000","minQuantity":"0.0001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-ETHUSDT-1h-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/ETHUSDT" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider"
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

Both local runs matched byte for byte after removing only the three timing lines. The SHA-256 of those bytes with Windows line endings was `cb23b830a5623359e40e8925618a6ce79e5a94ce8d93c6c07056f9ebe3f1d870`. The first assertion below makes the same strict comparison. A separate comparison tolerates Git checkout line endings for the submitted file. The original [result.json](result.json) retains all three fields.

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
assert hashlib.sha256(lf).hexdigest() == "40c73fa4c8e5290e41c7fc96150b1b902647c68bd52c8a39deda825d1989e2db"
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
for label in ("noVolume", "stress"):
    cfg = json.loads((example / "backtest.json").read_bytes())
    payload = cfg["strategies"][0]["payload"]
    if label == "noVolume":
        payload["parameterOverrides"] = {"volumeRatio": 0}
    else:
        for v in cfg["venues"]:
            for side in ("maker", "taker"):
                v["fees"][side] *= 2
    config = tmp / (label + "-backtest.json")
    config.write_text(json.dumps(cfg))
    subprocess.run(cmd + ["backtest", "--config", config, "--output", tmp / label], check=True)
PY
```

### 5. Attribute the exits

An order's final trigger can be below the entry even after an amendment. Compare it with the original tick-rounded trigger. A canceled stop must pair with a position held for exactly 18 hours.

```bash
python - "$tmp" <<'PY'
import csv, json, sys
from collections import Counter
from decimal import Decimal as D
from pathlib import Path

tmp = Path(sys.argv[1])
r = json.loads(Path("reports/slx202-v2-atr-channel-time-stop-breakout/result.json")
               .read_bytes(), parse_float=D)
pos = {p["tsOpened"]: p for p in r["positions"]}
stops = {o["createdTime"]: o for o in r["orders"] if o["type"] == "stopMarket"}
counts, pnl = Counter(), Counter()
atr, previous = D(0), None
with (tmp / "binance-spot-ETHUSDT-1h-2025.csv").open(newline="") as f:
    for n, row in enumerate(csv.DictReader(f), 1):
        t = int(row["timestamp"]) * 1_000_000
        h, l, c = (D(row[x]) for x in ("high", "low", "close"))
        tr = h - l if previous is None else max(h - l, abs(h - previous), abs(l - previous))
        previous = c
        atr += (tr - atr) / min(n, 24)
        if t not in pos:
            continue
        p, order = pos[t], stops[t]
        initial = (p["avgPxOpen"] - 2 * atr).quantize(D("0.01"))
        last = D(order["triggerPrice"])
        assert last >= initial
        if order["status"] == "canceled":
            assert p["tsClosed"] - t == 18 * 3600 * 10**9
            reason = "clock"
        else:
            assert order["tsLast"] == p["tsClosed"]
            reason = "trail" if last > initial else "initial"
        counts[reason] += 1
        pnl[reason] += D(p["realizedPnl"].split()[0])
assert sum(counts.values()) == len(pos) == len(stops)
print(counts, pnl)
PY
```
