"""Independent accounting and timing checks. Run with python3, without -O."""
import csv
import json
import statistics
import sys
from decimal import Decimal as D
from pathlib import Path

if not __debug__:
    raise RuntimeError("Enable assertions")

spot = sys.argv[2:] == ["--spot"]
studies = json.loads(Path("spot.json" if spot else "study.json").read_text(), parse_float=D)
assert len(studies) == (1 if spot else 15)
for s in studies:
    times = [d["Second"] for d in s["candidates"]]
    assert len(times) == len(set(times))
    assert len(s["runs"]) == 18
    baseline, guard, *controls = s["runs"]
    assert baseline["seed"] == -1 and guard["seed"] == 0
    assert guard["vetoes"] == [d["Second"] for d in s["candidates"] if d["Health"] != "confirmed"]
    assert len({r["seed"] for r in controls}) == 16
    for r in s["runs"]:
        assert r["blocked"] == r["actions"].count("block")
        assert all(a in ("block", "wait", "enter", "exit") for a in r["actions"])
        if r["seed"] > 0:
            assert (r["blocked"], r["TotalOrders"]) == (guard["blocked"], guard["TotalOrders"])
            assert len(set(r["vetoes"])) == s["budget"] and set(r["vetoes"]) <= set(times)
        assert len(r["fills"]) == r["TotalOrders"]
        assert [t+1 for t, a in zip(times, r["actions"], strict=True) if a == "enter"] == [
            f["second"] for f in r["fills"] if f["amount"] > 0]
        assert all((t in r["vetoes"]) == (a == "block") for t, a in zip(times, r["actions"]) if a in ("enter", "block"))
        cash, position, fees = D(10000), D(0), D(0)
        for f in r["fills"]:
            assert abs(f["amount"]) == D("0.01")
            fee = abs(f["amount"]) * f["price"] / 1000
            assert fee == f["fee"]
            fees += fee
            cash -= fee + f["amount"] * f["price"]
            position += f["amount"]
            assert position in (0, D("0.01"))
        assert position == 0 and cash == r["EndingBalance"] and fees == r["TotalCommissions"]
        assert (cash-10000)/100 == r["ReturnPercent"]

assert s["scenario"] == ("spot" if spot else "history")
if len(sys.argv) > 1:
    def bars(venue):
        with (Path(sys.argv[1]) / (venue + ".bars")).open() as source:
            for end, o, h, l, c, v in csv.reader(source):
                yield int(end), D(o), D(c), D(h), D(l)
    observed = []
    for primary, ref in zip(bars("Binance"), bars("Bybit"), strict=True):
        t, o, c, _, _ = primary
        u, a, b, _, _ = ref
        assert t == u
        if c >= o * D("1.005"):
            state = ("divergent" if abs(c-b) > b * D(".002") else
                     "confirmed" if b >= a * D("1.005") else "no-impulse")
            observed.append((t, c, b, state))
    assert observed == [(d["Second"], d["Close"], d["Reference"], d["Health"]) for d in s["candidates"]]

    # Reconstruct trades using only successive completed primary bars and the selected veto set.
    primary = list(bars("Binance"))
    assert len(primary) == 10080
    for r in s["runs"]:
        entry = None
        expected = []
        for t, o, c, high, low in primary:
            if entry is not None:
                opened, cost = entry
                if c < o or c <= cost * D(".99") or t - opened >= 300:
                    expected.append((t+1, round((c+low)/2, 2), D("-.01")))
                    entry = None
            elif c >= o * D("1.005") and t not in r["vetoes"]:
                expected.append((t+1, round((c+high)/2, 2), D(".01")))
                entry = t, expected[-1][1]
        assert entry is None
        assert expected == [(f["second"], f["price"], f["amount"]) for f in r["fills"]]

print(len(studies)*18, "ledgers reconciled. Historical control median net USDT",
      statistics.median(r["EndingBalance"] for r in controls)-10000)
