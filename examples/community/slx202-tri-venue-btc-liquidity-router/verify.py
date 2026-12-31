"""Audit the published run and, optionally, compare fresh CLI result files byte for byte."""
import csv
import hashlib
import json
import re
import sys
from decimal import Decimal as D
from pathlib import Path

if not __debug__:
    raise RuntimeError("Run without -O so checks are enabled.")

HERE = Path(__file__).resolve().parent
DATA = Path(sys.argv[1])
SAVED = HERE / "result.json"
CLOCKS = re.compile(rb'(?m)^  "(?:runStarted|runFinished|elapsedSeconds)": [^\r\n]+\r?\n')


def replay_bytes(path):
    # Keep every other byte, including ordering, whitespace and decimal scale.
    stripped, count = CLOCKS.subn(b"", path.read_bytes())
    assert count == 3
    return stripped


reference = replay_bytes(SAVED)
print("Replay SHA-256", hashlib.sha256(reference).hexdigest())
previous = None
for path in map(Path, sys.argv[2:]):
    actual = replay_bytes(path)
    if previous is not None:
        assert actual == previous, f"Local replay bytes changed in {path}"
    previous = actual
    if actual != reference:
        # System.Text.Json indents with the host newline. Keep the local repeat check strict.
        assert actual.replace(b"\r\n", b"\n") == reference.replace(b"\r\n", b"\n"), path
        print(path, "host newline differs from published report")
    else:
        print(path, "all replay bytes match", "raw file identical:", path.read_bytes() == SAVED.read_bytes())

r = json.loads(SAVED.read_bytes(), parse_float=D)
assert not r["faultedStrategies"] and not r.get("faultedModules") and not r["liquidations"]
assert r["trades"]["openPositions"] == 0 and len(r["fills"]) >= 25
assert all(p["side"] == "flat" and D(p["quantity"]) == 0 for p in r["positions"])
usdt = next(c for c in r["currencies"] if c["currency"] == "USDT")
pnl = usdt["endingBalance"] - usdt["startingBalance"]
print("Fills", len(r["fills"]), "closed", r["trades"]["closedPositions"], "net USDT", pnl)


def rows(name):
    with (DATA / name).open(newline="", encoding="ascii") as f:
        yield from csv.DictReader(f)

from collections import Counter, defaultdict
from statistics import median, stdev

VENUES = ("BINANCE", "OKX", "BYBIT")
FILES = ("binance-spot-BTCUSDT", "okx-spot-BTC-USDT", "bybit-spot-BTCUSDT")
MAKER = dict(zip(VENUES, map(D, ("0.001", "0.0008", "0.001"))))
TICK = dict(zip(VENUES, map(D, ("0.01", "0.1", "0.01"))))
STEP = 14_400_000_000_000
prices = {v: {int(x["timestamp"]) * 10**6: D(x["close"]) for x in rows(f"{f}-4h-2024-2025.csv")}
          for v, f in zip(VENUES, FILES)}
grid = list(prices["BINANCE"])
assert len(grid) == 4386 and r["iterations"] == 3 * len(grid) and all(list(p) == grid for p in prices.values())
mid = {t: median(p[t] for p in prices.values()) for t in grid}
print("Median dispersion (bp)", median(10000 * (max(p[t] for p in prices.values()) -
      min(p[t] for p in prices.values())) / mid[t] for t in grid))


def venue(row):
    return row["marketKey"].split("/")[1]


def commission(f):
    return D(f["commission"].split()[0])


def cashflow(f):
    sign = 1 if f["side"] == "sell" else -1
    return sign * D(f["lastQty"]) * D(f["lastPx"]) - commission(f)


def spread(t, buy, sell):
    return 10000 * (prices[sell][t] * (1 - MAKER[sell]) - prices[buy][t] * (1 + MAKER[buy])) / mid[t]


fills = {f["clientOrderId"]: f for f in r["fills"]}
assert len(fills) == len(r["fills"])
batches = defaultdict(list)
for o in r["orders"]:
    batches[o["createdTime"]].append(o)
    assert o["status"] in ("canceled", "filled")
    assert (o["status"] == "filled") == (o["clientOrderId"] in fills)
    if o["type"] == "limit":
        assert o["tsLast"] == o["createdTime"] + STEP
        sign = 1 if o["side"] == "buy" else -1
        assert sign * (prices[venue(o)][o["createdTime"]] - D(o["price"])) > 0

outcomes = Counter()
cycles = defaultdict(list)
entry = None
for t, orders in sorted(batches.items()):
    executed = [fills[o["clientOrderId"]] for o in orders if o["status"] == "filled"]
    if len(orders) == 3:
        assert entry is None and all(o["type"] == "market" for o in orders)
        continue
    if len(orders) == 2:
        assert entry is None
        buy, sell = sorted(orders, key=lambda o: o["side"])
        i, j = venue(buy), venue(sell)
        assert i != j and buy["side"] == "buy" and sell["side"] == "sell"
        assert prices[i][t] <= mid[t] <= prices[j][t] and prices[i][t] < prices[j][t]
        history = [t - lag * STEP for lag in range(1, 43)]
        samples = [spread(u, i, j) for u in history]
        z = (spread(t, i, j) - sum(samples) / len(samples)) / max(D("0.75"), stdev(samples))
        assert z >= D("2.5") and abs(mid[t] / median(mid[u] for u in history) - 1) <= D("0.08")
        net = D(sell["price"]) * (1 - MAKER[j]) - D(buy["price"]) * (1 + MAKER[i])
        assert 10000 * net / mid[t] >= 6
        outcomes[len(executed)] += 1
        if len(executed) == 2:
            cycles["two makers"].append(sum(map(cashflow, executed)))
        elif len(executed) == 1:
            entry = executed[0]
    else:
        assert len(orders) == 1 and entry is not None
        if executed:
            repair = executed[0]
            assert entry["side"] != repair["side"] and D(entry["lastQty"]) == D(repair["lastQty"])
            assert repair["eventTime"] == entry["eventTime"] + STEP
            cycles["repair " + repair["liquiditySide"]].append(cashflow(entry) + cashflow(repair))
            entry = None

assert entry is None
print("Pairs by filled legs", outcomes)
for k, amounts in cycles.items():
    print(k, len(amounts), "net", sum(amounts), "worst", min(amounts))
active = sum(sum(group) for group in cycles.values())
print("Active cycles USDT", active)

wallets = D(0)
for v in VENUES:
    trades = [f for f in fills.values() if venue(f) == v]
    qty = peak = D(0)
    fees = Counter()
    for f in trades:
        q, px, role = D(f["lastQty"]), D(f["lastPx"]), f["liquiditySide"]
        fee = MAKER[v] if role == "maker" else D("0.001")
        assert commission(f) == (q * px * fee).quantize(D("1e-8"))
        fees[role] += commission(f)
        change = q if f["side"] == "buy" else -q
        if role == "taker":
            assert px == prices[v][f["eventTime"]] + (TICK[v] if change > 0 else -TICK[v])
        qty += change
        peak = max(peak, qty)
        assert D("0.015") <= qty <= D("0.075") or (qty == 0 and f is trades[-1])
    assert qty == 0
    accounts = [a for a in r["accounts"] if a["accountId"] == v + "-001" and a["currency"] == "USDT"]
    low = min(a["free"] for a in accounts)
    end = accounts[-1]["total"]
    assert low >= 18000 and end == 30000 + sum(map(cashflow, trades))
    wallets += end
    print(v, len(trades), "share %", round(100 * len(trades) / len(fills), 4),
          "maker fills", sum(f["liquiditySide"] == "maker" for f in trades), "fees", fees,
          "max BTC", peak, "min free", low, "end USDT", end)
assert wallets == usdt["endingBalance"] and sum(map(commission, fills.values())) == usdt["totalCommissions"]
