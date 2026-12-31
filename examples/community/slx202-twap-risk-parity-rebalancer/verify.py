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

from collections import defaultdict
from datetime import datetime, timezone
from statistics import stdev

SYMBOLS = ["BTCUSDT", "ETHUSDT", "SOLUSDT", "LINKUSDT"]
STEPS = [D("0.00001"), D("0.0001"), D("0.001"), D("0.01")]
TICKS = [D("0.01"), D("0.01"), D("0.01"), D("0.001")]
PRICES = [{int(b["timestamp"]) * 10**6: D(b["close"])
           for b in rows(f"binance-spot-{symbol}-4h-2024-2025.csv")} for symbol in SYMBOLS]
grid = list(PRICES[0])
assert len(grid) == 4386 and all(list(p) == grid for p in PRICES)
marks = [[p[t] for p in PRICES] for t in grid]
returns = [[new / old - 1 for new, old in zip(b, a)] for a, b in zip(marks, marks[1:])]
n = range(4)
Q = D("0.25")


def budgets(window):
    # Independent decimal calculation of the four target risk contributions.
    mean = [sum(row[j] for row in window) / len(window) for j in n]
    c = [[sum((r[i] - mean[i]) * (r[j] - mean[j]) for r in window) / (len(window) - 1)
          for j in n] for i in n]
    c = [[max(D("1e-8"), c[i][j]) if i == j else D("0.8") * c[i][j] for j in n] for i in n]
    x = [D(1)] * 4
    for _ in range(35):
        for i in reversed(n):
            b = sum(c[i][j] * x[j] for j in n if j != i)
            x[i] = ((b * b + c[i][i]).sqrt() - b) / (2 * c[i][i])
    shares = [x[i] * sum(c[i][j] * x[j] for j in n) for i in n]
    assert max(abs(v - Q) for v in shares) < D("1e-10")
    scale = min(D("0.20") / D(2190).sqrt(), D("0.65") / sum(x))
    return [v * scale for v in x]


orders = {o["clientOrderId"]: o for o in r["orders"]}
parents = {k: o for k, o in orders.items() if "-E" not in k}
children = {f["clientOrderId"]: f for f in r["fills"]}
assert len(children) == len(r["fills"]) == 4 * len(parents)
assert len(orders) == len(parents) + len(children)
instructions = defaultdict(dict)
turnover = arrival = shortfall = ticks = fees = D(0)
for key, parent in parents.items():
    start = parent["createdTime"]
    i = SYMBOLS.index(parent["marketKey"].split("/")[-1])
    side = 1 if parent["side"] == "buy" else -1
    qty = D(parent["quantity"])
    instructions[start][i] = side * qty
    actual = []
    for slice_no in n:
        child = f"{key}-E{slice_no + 1}"
        f = children[child]
        assert orders[child]["status"] == "filled" and f["side"] == parent["side"]
        assert f["eventTime"] == start + slice_no * 14401 * 10**9
        assert f["marketKey"] == parent["marketKey"] and f["liquiditySide"] == "taker"
        px, q = D(f["lastPx"]), D(f["lastQty"])
        assert px == PRICES[i][start + slice_no * 14400 * 10**9] + side * TICKS[i]
        actual.append(q)
        turnover += q * px
        arrival += q * PRICES[i][start]
        shortfall += side * q * (px - PRICES[i][start])
        ticks += q * TICKS[i]
        fees += D(f["commission"].split()[0])
    assert sum(actual) == qty and max(actual) - min(actual) <= STEPS[i]

cash, units = D(100000), [D(0)] * 4
queue = iter(r["fills"])
trade = next(queue)
decisions, targets = 0, []
for k, t in enumerate(grid):
    # A Monday's own fills must not finance that Monday's targets.
    while trade and trade["eventTime"] < t:
        j = SYMBOLS.index(trade["marketKey"].split("/")[-1])
        dq = D(trade["lastQty"]) * (1 if trade["side"] == "buy" else -1)
        units[j] += dq
        cash -= dq * D(trade["lastPx"]) + D(trade["commission"].split()[0])
        assert units[j] >= 0 and cash >= 0
        trade = next(queue, None)
    dt = datetime.fromtimestamp(t // 10**9, timezone.utc)
    if t == 1767139200000000000:
        assert instructions.pop(t) == {i: -units[i] for i in n}
    elif dt.weekday() == 0 and dt.hour == 0 and k >= 180 and t <= 1767052800000000000:
        decisions += 1
        weights = budgets(returns[k-180:k])
        targets.append(sum(weights))
        nav = cash + sum(units[i] * marks[k][i] for i in n)
        value = [weights[i] * nav - units[i] * marks[k][i] for i in n]
        gaps = {i: value[i] for i in n if abs(value[i]) >= max(80, D("0.0075") * nav)}
        assert sum(max(g, 0) for g in gaps.values()) <= D("0.95") * cash
        expected = {i: (v / marks[k][i] // STEPS[i]) * STEPS[i] for i, v in gaps.items()}
        assert instructions.pop(t, {}) == expected, (dt, expected)
assert not instructions and not trade and not any(units)
assert cash == usdt["endingBalance"] and fees == usdt["totalCommissions"]
daily = [D(100000)] + [D(p["equity"]) for p in r["equityCurves"]["USDT"] if p["timestamp"] % (86400 * 10**9) == 0]
print("Daily realized volatility (%)", 100 * D(365).sqrt() * stdev([b/a-1 for a,b in zip(daily, daily[1:])]))
print("Weekly reviews", decisions, "target gross range", min(targets), max(targets))
print("Parents", len(parents), "filled children", len(children), "traded USDT", turnover)
print("Arrival notional", arrival, "shortfall", shortfall, "bp", 10000 * shortfall / arrival)
print("Adverse ticks", ticks, "delay", shortfall - ticks, "shortfall incl fees", shortfall + fees)
