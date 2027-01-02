"""Reads the run reports under ./reports and the candle tables under ./data. Run from the repository root."""
import csv, json, math, os
from datetime import datetime, timedelta

OUT = "data/same-month-last-years"


def curve(run):
    """The account at the end of each day, coins at their last price, as (day, value)."""
    last = {}
    for r in csv.DictReader(open(f"reports/same-month-last-years-{run}/equity_USDT.csv")):
        last[(datetime.fromisoformat(r["Timestamp"][:19]) - timedelta(seconds=1)).date().isoformat()] = float(r["Equity"])
    return sorted(last.items())


def result(run):
    r = json.load(open(f"reports/same-month-last-years-{run}/result.json"))
    c = [c for c in r["currencies"] if c["currency"] == "USDT"][0]
    return {"fills": sum(1 for _ in open(f"reports/same-month-last-years-{run}/fills.csv")) - 1, "fees": float(c["totalCommissions"]), "faulted": r["faultedStrategies"]}


def audit(run, coins):
    """Rebuilds the account from the fills and the candle tables alone. The largest gap to the engine's curve, as a share."""
    fills = {}
    for f in csv.DictReader(open(f"reports/same-month-last-years-{run}/fills.csv")):
        day = (datetime.fromisoformat(f["EventTime"][:19]) - timedelta(seconds=1)).date().isoformat()
        fills.setdefault(day, []).append((f["MarketKey"].split("/")[-1][:-4], 1 if f["Side"] == "Buy" else -1, float(f["LastQty"]), float(f["LastPx"]), float(f["Commission"].split()[0])))
    prices = {}
    for coin in coins:
        for day, close, _ in closes(coin):
            prices.setdefault(day, {})[coin] = close
    cash, held, last, worst = 100_000.0, dict.fromkeys(coins, 0.0), {}, 0.0
    engine = dict(curve(run))
    for day in sorted(prices):
        for coin, sign, size, price, fee in fills.get(day, []):
            cash -= sign * size * price + fee
            held[coin] += sign * size
        last.update(prices[day])
        if day in engine:
            value = cash + sum(held[c] * last[c] for c in coins if held[c])
            worst = max(worst, abs(value / engine[day] - 1))
    return worst


def closes(coin):
    return [((datetime(1970, 1, 1) + timedelta(milliseconds=int(r["timestamp"]) - 1)).date().isoformat(), float(r["close"]), float(r["open"]))
            for r in csv.DictReader(open(f"{OUT}/{coin}.csv"))]


def hold(coin, first, cost=0.0015):
    """Buy at the open of the first day after `first`, pay the cost once, and keep."""
    rows = [r for r in closes(coin) if r[0] > first]
    return [(first, 1.0)] + [(d, (1 - cost) * c / rows[0][2]) for d, c, _ in rows]


def part(points, first, last):
    """From the last value before `first` to the last value up to `last`."""
    before = [p for p in points if p[0] < first]
    return (before[-1:] or points[:1]) + [p for p in points if first <= p[0] <= last]


def stats(points):
    v = [p[1] for p in points]
    peak, worst = v[0], 0.0
    for x in v:
        peak = max(peak, x)
        worst = max(worst, 1 - x / peak)
    daily = [b / a - 1 for a, b in zip(v, v[1:])]
    mean = sum(daily) / len(daily)
    dev = math.sqrt(sum((x - mean) ** 2 for x in daily) / (len(daily) - 1))
    return {"return": (v[-1] / v[0] - 1) * 100, "maxdd": worst * 100, "sharpe": mean / dev * math.sqrt(365) if dev else 0.0, "vol": dev * math.sqrt(365) * 100}


def row(label, points, run=None):
    s = stats(points)
    extra = f"  fills {run['fills']:5}  fees {run['fees']:9,.0f}" if run else ""
    print(f"{label:34} return {s['return']:+9.1f} %  deepest fall {s['maxdd']:5.1f} %  Sharpe {s['sharpe']:+.2f}{extra}")
    return s


def verdict(marks):
    for name, ok, detail in marks:
        print(f"{'PASS' if ok else 'FAIL'}  {name}: {detail}")
    failed = sum(not ok for _, ok, _ in marks)
    print("ALL MARKS PASS" if not failed else f"THE ENTRY FAILS: {failed} of {len(marks)} marks not met")
