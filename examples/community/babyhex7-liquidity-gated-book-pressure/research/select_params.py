#!/usr/bin/env python3
"""Applies the selection rule of PROTOCOL.md to an in-sample grid, mechanically.

    python3 examples/community/babyhex7-liquidity-gated-book-pressure/research/select_params.py \
        examples/community/babyhex7-liquidity-gated-book-pressure/research/insample-perp-grid.json ./reports-lgbp/perp-insample

Candidates are the sets that change nothing but the four grid axes. Each needs at least MIN_TRADES closed trades;
its score is the mean net PnL of itself and its grid neighbours (one step along one axis). Highest score wins, a tie
goes to the point nearest the default.
"""
import json
import pathlib
import sys

AXES = ("breakoutMinutes", "pressureThreshold", "targetR")
GRID = (("15", "30", "60"), ("0.1", "0.2", "0.3"), ("1.5", "2.0", "3.0"))  # as declared in PROTOCOL.md
FIXED = {"depthQualityRatio"}
DEFAULT = ("30", "0.2", "2.0")
MIN_TRADES = 30

batch = json.loads(pathlib.Path(sys.argv[1]).read_text())
reports = pathlib.Path(sys.argv[2])
run_id = batch["run"]["engine"]["runId"]

points = {}
for i, s in enumerate(batch["parameterSets"]):
    v = s["values"]
    if set(v) != set(AXES) | FIXED or v["depthQualityRatio"] != "0.5" or any(v[a] not in g for a, g in zip(AXES, GRID)):
        continue
    r = json.loads((reports / f"{run_id}-{i:03d}" / "result.json").read_text())
    usdt = next(c for c in r["currencies"] if c["currency"] == "USDT")
    points[tuple(v[a] for a in AXES)] = (i, usdt["totalPnl"], r["trades"]["closedPositions"])

levels = [list(g) for g in GRID]


def neighbours(p):
    for k in range(len(AXES)):
        j = levels[k].index(p[k])
        for step in (-1, 1):
            if 0 <= j + step < len(levels[k]):
                q = list(p)
                q[k] = levels[k][j + step]
                if tuple(q) in points:
                    yield tuple(q)


def distance(p):
    return sum(abs(levels[k].index(p[k]) - levels[k].index(DEFAULT[k])) for k in range(len(AXES)))


rows = []
for p, (i, net, trades) in points.items():
    group = [p, *neighbours(p)]
    score = sum(points[q][1] for q in group) / len(group)
    rows.append((p, i, net, trades, score, len(group) - 1))

print("| # | breakout | pressure | target R | trades | net USDT | neighbours | plateau score USDT | eligible |")
print("|---:|---:|---:|---:|---:|---:|---:|---:|---|")
for p, i, net, trades, score, n in sorted(rows, key=lambda r: -r[4]):
    print(f"| {i} | {p[0]} | {p[1]} | {p[2]} | {trades} | {net:,.2f} | {n} | {score:,.2f} | {'yes' if trades >= MIN_TRADES else 'no'} |")

eligible = [r for r in rows if r[3] >= MIN_TRADES]
best = max(eligible, key=lambda r: (r[4], -distance(r[0])))
print()
print(f"Chosen: set {best[1]} breakoutMinutes={best[0][0]} pressureThreshold={best[0][1]} targetR={best[0][2]} "
      f"(plateau score {best[4]:,.2f} USDT, own net {best[2]:,.2f} USDT, {best[3]} trades)")
