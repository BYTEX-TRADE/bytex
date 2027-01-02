"""Prints the table and the pass marks from the run reports. Run from the repository root."""
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lib import *

FIRST, HALF, LAST = "2021-01-01", "2023-12-31", "2026-11-30"
RUNS = {
    "rule": "rule: the most similar",
    "unlike": "control: the least similar",
    "any": "control: the whole past",
    "everything": "control: all four",
    "double-cost": "rule at double cost",
}

curves = {n: part(curve(n), FIRST, LAST) for n in RUNS}
s = {n: row(label, curves[n], result(n)) for n, label in RUNS.items()}
row("BTC bought and held", part(hold("BTC", FIRST), FIRST, LAST))
half = {}
for n in RUNS:
    half[n] = [stats(part(curves[n], a, b)) for a, b in ((FIRST, HALF), (HALF + "x", LAST))]
    print(f"{RUNS[n]:34} first half {half[n][0]['return']:+8.1f} %   second half {half[n][1]['return']:+8.1f} %")
coins = [line.split()[1][:-4] for line in open("examples/community/sireadell-seen-before/evidence/data-sha256.txt")]
print(f"accounts rebuilt from the fills alone: largest gap {max(audit(n, coins) for n in RUNS) * 100:.4f} %")
print("faulted:", sum((result(n)["faulted"] for n in RUNS), []))
print()


def versus(what, a, b, more=True):
    """Marks compare one figure of two runs."""
    x, y = s[a][what], s[b][what]
    unit = "" if what == "sharpe" else " %"
    form = {"sharpe": "+.2f", "return": "+.1f", "maxdd": ".1f", "vol": ".1f"}[what]
    return (x > y) == more and x != y, f"{x:{form}}{unit} vs {y:{form}}{unit}"


def both_halves(a, b):
    pairs = [(half[a][i]["return"], half[b][i]["return"]) for i in (0, 1)]
    return all(x > y for x, y in pairs), "; ".join(f"{x:+.1f} % vs {y:+.1f} %" for x, y in pairs)


def ahead(run):
    return s[run]["return"] > 0, f"{s[run]['return']:+.1f} %"


def all_ahead(*runs):
    return all(s[r]["return"] > 0 for r in runs), ", ".join(f"{s[r]['return']:+.1f} %" for r in runs)


verdict([(name, *mark) for name, mark in [
    ("1 ends ahead after costs", ahead("rule")),
    ("2 earns more than the least similar", versus("return", "rule", "unlike")),
    ("3 earns more than the least similar in both halves", both_halves("rule", "unlike")),
    ("4 earns more than the whole past", versus("return", "rule", "any")),
    ("5 better Sharpe than all four coins", versus("sharpe", "rule", "everything")),
    ("6 smaller deepest fall than all four coins", versus("maxdd", "rule", "everything", more=False)),
    ("7 still ahead at double cost", ahead("double-cost")),
]])
