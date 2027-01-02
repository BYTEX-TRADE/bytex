"""Prints the table and the pass marks from the run reports. Run from the repository root."""
import csv, json, math
from datetime import datetime, timedelta, timezone

OUT = "data/seoul-price"
FIRST, HALF, LAST = "2021-01-01", "2023-12-31", "2026-11-30"
COINS = ["XRP", "ETH", "BCH", "XLM", "ADA", "CVC", "TRX", "LINK", "ETC", "THETA", "DOT", "QTUM"]
RUNS = {"rule": "rule: against the Korean crowd", "follow": "control: with the Korean crowd", "price": "control: without Seoul",
        "no-funding": "rule without funding", "double-cost": "rule at double cost"}


def stamp(text):
    return datetime.fromisoformat(text[:19]).replace(tzinfo=timezone.utc)


def day(time):
    """A value stamped at midnight belongs to the day that just ended."""
    return (time - timedelta(seconds=1)).date().isoformat()


def rows(path):
    with open(path) as f:
        return list(csv.DictReader(f))


def curve(run):
    """The account at the end of each day, open positions at their last price."""
    last = {}
    for r in rows(f"reports/seoul-price-{run}/equity_USDT.csv"):
        last[day(stamp(r["Timestamp"]))] = float(r["Equity"])
    return sorted(last.items())


def closes(coin):
    return [(datetime.fromtimestamp(int(r["timestamp"]) / 1000, timezone.utc), float(r["close"]), float(r["open"])) for r in rows(f"{OUT}/perp-{coin}.csv")]


PRICES = {c: closes(c) for c in COINS}


def rebuilt(run, funding):
    """The account worked out from the fills, the candle tables and the funding tables, without the engine's accounts."""
    events = [(stamp(f["EventTime"]), 1, f["MarketKey"].split("/")[-1][:-9], (1 if f["Side"] == "Buy" else -1) * float(f["LastQty"]), float(f["LastPx"]), float(f["Commission"].split()[0]))
              for f in rows(f"reports/seoul-price-{run}/fills.csv")]
    events += [(t, 0, c, close, 0, 0) for c in COINS for t, close, _ in PRICES[c]]
    if funding:
        events += [(datetime.fromtimestamp(int(r["timestamp"]) / 1000, timezone.utc), 2, c, float(r["rate"]), 0, 0) for c in COINS for r in rows(f"{OUT}/funding-{c}.csv")]
    cash, paid, held, price, value = 100_000.0, 0.0, dict.fromkeys(COINS, 0.0), {}, {}
    for time, kind, coin, a, b, c in sorted(events, key=lambda e: e[:3]):
        if kind == 0:
            price[coin] = a
        elif kind == 1:
            cash -= a * b + c
            held[coin] += a
        elif held[coin]:
            cash -= held[coin] * price[coin] * a
            paid += held[coin] * price[coin] * a
        value[day(time)] = cash + sum(q * price[x] for x, q in held.items() if q)
    return value, paid


def part(points, first, last):
    """From the last value before `first` to the last value up to `last`."""
    before = [p for p in points if p[0] < first]
    return (before[-1:] or points[:1]) + [p for p in points if first <= p[0] <= last]


def changes(points):
    return {b[0]: b[1] / a[1] - 1 for a, b in zip(points, points[1:])}


def stats(points):
    v = [p[1] for p in points]
    peak, worst = v[0], 0.0
    for x in v:
        peak = max(peak, x)
        worst = max(worst, 1 - x / peak)
    daily = list(changes(points).values())
    mean = sum(daily) / len(daily)
    dev = math.sqrt(sum((x - mean) ** 2 for x in daily) / (len(daily) - 1))
    return {"return": (v[-1] / v[0] - 1) * 100, "maxdd": worst * 100, "sharpe": mean / dev * math.sqrt(365) if dev else 0.0}


def correlation(a, b):
    days = sorted(a.keys() & b.keys())
    x, y = [a[d] for d in days], [b[d] for d in days]
    mx, my = sum(x) / len(x), sum(y) / len(y)
    return sum((p - mx) * (q - my) for p, q in zip(x, y)) / math.sqrt(sum((p - mx) ** 2 for p in x) * sum((q - my) ** 2 for q in y))


bitcoin = {}
for time, close, _ in closes("BTC"):
    bitcoin[day(time)] = close
bitcoin = part(sorted(bitcoin.items()), FIRST, LAST)
s, half, gaps = {}, {}, []
for run, label in RUNS.items():
    whole = curve(run)
    points = part(whole, FIRST, LAST)
    s[run] = stats(points)
    half[run] = [stats(part(whole, a, b))["return"] for a, b in ((FIRST, HALF), (HALF + "x", LAST))]
    report = json.load(open(f"reports/seoul-price-{run}/result.json"))
    fees = float([c for c in report["currencies"] if c["currency"] == "USDT"][0]["totalCommissions"])
    own, paid = rebuilt(run, run != "no-funding")
    gaps.append(max(abs(own[d] / v - 1) for d, v in points if d in own))
    s[run]["correlation"] = correlation(changes(points), changes(bitcoin))
    print(f"{label:32} return {s[run]['return']:+8.1f} %  halves {half[run][0]:+8.1f} % {half[run][1]:+8.1f} %  deepest fall {s[run]['maxdd']:5.1f} %  Sharpe {s[run]['sharpe']:+.2f}  "
          f"with bitcoin {s[run]['correlation']:+.2f}  fills {len(rows(f'reports/seoul-price-{run}/fills.csv')):5}  fees {fees:8,.0f}  funding paid {paid:+8,.0f}")
    if report["faultedStrategies"] or len(rows(f"reports/seoul-price-{run}/liquidations.csv") if report.get("liquidations") else []):
        print("  faults or liquidations in this run")
b = stats(bitcoin)
print(f"{'BTC future held, no costs':32} return {b['return']:+8.1f} %  deepest fall {b['maxdd']:5.1f} %  Sharpe {b['sharpe']:+.2f}")
print(f"accounts rebuilt from fills, candles and funding: largest gap {max(gaps) * 100:.4f} %\n")

r = s["rule"]
marks = [
    ("1 ends ahead after costs and funding", r["return"] > 0, f"{r['return']:+.1f} %"),
    ("2 earns more than its opposite", r["return"] > s["follow"]["return"], f"{r['return']:+.1f} % vs {s['follow']['return']:+.1f} %"),
    ("3 better Sharpe than the same sum without Seoul", r["sharpe"] > s["price"]["sharpe"], f"{r['sharpe']:+.2f} vs {s['price']['sharpe']:+.2f}"),
    ("4 ahead in both halves", min(half["rule"]) > 0, "; ".join(f"{x:+.1f} %" for x in half["rule"])),
    ("5 deepest fall under 30 %", r["maxdd"] < 30, f"{r['maxdd']:.1f} %"),
    ("6 moves with bitcoin by less than 0.3 either way", abs(r["correlation"]) < 0.3, f"{r['correlation']:+.2f}"),
    ("7 still ahead at double cost", s["double-cost"]["return"] > 0, f"{s['double-cost']['return']:+.1f} %"),
]
for name, ok, detail in marks:
    print(f"{'PASS' if ok else 'FAIL'}  {name}: {detail}")
failed = sum(not ok for _, ok, _ in marks)
print("ALL MARKS PASS" if not failed else f"THE ENTRY FAILS: {failed} of {len(marks)} marks not met")
