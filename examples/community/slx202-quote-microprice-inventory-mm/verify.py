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
from decimal import ROUND_FLOOR, ROUND_CEILING
from statistics import median

assert hashlib.sha256((DATA / "quotes.csv").read_bytes()).hexdigest() == "ada53c9c44494d8c7af9d617bb2dbec0c7b3c23beee5d542b828f52484ca7ce1"
tape = list(rows("quotes.csv"))
assert len(tape) == r["iterations"] == len(r["equityCurves"]["USDT"]) == 3600
tick = D("0.01")
clip = D("0.2")
cap = D("0.6")
bids, asks = ([D(x[key]) for x in tape] for key in ("bid", "ask"))
mids = [(a + b) / 2 for a, b in zip(asks, bids)]
print("Spread ticks (min, median, max)", *[fn([(a-b)/tick for a, b in zip(asks, bids)])
                                           for fn in (min, median, max)])
second = 10**9
created, ended, fills = defaultdict(list), defaultdict(list), defaultdict(list)
orders = {o["clientOrderId"]: o for o in r["orders"]}
for o in orders.values():
    assert o["status"] in ("canceled", "filled")
    if o["type"] == "limit":
        assert 0 < o["tsLast"] - o["createdTime"] <= 12 * second
        created[o["createdTime"]].append(o)
        ended[o["tsLast"]].append(o)
for f in r["fills"]:
    fills[f["eventTime"]].append(f)

live = {}
q = net = fees = gross = peak = variance = D(0)
quiet_until = 0
shocks = pulls = two_sided = maker_count = 0
markouts = defaultdict(list)
for i, row in enumerate(tape):
    t = int(row["timestamp"]) * 10**6
    assert t == 1735689600000000000 + second * i
    bid, ask, mid = bids[i], asks[i], mids[i]
    b, a = D(row["bid_size"]), D(row["ask_size"])
    assert min(b, a) >= cap and ask > bid > 0

    # Venue matching precedes the strategy callback on this quote.
    for f in fills[t]:
        order = orders[f["clientOrderId"]]
        side = 1 if f["side"] == "buy" else -1
        px, qty, fee = D(f["lastPx"]), D(f["lastQty"]), D(f["commission"].split()[0])
        maker = f["liquiditySide"] == "maker"
        if maker:
            maker_count += 1
            assert order == live[f["side"]] and px == D(order["price"]) and qty == clip
            assert (ask <= px if side > 0 else bid >= px)
            for lag in (0, 5):
                if i + lag < len(tape):
                    markouts[lag].append(side * (mids[i + lag] - px))
        else:
            assert order["type"] == "market" and i == 3585 and side * qty == -q
            assert px == (ask + tick if side > 0 else bid - tick)
        assert fee == (qty * px * (D("0.0001") if maker else D("0.0004"))).quantize(D("1e-8"))
        gross += qty * px
        fees += fee
        net -= side * qty * px + fee
        q += side * qty
        peak = max(peak, abs(q))
        assert abs(q) <= cap

    mark = net + q * (bid if q > 0 else ask)
    point = r["equityCurves"]["USDT"][i]
    assert point["timestamp"] == t and abs(point["equity"] - 10000 - mark) <= D("0.00000001")
    diff = mid - mids[max(0, i - 1)]
    shock = (ask - bid > D("0.35") or abs(diff) > 4 * max(D("0.06"), variance.sqrt())
             or abs(b-a) > D("0.80") * (a+b))
    if shock:
        shocks += 1
        pulls += sum(o["status"] == "canceled" for o in ended[t])
        quiet_until = i + 5
    variance = D("0.96") * variance + D("0.04") * diff**2
    micro = (ask * b + bid * a) / (a+b)
    center = mid + D("1.5") * (micro-mid) - 10 * variance * q
    width = (ask-bid)/2 + mid * D("0.0001") + D("0.6") * variance.sqrt()
    desired = {"buy": min(bid, (center-width).quantize(tick, rounding=ROUND_FLOOR)),
               "sell": max(ask, (center+width).quantize(tick, rounding=ROUND_CEILING))}
    for o in ended[t]:
        assert live.pop(o["side"]) == o
    for o in created[t]:
        assert o["side"] not in live and D(o["price"]) == desired[o["side"]]
        live[o["side"]] = o
    if i < 60 or i < quiet_until or i >= 3585:
        assert not live
    else:
        assert ("buy" in live) == (q + clip <= cap)
        assert ("sell" in live) == (q - clip >= -cap)
        two_sided += len(live) == 2
assert not live and q == 0 and net == pnl and fees == usdt["totalCommissions"]
print("Maker fills", maker_count, "peak position", peak, "gross turnover", gross, "pre-fee net", net + fees)
print("Shock frames", shocks, "canceled on shock", pulls, "two-sided quote frames", two_sided)
for lag, values in markouts.items():
    print(lag, "second signed mid markout, USDT per ETH", sum(values)/len(values), "n", len(values))
