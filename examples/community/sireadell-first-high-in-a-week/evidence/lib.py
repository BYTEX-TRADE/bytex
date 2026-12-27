"""Reads the run reports under ./reports and the Binance files under ./data. Run from the repository root."""
import csv, glob, io, json, sys, zipfile
from datetime import datetime

EXTRA_SLIP = 0.0005  # per fill, on top of the engine's own fill price and 0.1% fee


def when(s):
    return datetime.fromisoformat(s[:19])


def number(s):
    return float(s.split()[0]) if s else 0.0


def run_result(run):
    r = json.load(open(f"reports/{run}/result.json"))
    c = [c for c in r["currencies"] if c["currency"] == "USDT"][0]
    return {"return": float(c["returnPercent"]), "maxdd": float(c["maxDrawdownPercent"]), "fees": float(c["totalCommissions"]),
            "faulted": r["faultedStrategies"]}


def trades(run):
    stops = {}
    for o in csv.DictReader(open(f"reports/{run}/orders.csv")):
        if o["Side"] == "Sell" and o["Type"] == "StopMarket":
            stops.setdefault(o["CreatedTime"], float(o["TriggerPrice"]))
    out = []
    for p in csv.DictReader(open(f"reports/{run}/positions.csv")):
        if not p["TsClosed"]:
            continue
        entry, qty = float(p["AvgPxOpen"]), float(p["PeakQuantity"])
        notional = entry * qty
        net = number(p["RealizedPnl"]) / notional - 2 * EXTRA_SLIP
        stop = stops.get(p["TsOpened"])
        risk = (entry - stop) / entry if stop else None
        out.append({"open": when(p["TsOpened"]), "close": when(p["TsClosed"]), "net": net, "entry": entry,
                    "r": net / risk if risk and risk > 0 else None, "exit": p["ExitReason"]})
    return out


def mean(xs):
    xs = [x for x in xs if x is not None]
    return sum(xs) / len(xs) if xs else float("nan")


def candles(folder, symbol):
    rows = []
    for path in sorted(glob.glob(f"{folder}/**/{symbol}-1h-*.zip", recursive=True)):
        if not ("2020" <= path[-11:-7] <= "2025"):
            continue
        with zipfile.ZipFile(path) as z:
            for r in csv.reader(io.TextIOWrapper(z.open(z.namelist()[0]))):
                if r[0].isdigit():
                    t = int(r[0])
                    t = t / 1e6 if t > 1e14 else t / 1e3
                    rows.append((datetime.utcfromtimestamp(t), float(r[1]), float(r[2]), float(r[3]), float(r[4])))
    return rows


def buy_and_hold(rows):
    """Buy at the first open, sell at the last close, same fee and extra slippage."""
    cost = 0.001 + EXTRA_SLIP
    units = (1 - cost) / rows[0][1]
    peak, dd = 1.0, 0.0
    for r in rows:
        value = units * r[4]
        peak = max(peak, value)
        dd = max(dd, 1 - value / peak)
    return {"return": (units * rows[-1][4] * (1 - cost) - 1) * 100, "maxdd": dd * 100}


def summary(run):
    t = trades(run)
    s = run_result(run)
    s.update({"trades": len(t), "net_pct": mean([x["net"] for x in t]) * 100, "r": mean([x["r"] for x in t])})
    return s


def line(label, s):
    print(f"{label:28} trades {s.get('trades', 0):4}  avg net {s.get('net_pct', float('nan')):+.3f}%  avg R {s.get('r', float('nan')):+.3f}"
          f"  return {s['return']:+.2f}%  maxdd {s['maxdd']:.2f}%")


def verdict(marks):
    for name, ok, detail in marks:
        print(f"{'PASS' if ok else 'FAIL'}  {name}: {detail}")
    failed = sum(not ok for _, ok, _ in marks)
    print("ALL MARKS PASS" if not failed else f"THE ENTRY FAILS: {failed} of {len(marks)} marks not met")
