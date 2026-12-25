# Perpetual Basis Volatility Regime Switch

**Binance ETHUSDT spot and ETHUSDT-PERP · 1h · 2025 · USDT margin**

The [C# plugin](BasisPlugin.cs) joins the two markets at their bar closes. In quiet conditions it fades an unusual perpetual premium or discount. When realized spot volatility expands, it can follow a dislocation in the direction of spot momentum. Spot supplies information only. There is one unhedged perpetual leg and no funding signal.

## What the Engine measured

The [submitted result](result.json) earned **185.32833834 USDT** after commissions, before funding. The two regimes behaved very differently. Quiet-market fades lost money in both directions. The entire combined gain was smaller than a single 2,195.68547090 USDT winner.

| USDT account in [backtest.json](backtest.json) | Value |
| --- | ---: |
| Starting / ending balance | 100,000 / 100,185.32833834 USDT |
| Net return | 0.18532833834% |
| Maximum drawdown at sampled closes | 2,539.76737974 USDT (2.47239232%) |
| Orders / fills / canceled stops | 442 / 310 / 132 |
| Long / short positions | 80 / 75 |
| Wins / losses / open | 61 / 94 / 0 |
| Faults / liquidations / rejected orders / volume-capped fills | 0 / 0 / 0 / 0 |

The first 77 positions earned 824.59466264 USDT through 2025-07-01 00:00 UTC. The account was flat at that boundary. The next 78 lost 639.26632430 USDT. These are parts of one continuous sample.

### Regime attribution

The table groups **completed positions by entry rule**. Gross means the change in perpetual price realized on those fills before commissions, so it includes simulated execution prices. A convergence in basis can still lose money on a directional position.

| Entry mode | Side | Positions | Gross USDT | Fees USDT | Net USDT |
| --- | --- | ---: | ---: | ---: | ---: |
| Fade | Long | 61 | −328.69216000 | 825.75077336 | −1,154.44293336 |
| Fade | Short | 52 | −296.41464000 | 705.68222955 | −1,002.09686955 |
| Trend | Long | 19 | +2,365.15118000 | 155.04746988 | +2,210.10371012 |
| Trend | Short | 23 | +325.23033000 | 193.46589887 | +131.76443113 |
| **Total** | | **155** | **+2,065.27471000** | **1,879.94637166** | **+185.32833834** |

The 113 fades exited on convergence (94) or protective stop (19). The 42 trend trades exited on a drift reversal (29), an opposite basis shock (8), a protective stop (4) or the holding limit (1). The attribution script below reconstructs every entry from the verified candles.

### Commissions and omitted funding

- All 310 fills were taker fills on the perpetual, with 3,759,892.74345 USDT of two-way notional. The model charges 5 bp taker and 2 bp maker. Market orders cost 1,735.58865279 USDT and stop executions 144.35771887 USDT. No spot commission was incurred.
- Doubling both rates in a separate run produced 3,738.39662113 USDT of commissions, **−1,681.98103113 USDT** net and 3.72577633% maximum drawdown. The strategy recalculates size from free cash, so charges need not double exactly.
- The submitted two bar streams generate no funding events. A separate check against 1,095 public ETHUSDT settlements found a **0.70527904 USDT** net funding cost across 60 overlaps at the published timestamps. Flooring settlement timestamps to the hour gave 71 overlaps costing 1.89073691 USDT. Entry and exit often fall exactly on the hour. Neither calculation changes the Engine report or replays the resulting margin and sizing changes.

## Signal and execution

[The rolling window](BasisWindow.cs) uses decimal arithmetic. [The strategy](BasisStrategy.cs) acts once per matching event time, after both final, positive closes arrive. It ignores revisions and stale observations. A newer slot drops an unmatched close. A missing hourly pair clears history. On the next pair, a position with no valid signal exits, and entries wait for fresh history.

1. Compute basis in bp as **10,000 × (perpetual / spot − 1)**. Subtract its previous 72-hour mean and divide by the population standard deviation of those same 72 observations. Both reference statistics exclude the current pair.
2. Compute F and S, the root mean squares of the preceding 24 and 168 one-hour spot returns, using simple returns ending at t−1. This requires 169 previous paired closes. The six-hour drift D is spot[t] / spot[t−6] − 1. Degenerate windows do not qualify.
3. Require |z| ≥ 2, a deviation from the mean of at least 1.5 bp, and F ≤ 2%. In the **fade** regime F ≤ S and |D| ≤ 2F. Sell a positive shock and buy a negative one. In the **trend** regime F ≥ 1.2S and sign(z) × D ≥ F. Trade with the shock. Otherwise stay flat. Keep the entry mode until exit.
4. For a fade, exit if side × z ≥ −0.25 or after 12 bars. For a trend, exit if side × D ≤ 0, side × z ≤ −1 or after 24 bars. Side is +1 long and −1 short. Wait four hours after closing before a new entry.

**Sizing and protection.** Set the stop distance to the signal price times max(1%, 2.5F), rounded up to a 0.01 USDT tick. Divide 0.20% of free USDT by that distance. Cap initial exposure at 15% of free funds and 15,000 USDT, floor to 0.001 ETH and check venue limits. On opening, submit a reduce-only stop at that distance from the actual fill. Normal exits cancel remaining protection after the position closes. An unexpected loss of protection requests a reduce-only exit. The saved run ended flat before shutdown.

**Replay assumptions.** Both series have 8,760 provider bars covering 2025-01-01 01:00 through 2026-01-01 00:00 UTC inclusive, giving 17,520 input events. The margin account uses netting and 1× requested and applied leverage. The pinned linear contract has unit multiplier, 5% initial and 2.5% maintenance margin inputs. The simulator uses the OHLC path, zero added latency, seed 101, limit-fill and market slippage probabilities of 1, one adverse tick on market orders, available-size fills and a 1% bar-volume cap. No parameter overrides.

## Verification beyond repeatability

- Reversing the two data entries in the configuration produced the same report bytes after excluding the three timing fields. Both possible arrivals must wait for a synchronized pair.
- Shortening the run through 2025-07-01 00:00 UTC reproduced all 154 fills, all 77 positions, the account events and the USDT curve up to the cut. All 217 orders matched by client ID. Some same-time order rows appeared in a different order in the shorter report.
- In a separate copy, dropping the spot close at 2025-01-15 09:00 UTC forced a `datagap` exit at 10:00 and a new warm-up. The provider rejected a swapped-in perpetual series in the spot field, a zero risk fraction and an unknown parameter.

## What can go wrong

- Last-trade basis is noisy. Different closing prints can produce a statistical outlier with no tradable mispricing. A short perpetual can lose on a rising market even when the premium narrows.
- Realized volatility lags, and a regime can switch during a trade. Gaps and stop slippage can exceed the risk budget. Missing inputs can delay discretionary exits until the next complete pair.
- Hourly OHLC cannot reproduce order-book liquidity, mark-triggered liquidation or intrabar sequencing. The zero-latency close fill, constant fees and flat-start lifecycle are research assumptions. The plugin does not restore live positions after a restart.
- The single-year result is fragile to trading costs and dominated by a few outsized moves. The regime split is descriptive, with no independent forward test.

## Reproduce the run

Use the repository root with this submission present, **BYTEX Engine 1.0.1** at [`0cc833d`](https://github.com/BYTEX-TRADE/bytex/commit/0cc833dadc17d5e616a2109f1c7f184541184ab8) (`0cc833dadc17d5e616a2109f1c7f184541184ab8`), the .NET 10 SDK and Python 3.10+ with the standard library. Run the blocks in one Bash session, with `python` on PATH, assertions enabled and fresh `catalog` and `reports` paths. The raw market data stay outside Git.

### 1. Verify the public candles and import the catalog

Sources — [Binance spot klines](https://developers.binance.com/docs/binance-spot-api-docs/rest-api/market-data-endpoints) and [Binance USD-M klines](https://developers.binance.com/docs/derivatives/usds-margined-futures/market-data/rest-api/Kline-Candlestick-Data). The script keeps exchange decimal strings, checks the full UTC grid and hashes ASCII CSV with CRLF line endings. It verifies the open-stamped bytes, then adds 3,600,000 ms to each open to stamp the **exclusive** end of the bar. Only that second file enters the Engine. A change upstream stops the run. The instrument values below freeze the replay assumptions, including precision and fee rates, independently of today's exchange metadata.

```bash
set -euo pipefail
test ! -e ./catalog
test ! -e ./reports
example=examples/community/slx202-perp-basis-vol-regime-switch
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
save("binance-usdm-ETHUSDT-1h-2025.csv",
     binance("https://fapi.binance.com/fapi/v1/klines", "ETHUSDT"),
     "373980b74e2eda9ee68bdd8345c7baed7a04529877320dda11589f59921f0bea",
     "c0085235ef12d28d8e4b93618c0666ea4e0b93f9e8ed320465a4e02dc467a782")

Path(tmp, "ETHUSDT.json").write_text(
    '{"kind":"CurrencyPair","id":"bx-market:v2/BINANCE/ETHUSDT","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"spot","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":4,"priceIncrement":"0.01","sizeIncrement":"0.0001","multiplier":"1","lotSize":"0.0001","maxQuantity":"9000.0000","minQuantity":"0.0001","maxNotional":"9000000.00000000 USDT","minNotional":"5.00000000 USDT","maxPrice":"1000000.00","minPrice":"0.01","marginInit":0,"marginMaint":0,"marginSource":"notMargined","makerFee":0.001,"takerFee":0.001,"eventTime":0,"createdTime":0}',
    encoding="ascii")
Path(tmp, "ETHUSDT-PERP.json").write_text(
    '{"kind":"CryptoPerpetual","id":"bx-market:v2/BINANCE/ETHUSDT-PERP","rawSymbol":"ETHUSDT","assetClass":"crypto","instrumentClass":"swap","quoteCurrency":"USDT","baseCurrency":"ETH","settlementCurrency":"USDT","isInverse":false,"pricePrecision":2,"sizePrecision":3,"priceIncrement":"0.01","sizeIncrement":"0.001","multiplier":"1","lotSize":"0.001","maxQuantity":"10000.000","minQuantity":"0.001","minNotional":"20.00000000 USDT","maxPrice":"306177.00","minPrice":"39.86","marginInit":0.05,"marginMaint":0.025,"marginSource":"venueWideDefault","makerFee":0.0002,"takerFee":0.0005,"eventTime":0,"createdTime":0}',
    encoding="ascii")
PY
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-spot-ETHUSDT-1h-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/ETHUSDT" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider"
dotnet "$cli" catalog add-instrument --path ./catalog --file "$tmp/ETHUSDT-PERP.json"
dotnet "$cli" catalog import-csv --path ./catalog --kind bars \
  --file "$tmp/binance-usdm-ETHUSDT-1h-2025.csv" --timestamp-format unix_ms \
  --instrument "bx-market:v2/BINANCE/ETHUSDT-PERP" \
  --candle-series "bx-candle:v2/BINANCE/ETHUSDT-PERP/hour/1/last/provider"
```

### 2. Run twice and check the shipped examples

```bash
dotnet build "$example/Slx202PerpBasisRegime.csproj" -o "$tmp/plugins"
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output ./reports
dotnet run --project src/Bytex.Cli --no-restore -- --plugins "$tmp/plugins" backtest --config "$example/backtest.json" --output "$tmp/repeat"
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj --no-restore --nologo --verbosity minimal --filter "FullyQualifiedName~ShippedExampleTests|FullyQualifiedName~ExampleStrategyTests|FullyQualifiedName~TestSuiteAuditTests"
```

### 3. Compare the evidence

Both local runs matched byte for byte after removing only the three timing lines. The SHA-256 of those bytes with Windows line endings was `5576ea0d08d94135a602ae6c59aa2382d4c9fcb8124129139f0980609dbe090c`. The first assertion below makes the same strict comparison. A separate comparison tolerates Git checkout line endings for the submitted file. The original [result.json](result.json) retains all three fields.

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
assert hashlib.sha256(lf).hexdigest() == "9eaa5dabbaf82bb9eddaf93531f161cf7322a1a2c94785ee7501b7464342185e"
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
for label in ("reversed", "stress"):
    cfg = json.loads((example / "backtest.json").read_bytes())
    payload = cfg["strategies"][0]["payload"]
    if label == "reversed":
        cfg["data"].reverse()
    else:
        for v in cfg["venues"]:
            for side in ("maker", "taker"):
                v["fees"][side] *= 2
    config = tmp / (label + "-backtest.json")
    config.write_text(json.dumps(cfg))
    subprocess.run(cmd + ["backtest", "--config", config, "--output", tmp / label], check=True)
PY
```

### 5. Attribute each position to its entry regime

The following uses the two verified CSVs and the submitted report. It recomputes the signal using trailing windows that exclude the current bar. Each position has exactly one entry and one exit fill in this run. Every entry satisfies the regime tests, and the net P&L and commission totals must reconcile to the Engine.

```bash
python - "$example" "$tmp" <<'PY'
import csv, json, sys
from collections import Counter
from decimal import Decimal as D
from pathlib import Path

example, tmp = map(Path, sys.argv[1:])
settings = json.loads((example / "backtest.json").read_bytes(), parse_float=D)["strategies"][0]["payload"]
r = json.loads((example / "result.json").read_bytes(), parse_float=D)

def read(venue):
    with (tmp / f"binance-{venue}-ETHUSDT-1h-2025.csv").open(newline="") as f:
        return [(int(b["timestamp"]) * 1_000_000, D(b["close"])) for b in csv.DictReader(f)]

spot, perp = read("spot"), read("usdm")
assert [t for t, _ in spot] == [t for t, _ in perp]
times = {t: i for i, (t, _) in enumerate(spot)}
s = [price for _, price in spot]
basis = [10000 * (p / x - 1) for (_, p), x in zip(perp, s)]
ret2 = [(s[i] / s[i - 1] - 1) ** 2 for i in range(1, len(s))]
fees = Counter()
for f in r["fills"]:
    assert f["marketKey"] == "bx-market:v2/BINANCE/ETHUSDT-PERP"
    fees[f["eventTime"]] += D(f["commission"].split()[0])
counts, cost, net, exits = Counter(), Counter(), Counter(), Counter()
for p in r["positions"]:
    t = p["tsOpened"]
    i = times[t]
    assert i >= 169
    window = basis[i-72:i]
    mu = sum(window) / 72
    sigma = (sum((b - mu) ** 2 for b in window) / 72).sqrt()
    gap = basis[i] - mu
    z = gap / sigma
    fast = (sum(ret2[i-25:i-1]) / 24).sqrt()
    slow = (sum(ret2[i-169:i-1]) / 168).sqrt()
    drift = s[i] / s[i-6] - 1
    side = 1 if p["entrySide"] == "long" else -1
    assert abs(gap) >= settings["minGapBps"] and abs(z) >= settings["entryZ"]
    assert fast <= D("0.02")
    if fast <= slow:
        mode = "fade"
        assert abs(drift) <= 2 * fast and side * z < 0
    else:
        mode = "trend"
        assert fast / slow >= settings["expansionRatio"]
        assert side * drift >= fast and side * z > 0
    key = mode, p["entrySide"]
    counts[key] += 1
    exits[mode, p["exitReason"]] += 1
    cost[key] += fees[t] + fees[p["tsClosed"]]
    net[key] += D(p["realizedPnl"].split()[0])
c = next(x for x in r["currencies"] if x["currency"] == "USDT")
assert sum(cost.values()) == c["totalCommissions"] and sum(net.values()) == c["totalPnl"]
for key in sorted(counts):
    print(key, counts[key], "gross", net[key] + cost[key], "fees", cost[key], "net", net[key])
print(exits)
PY
```

### 6. Optional funding sensitivity

This last block uses [Binance funding history](https://developers.binance.com/docs/derivatives/usds-margined-futures/market-data/rest-api/Get-Funding-Rate-History). The digest covers lines of funding time in milliseconds, rate and mark price, separated by commas, LF endings and no header. For each observation, charge signed ETH quantity × mark × rate to the position held immediately before the timestamp. A positive cost reduces P&L. Repeating with timestamps floored to the hour tests boundary sensitivity.

```bash
python - "$example" <<'PY'
import hashlib, json, sys, time
from decimal import Decimal as D
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import urlopen

r = json.loads((Path(sys.argv[1]) / "result.json").read_bytes(), parse_float=D)
cursor, end = 1735689600000, 1767225600000
history = []
while cursor < end:
    query = urlencode(dict(symbol="ETHUSDT", startTime=cursor, endTime=end-1, limit=1000))
    for attempt in range(4):
        try:
            with urlopen("https://fapi.binance.com/fapi/v1/fundingRate?" + query, timeout=45) as f:
                page = json.load(f)
            break
        except (OSError, ValueError):
            if attempt == 3:
                raise
            time.sleep(2 ** attempt)
    assert isinstance(page, list)
    for x in page:
        t = x["fundingTime"]
        assert x["symbol"] == "ETHUSDT" and cursor <= t < end and D(x["markPrice"]) > 0
        history.append((t, x["fundingRate"], x["markPrice"]))
        cursor = t + 1
    if len(page) < 1000:
        break
data = "".join(f"{t},{rate},{mark}\n" for t, rate, mark in history).encode("ascii")
print(len(history), hashlib.sha256(data).hexdigest())
assert len(history) == 1095
assert hashlib.sha256(data).hexdigest() == "321be7621151603ae8fa4c784fb9225469a091d728d27254ef12484127c76a79"
for hourly in (False, True):
    cost, n = D(0), 0
    for ms, rate, mark in history:
        t = (ms - ms % 3600000 if hourly else ms) * 1000000
        for p in r["positions"]:
            if p["tsOpened"] < t <= p["tsClosed"]:
                signed = D(p["peakQuantity"]) * (1 if p["entrySide"] == "long" else -1)
                cost += (signed * D(mark) * D(rate)).quantize(D("0.00000001"))
                n += 1
    print("hour floor" if hourly else "published", n, "net funding cost", cost)
PY
```
