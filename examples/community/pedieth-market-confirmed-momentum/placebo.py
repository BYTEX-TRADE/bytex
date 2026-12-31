#!/usr/bin/env python3
"""Placebo test for the market filter: replace BTC with block-shuffled copies of itself.

Each placebo keeps BTC's own daily candles (shape, volatility, its own trends inside each
block) but moves 30-day blocks to random places in time, so whatever BTC says no longer
lines up with what ETH is doing. If the filter only helped by trading less often, the
placebos would help as much as the real BTC does.

Standard library only. Writes <out>/placebo-NN/btcusdt-1d.csv for NN = 01..N (seeded), which
are imported into their own catalogs by the commands in the README, and <out>/placebo.json:
the strategy's backtest.json pointed at each placebo catalog, for the full run, the tuning
period and the holdout.
"""
import argparse, copy, csv, json, os, random
from decimal import Decimal as D

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", default="mcm-data"); ap.add_argument("--out", default="mcm-placebo")
    ap.add_argument("--count", type=int, default=20); ap.add_argument("--block", type=int, default=30)
    ap.add_argument("--seed", type=int, default=20261231)
    a = ap.parse_args()
    rows = list(csv.DictReader(open(os.path.join(a.data, "btcusdt-1d.csv"))))
    # each day as ratios to the previous close, so blocks can be chained anywhere
    days = []
    for prev, cur in zip(rows, rows[1:]):
        pc = D(prev["close"])
        days.append({k: D(cur[k]) / pc for k in ("open", "high", "low", "close")} | {"volume": cur["volume"]})
    blocks = [days[i:i + a.block] for i in range(0, len(days), a.block)]
    rng = random.Random(a.seed)
    for n in range(1, a.count + 1):
        order = blocks[:]; rng.shuffle(order)
        close = D(rows[0]["close"]); out = [[rows[0]["timestamp"], rows[0]["open"], rows[0]["high"], rows[0]["low"], rows[0]["close"], rows[0]["volume"]]]
        stamps = [r["timestamp"] for r in rows[1:]]
        i = 0
        for block in order:
            for d in block:
                q = lambda x: str((close * d[x]).quantize(D("0.01")))
                o, h, l, c = q("open"), q("high"), q("low"), q("close")
                out.append([stamps[i], o, h, l, c, d["volume"]]); close = D(c); i += 1
        path = os.path.join(a.out, f"placebo-{n:02d}"); os.makedirs(path, exist_ok=True)
        with open(os.path.join(path, "btcusdt-1d.csv"), "w", newline="") as f:
            w = csv.writer(f, lineterminator="\n"); w.writerow(["timestamp", "open", "high", "low", "close", "volume"]); w.writerows(out)
    here = os.path.dirname(os.path.abspath(__file__))
    base = json.load(open(os.path.join(here, "backtest.json")))
    periods = {"full": (None, None), "tuning": (None, "2024-01-01T00:00:00Z"), "holdout": ("2024-01-01T00:00:00Z", None)}
    runs = []
    for n in range(1, a.count + 1):
        for name, (start, end) in periods.items():
            run = copy.deepcopy(base)
            run["engine"]["runId"] = f"mcm-placebo-{n:02d}-{name}"
            for d in run["data"]:
                d["catalogPath"] = f"./{a.out}/placebo-{n:02d}/catalog"
            if start: run["start"] = start
            if end: run["end"] = end
            runs.append(run)
    with open(os.path.join(a.out, "placebo.json"), "w") as f:
        json.dump(runs, f, indent=2)
    print(f"wrote {a.count} placebo BTC series, {len(rows)} days each, {a.block}-day blocks, seed {a.seed}")

if __name__ == "__main__":
    main()
