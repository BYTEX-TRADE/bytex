# OKX Spot Post-Only Pullback Maker with Native OTO/OCO Bracket

**BTC-USDT · 4-hour closes · 2024–2025 · 100,000 USDT cash**

[Slx202.OkxPostOnlyOco](OkxPostOnlyOco.cs) is an original [Apache-2.0](../../../LICENSE) C# strategy. After a breakout it bids for a pullback to the previous high. If the market keeps rallying, the bid expires. If the bid fills, Bytex activates two linked exits. There is at most one bracket at a time.

The [submitted configuration](backtest.json) and [unedited engine report](result.json) use BTC-USDT. I also ran ETH-USDT with the same defaults. BTC earned more after fees, had a smaller drawdown and was profitable in both years. Choosing the pair on this sample introduces selection bias. Each run closed only 27 trades.

## Results

| Measure | BTC-USDT | ETH-USDT |
| --- | ---: | ---: |
| Ending cash (USDT) | 103,879.14849896 | 100,991.99819257 |
| Net realized P&L (USDT) | +3,879.14849895 | +991.99819257 |
| Return | +3.87914849895% | +0.99199819257% |
| Commissions included (USDT) | 634.92065903 | 452.89899768 |
| Maximum drawdown at sampled closes (USDT) | 2,116.44077278 | 3,665.23071979 |
| Maximum drawdown | 2.05550953% | 3.50212858% |
| Profit factor | 1.47814821 | 1.10991220 |
| Sharpe / Sortino | 0.602443 / 0.939921 | 0.174967 / 0.267862 |
| Wins / losses | 12 / 15 | 10 / 17 |
| Orders / fills | 138 / 54 | 147 / 54 |

Read the USDT row of `currencies`. BTC cash flows summed before rounding give a gain of 3,879.148498957 USDT. The engine reports ending cash to eight decimals and sums individually rounded position P&Ls for `totalPnl`. This explains the 0.00000001 USDT difference. The last BTC equity sample is 103,879.14849895 USDT.

| Pair | Year | Wins / closed | Net P&L (USDT) | Return | Max drawdown |
| --- | ---: | ---: | ---: | ---: | ---: |
| BTC-USDT | 2024 | 7 / 14 | +3,239.69441841 | +3.2397% | 2.0555% |
| BTC-USDT | 2025 | 5 / 13 | +639.45408054 | +0.6194% | 1.3428% |
| ETH-USDT | 2024 | 8 / 17 | +3,218.24418173 | +3.2182% | 2.1065% |
| ETH-USDT | 2025 | 2 / 10 | −2,226.24598916 | −2.1568% | 2.5551% |

These are continuous runs split at the 2025-01-01 00:00 UTC close. Both were flat then. Each year's return and drawdown start from its opening equity in `equityCurves.USDT`, resetting the peak at the split. BTC's 2025 gain was smaller than a single average winner. ETH gave back most of its first-year gain.

### Execution audit

| Leg | Simulated liquidity | BTC fills | BTC fees (USDT) | ETH fills | ETH fees (USDT) |
| --- | --- | ---: | ---: | ---: | ---: |
| Buy limit | Maker 0.08% | 27 | 295.93256561 | 27 | 210.85852742 |
| Sell take-profit limit | Maker 0.08% | 12 | 141.76673105 | 10 | 91.91034495 |
| Sell stop-market | Taker 0.10% | 15 | 197.22136237 | 17 | 150.13012531 |

- **BTC** had 39 maker fills out of 54 (72.22%). Of 46 bids, the strategy canceled 18 after four bars and one after the trend failed on the next bar. The venue canceled all 38 held children. The 12 targets canceled 12 stops and the 15 stops canceled 15 targets. All 138 orders finished filled (54) or canceled (84).
- **ETH** had 37 maker fills out of 54 (68.52%). Of 49 bids, 21 reached the four-bar limit and one lost its trend signal after one bar. The venue canceled 44 held children, 10 sibling stops and 17 sibling targets. All 147 orders finished filled (54) or canceled (93).
- Both runs ended with **zero open orders, open positions, locked balances, rejected or denied orders, and strategy faults**. No fill hit the volume cap. The report records fill liquidity, fees and terminal statuses. I also checked post-only flags, reduce-only flags, parent IDs and reciprocal links on all 95 native order lists in the engine cache.

## Trading rules

1. **Wait for a breakout.** Process each provider close once, ignoring revisions and stale bars. After 100 closes, require close > EMA(100), EMA(20) > EMA(50), ADX(14) ≥ 20 and 0 < ATR(14) / close < 3%. For a new bid the close must also exceed the highest high of the **previous** 20 bars. Skip the bar on which a position closed.
2. **Bid below the close.** Take the lower of the previous 20-bar high and `close − max(one tick, 0.5 × ATR)`. Round down to the price tick. Freeze the signal ATR. Round the stop at `bid − 3 × ATR` down and the target at `bid + 6 × ATR` up.
3. **Size from free USDT.** For free balance F, take the smaller of `0.005 × F / (bid − stop)` and `0.25 × F / (bid × (1 + fee reserve))`. Use the larger catalog fee (0.10%) because the cash venue checks affordability at the taker rate. Apply venue quantity and notional limits and floor to the size increment. All sizing uses decimal arithmetic. The 0.5% budget covers price risk to the rounded trigger. Fees and gaps can increase the realized loss.
4. **Submit one native list.** [OrderFactory.BracketOrder](../../../src/Bytex.Core/Trading/OrderFactory.cs) creates the post-only limit buy (OTO), a post-only limit sell and a stop-market sell. Both sells are reduce-only and linked as `Ouo`. [SimulatedExchange](../../../src/Bytex.Backtest/SimulatedExchange.cs) holds them until entry, then cancels the sibling on a fill (OCO behavior). The strategy never submits separate exits.
5. **Retire stale bids.** The venue matches each bar before the strategy sees its close. The bid gets up to four subsequent bars (16 hours). Cancel only the unfilled parent at the fourth close or on an earlier trend failure. A fresh breakout is unnecessary while waiting. Once long, the exits remain fixed even if the trend changes.

### A stop on the entry bar

A single OHLC move can cross both the bid and its stop. On ETH's 2024-03-05 20:00 UTC close, the low was 3,179.08, below both the 3,640.88 bid and 3,438.89 trigger. The default venue check would reject a newly activated stop already through the market. Both runs use `rejectStopOrdersAtMarket: false` so it can execute immediately. The strategy passes the factory orders to `SubmitOrderList` in **entry, target, stop** order, preserving the factory list ID and links. This puts the target on the book before the stop can fire and cancel it. That ETH trade recorded a maker buy, a taker stop and a canceled target at the same timestamp.

### What the simulation can establish

The candles are real OKX trades aggregated into bars. The fills are simulated by [Bytex](../../../src/Bytex.Backtest/OrderMatchingEngine.cs). The cash netting venue uses `ohlcPath`, a 10% bar volume cap, seed 42, zero latency, no added slippage and fill probability 1 on a limit touch. The path visits the extreme nearer the open first. The venue tests post-only crossing at submission and books a resting limit at its limit price when reached. Stops fill at the trigger on a continuous move or the available open on a gap.

Four-hour bars cannot establish the actual intrabar sequence, spread, queue position or available depth. Drawdowns between closes can be larger, and live orders may miss fills. Fees use one instrument snapshot throughout. The native links here describe the Bytex simulator. No live exchange routing or partial-fill behavior was tested.

### Restart checks

`OnSave` records the settings, last close time, bid submission index, last exit time and high/low/close history. `OnLoad` checks the version and settings and rebuilds the recursive indicators by replaying only their inputs. Snapshot size and replay time grow with the bar count. The engine owns the order IDs, cash, held children and positions.

The CLI starts clean with automatic persistence off. A separate streaming check called `Save()`, stopped and removed the strategy, registered a fresh instance, called `Load()` and started it again, retaining the venue and engine cache. Twelve replacements per pair covered warm-up, resting bids, imminent cancellations, open positions and the year boundary. Every checkpoint round-tripped byte for byte. Both final reports matched uninterrupted CLI runs after removing the three timing lines below.

## Reproduce both runs

Tested with Bytex 0.11.0 at `a0e400c3438e29dd0839bca6b081491c097606b2` and .NET SDK 10.0.405. Run the following Bash blocks in order from the repository root with Python 3 and fresh output directories. Only the Python standard library is needed. If the verified catalog is already at `./catalog`, skip the download and import.

### Build the CLI and plugin

```bash
set -e
example=examples/community/slx202-okx-postonly-oco
dotnet build src/Bytex.Cli/Bytex.Cli.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false
dotnet build "$example/Slx202OkxPostOnlyOco.csproj" -c Release -m:1 -p:UseSharedCompilation=false -nr:false
mkdir ./plugins
cp "$example/bin/Release/net10.0/Slx202OkxPostOnlyOco.dll" ./plugins/
bytex() { dotnet ./src/Bytex.Cli/bin/Release/net10.0/bytex.dll "$@"; }
```

Keep only that DLL in `./plugins`. The CLI supplies the shared assemblies and resolves `Slx202.OkxPostOnlyOco` through `bytex.importable`.

### Download and verify the candles

Use the public [OKX API](https://www.okx.com/docs-v5/en/) endpoint `GET /api/v5/market/history-candles`. Page backwards with `after`, keep confirmed spot candles and preserve the original OHLC and base-volume strings. The script verifies the full four-hour grid and both CSV SHA-256 digests per pair. The first hash in each tuple is for open timestamps, the second for close timestamps.

```bash
python3 - <<'PY'
import csv, hashlib, json, time
from pathlib import Path
from urllib.request import Request, urlopen

expected = {
    "BTC-USDT": ("c3747251f4d0f4dae0a3c1c4f4d1598f3605724981d38a197f5d1814df597b3a",
                 "9f9330efa3ddf13ae6ac0a96e6de9de8f4d82e38ae81b4dea25e22368a6aafe6"),
    "ETH-USDT": ("1af4a705a7d3fb24949bedfe30a6ecb32e33b89c0dfacc06d01888622b6fc8ff",
                 "7f9e6a8ea39ccbab06e5b0a9352d0c0fdc510ca0ede3c0e2443ad81f41c77900"),
}
start, end, step = 1704067200000, 1767225600000, 14400000
for symbol, hashes in expected.items():
    url = f"https://www.okx.com/api/v5/market/history-candles?instId={symbol}&bar=4H&limit=300"
    rows = {}
    cursor = end
    while cursor > start:
        req = Request(f"{url}&after={cursor}", headers={"User-Agent": "Bytex-OKX-replay/1.0"})
        for attempt in range(4):
            try:
                with urlopen(req, timeout=60) as response:
                    page = json.load(response)
                break
            except OSError:
                if attempt == 3:
                    raise
                time.sleep(2 ** attempt)
        if page["code"] != "0" or not page["data"]:
            raise RuntimeError((symbol, cursor, page.get("msg")))
        for row in page["data"]:
            t = int(row[0])
            if t >= cursor or row[8] != "1" or t in rows:
                raise ValueError((symbol, t))
            if t >= start:
                rows[t] = row[1:6]
        cursor = min(int(r[0]) for r in page["data"])
        time.sleep(0.25)
    if sorted(rows) != list(range(start, end, step)):
        raise ValueError((symbol, len(rows)))
    for folder, shift, digest in zip(("csv", "csv-closed"), (0, step), hashes):
        path = Path(folder) / f"okx-spot-{symbol}-4h-2024-2025.csv"
        path.parent.mkdir(exist_ok=True)
        with path.open("w", encoding="ascii", newline="") as file:
            out = csv.writer(file, lineterminator="\r\n")
            out.writerow(("timestamp", "open", "high", "low", "close", "volume"))
            out.writerows((t + shift, *rows[t]) for t in sorted(rows))
        actual = hashlib.sha256(path.read_bytes()).hexdigest()
        if actual != digest:
            raise ValueError((path, actual, digest))
        print(path, len(rows), actual)
PY
```

The open-time window is [2024-01-01, 2026-01-01) UTC. Adding 14,400,000 ms gives **4,386 closes per pair**, from 2024-01-01 04:00 through 2026-01-01 00:00 UTC inclusive. Only the close-stamped CSVs enter the catalog.

### Import OKX spot instruments and bars

```bash
bytex catalog fetch-instruments --path ./catalog --venue OKX --instrument-type Spot --quote USDT
for symbol in BTC-USDT ETH-USDT; do
  bytex catalog import-csv --path ./catalog --kind bars \
    --file "./csv-closed/okx-spot-${symbol}-4h-2024-2025.csv" \
    --instrument "bx-market:v2/OKX/$symbol" \
    --candle-series "bx-candle:v2/OKX/$symbol/hour/4/last/provider" --timestamp-format unix_ms
done
```

Check for changes in venue metadata before comparing runs. BTC used a 0.1 USDT price tick, 0.00000001 BTC size increment and 0.00001 BTC minimum. ETH used 0.01 USDT, 0.000001 ETH and 0.0001 ETH respectively. Both instruments had a 20,000,000 USDT maximum notional and the fee rates above.

### Run and compare

```bash
bytex --plugins ./plugins backtest --config "$example/backtest.json" --output ./reports
bytex --plugins ./plugins backtest --config "$example/backtest.json" --output ./reports-again
sed 's/BTC-USDT/ETH-USDT/g' "$example/backtest.json" > ./reports/eth.json
bytex --plugins ./plugins backtest --config ./reports/eth.json --output ./reports-eth
```

Each output directory contains `slx202-okx-postonly-oco/result.json`. The comparison changes only the two series identifiers. For the audit, group by creation timestamp because the strategy submits at most one list per close. The report omits the link IDs. A canceled parent must have two canceled children, and each filled parent must have one filled and one canceled exit with the same terminal time. The commission check rounds notional and fee to eight decimals, as the engine does for USDT.

```bash
python3 - <<'PY'
from collections import Counter, defaultdict
from decimal import Decimal as D
from hashlib import sha256
from pathlib import Path
import json, re

def stable(directory):
    raw = (Path(directory) / "slx202-okx-postonly-oco/result.json").read_bytes()
    clean, n = re.subn(rb'^  "(runStarted|runFinished|elapsedSeconds)": [^\r\n]+\r?\n',
                       b"", raw, flags=re.MULTILINE)
    assert n == 3
    return clean

def audit(raw):
    r = json.loads(raw, parse_float=D)
    assert r["iterations"] == 4386 and not r["faultedStrategies"]
    assert r["trades"]["openPositions"] == r["participation"]["boundedFills"] == 0
    groups = defaultdict(list)
    orders = {o["clientOrderId"]: o for o in r["orders"]}
    for o in orders.values():
        assert o["status"] in ("filled", "canceled")
        groups[o["createdTime"]].append(o)
    for t, group in groups.items():
        bid, tp, sl = sorted(group, key=lambda o: (o["side"], o["type"]))
        assert bid["side"] == "buy" and tp["side"] == sl["side"] == "sell"
        assert bid["type"] == tp["type"] == "limit" and sl["type"] == "stopMarket"
        assert tp["tsLast"] == sl["tsLast"] >= bid["tsLast"] > t
        assert bid["tsLast"] - t <= 4 * 14_400_000_000_000
        if bid["status"] == "canceled":
            assert tp["status"] == sl["status"] == "canceled" and tp["tsLast"] == bid["tsLast"]
        else:
            assert tp["status"] != sl["status"]
    fees, counts = Counter(), Counter()
    unit = D("0.00000001")
    filled = {k for k, o in orders.items() if o["status"] == "filled"}
    for f in r["fills"]:
        filled.remove(f["clientOrderId"])
        o = orders[f["clientOrderId"]]
        maker = o["type"] == "limit"
        assert f["liquiditySide"] == ("maker" if maker else "taker")
        assert f["lastQty"] == o["quantity"] and f["eventTime"] == o["tsLast"]
        notional = (D(f["lastQty"]) * D(f["lastPx"])).quantize(unit)
        fee = (notional * D("0.0008" if maker else "0.001")).quantize(unit)
        assert f["commission"] == f"{fee:.8f} USDT"
        leg = "bid" if o["side"] == "buy" else ("target" if maker else "stop")
        fees[leg] += fee
        counts[leg] += 1
    usdt = next(c for c in r["currencies"] if c["currency"] == "USDT")
    assert not filled and sum(fees.values()) == usdt["totalCommissions"]
    print(sha256(raw).hexdigest(), usdt["totalPnl"], counts, fees)

btc = stable("reports")
assert btc == stable("reports-again")
audit(btc)
audit(stable("reports-eth"))
PY
```

| SHA-256 | Digest |
| --- | --- |
| Submitted BTC report, original bytes | `2484ec5d4543fd8620956055a165914c90935678ca07d7cc40f1b5e36f794835` |
| BTC without the three timing lines | `ff84021f58fefbe673cc2be4f2eb0e72495d306b8e77077b8108d9e584c84fdf` |
| ETH without the three timing lines | `9c7efc4d7ff389aa0c8e2b757b2f8c83aead968405a7cd4b7d4fd0956d0c7a91` |

The hashes above use the engine's Windows CRLF output. Other line endings change the digests. Two separate CLI runs for each pair, plus a fresh import from the public API, matched byte for byte after only the timing exclusions.

### Repository checks

```bash
dotnet test tests/Bytex.Cli.Tests/Bytex.Cli.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -nr:false --filter "FullyQualifiedName~ShippedArtifactsTests"
```

At this revision `ShippedExampleTests` requires [PR #5](https://github.com/BYTEX-TRADE/bytex/pull/5) to keep community `result.json` files from being parsed as strategy documents.
