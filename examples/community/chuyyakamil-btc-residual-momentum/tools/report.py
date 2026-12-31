#!/usr/bin/env python3
"""Reads saved Engine results. Standard library only.

report.py summary RESULT...            one CSV row per result.json
report.py check RESULT                 rebuilds the final balance from fills and funding
report.py same RESULT RESULT           compares two runs, ignoring the wall clock; either may be compact
report.py compact RESULT OUT           writes the short form that is committed as result.json
report.py parts RESULT                 profit by leg and by year
report.py hold RAW_DIR FIRST LAST      buy and hold of BTC and of all 16 markets, months as YYYY-MM
"""
import csv
import hashlib
import io
import json
import sys
import zipfile
from collections import defaultdict
from datetime import UTC, datetime
from decimal import Decimal
from math import sqrt
from pathlib import Path

DAY = 86_400_000_000_000
CLOCK_FIELDS = ("runStarted", "runFinished", "elapsedSeconds")
COST = 0.001
LONG_TABLES = ("orders", "fills", "accounts", "funding")


def load(path):
    return json.loads(Path(path).read_text(), parse_float=Decimal)


def text(value):
    """One-line JSON that keeps every digit the Engine wrote."""
    if isinstance(value, dict):
        return "{" + ", ".join(f"{json.dumps(k)}: {text(v)}" for k, v in value.items()) + "}"
    if isinstance(value, list):
        return "[" + ", ".join(map(text, value)) + "]"
    return str(value) if isinstance(value, Decimal) else json.dumps(value)


def digest(table):
    return {"rows": len(table), "sha256": hashlib.sha256(text(table).encode()).hexdigest()}


def shorten(r):
    """Drops the long tables and all but the last equity point of each day."""
    if "omitted" in r:
        return r
    short = {k: [] if k in LONG_TABLES else v for k, v in r.items()}
    curve = r["equityCurves"]["USDT"]
    short["equityCurves"] = {"USDT": list({-(-p["timestamp"] // DAY): p for p in curve}.values())}
    short["omitted"] = {k: digest(r[k]) for k in LONG_TABLES} | {"equityCurve": digest(curve)}
    short["fundingTotal"] = funding_total(r)
    return short


def funding_total(r):
    return r["fundingTotal"] if "omitted" in r else sum((Decimal(f["amount"]) for f in r["funding"]), Decimal(0))


def compact(path, out):
    def block(value, pad):
        if isinstance(value, list) and value and isinstance(value[0], dict):
            return "[\n" + ",\n".join(f"{pad}  {text(v)}" for v in value) + f"\n{pad}]"
        if isinstance(value, dict) and any(isinstance(v, (dict, list)) for v in value.values()):
            return "{\n" + ",\n".join(f"{pad}  {json.dumps(k)}: {block(v, pad + '  ')}" for k, v in value.items()) + f"\n{pad}}}"
        return text(value)

    Path(out).write_text(block(shorten(load(path)), "") + "\n")


def daily(points):
    """Last value at or before each midnight, from (nanoseconds, value) pairs."""
    days = {}
    for at, value in points:
        days[-(-at // DAY)] = float(value)
    out, last = [], None
    for day in range(min(days), max(days) + 1):
        last = days.get(day, last)
        out.append(last)
    return out


def ratios(equity):
    moves = [b / a - 1 for a, b in zip(equity, equity[1:])]
    mean = sum(moves) / len(moves)
    sd = sqrt(sum((m - mean) ** 2 for m in moves) / (len(moves) - 1))
    peak = drop = 0.0
    for value in equity:
        peak = max(peak, value)
        drop = max(drop, 1 - value / peak)
    return {
        "sharpe365": round(mean / sd * sqrt(365), 3),
        "vol365_pct": round(sd * sqrt(365) * 100, 2),
        "daily_drawdown_pct": round(drop * 100, 2),
    }


def summary(*paths):
    rows = []
    for path in paths:
        r = load(path)
        c = r["currencies"][0]
        rows.append({
            "run": r["runId"],
            "return_pct": round(c["returnPercent"], 3),
            "max_drawdown_pct": round(c["maxDrawdownPercent"], 3),
            "engine_sharpe": round(c["sharpeRatio"], 3),
            **ratios(daily((p["timestamp"], p["equity"]) for p in r["equityCurves"]["USDT"])),
            "orders": r["totalOrders"],
            "positions": r["totalPositions"],
            "costs": round(c["totalCommissions"], 2),
            "funding": round(funding_total(r), 2),
            "end_balance": round(c["endingBalance"], 2),
        })
    out = csv.DictWriter(sys.stdout, rows[0].keys(), lineterminator="\n")
    out.writeheader()
    out.writerows(rows)


def check(path):
    r = load(path)
    if "omitted" in r:
        sys.exit("check needs the full Engine output, not the compact file")
    c = r["currencies"][0]
    cash, held = Decimal(c["startingBalance"]), defaultdict(Decimal)
    for fill in r["fills"]:
        quantity = Decimal(fill["lastQty"]) * (1 if fill["side"] == "buy" else -1)
        cash -= quantity * Decimal(fill["lastPx"]) + Decimal(fill["commission"].split()[0])
        held[fill["marketKey"]] += quantity
    cash += sum(Decimal(f["amount"]) for f in r["funding"])
    created = {o["clientOrderId"]: o["createdTime"] for o in r["orders"]}
    late = sum(f["eventTime"] > created[f["clientOrderId"]] for f in r["fills"])
    left = [k for k, v in held.items() if v]
    print(f"rebuilt {cash}, engine {c['endingBalance']}, still open {len(left)}")
    print(f"{late} of {len(r['fills'])} fills are later than their order, the rest close the run or a delisted coin")
    return 0 if abs(cash - Decimal(c["endingBalance"])) < Decimal("0.01") and not left else 1


def same(first, second):
    a, b = load(first), load(second)
    if "omitted" in a or "omitted" in b:
        a, b = shorten(a), shorten(b)
    differ = [k for k in a.keys() | b.keys() if a.get(k) != b.get(k)]
    print("fields that differ:", ", ".join(sorted(differ)) or "none")
    return 0 if set(differ) <= set(CLOCK_FIELDS) else 1


def rows(path):
    with zipfile.ZipFile(path) as z:
        text = z.read(z.namelist()[0]).decode()
    return [r for r in csv.reader(io.StringIO(text)) if r and r[0].isdigit()]


def hold(raw, first, last):
    curves, funding = {}, {}
    for path in sorted(Path(raw).glob("*-4h-*.zip")):
        symbol, month = path.stem.split("-4h-")
        if not first <= month <= last:
            continue
        bars = [(int(r[0]) + 14_400_000, float(r[1]), float(r[4])) for r in rows(path) if float(r[5]) > 0]
        if symbol not in curves:
            curves[symbol] = (bars[0][1], [])
            funding[symbol] = 0.0
        curves[symbol][1].extend(bars)
        closes = {at: close for at, _, close in bars}
        for r in rows(Path(raw) / f"{symbol}-fundingRate-{month}.zip"):
            funding[symbol] += float(r[2]) * closes.get(int(r[0]) // 3_600_000 * 3_600_000, 0.0) / curves[symbol][0]
    paths = {}
    for symbol, (start, bars) in curves.items():
        points = [(at * 1_000_000, close / start - COST) for at, _, close in bars]
        points[-1] = (points[-1][0], points[-1][1] - COST * bars[-1][2] / start)
        paths[symbol] = daily(points)
    longest = max(map(len, paths.values()))
    for p in paths.values():
        p.extend([p[-1]] * (longest - len(p)))
    basket = [sum(p[i] for p in paths.values()) / len(paths) for i in range(longest)]
    for name, path, paid in (("BTC", paths["BTCUSDT"], funding["BTCUSDT"]), (f"{len(paths)} markets, equal start", basket, sum(funding.values()) / len(paths))):
        print(name, {"price_return_pct": round((path[-1] - 1) * 100, 2), **ratios([1.0] + path), "funding_a_perp_long_would_pay_pct": round(paid * 100, 2)})


def parts(path):
    r = load(path)
    legs = defaultdict(Decimal)
    for p in r["positions"]:
        name = "BTC hedge" if "BTCUSDT" in p["marketKey"] else f"coins {p['entrySide']}"
        legs[name] += Decimal(p["realizedPnl"].split()[0])
    legs["funding"] = funding_total(r)
    for name, value in legs.items():
        print(f"{name}: {value:.2f}")
    print(f"sum: {sum(legs.values()):.2f}")
    before = float(r["currencies"][0]["startingBalance"])
    years = {}
    for point in r["equityCurves"]["USDT"]:
        years[datetime.fromtimestamp((point["timestamp"] - 1) // 1_000_000_000, UTC).year] = float(point["equity"])
    for year, end in sorted(years.items()):
        if year >= datetime.fromtimestamp(r["backtestStart"] // 1_000_000_000, UTC).year:
            print(f"{year}: {(end / before - 1) * 100:.2f}%")
            before = end


def main(command=None, *args):
    commands = {
        "summary": summary,
        "check": check,
        "same": same,
        "compact": compact,
        "parts": parts,
        "hold": hold,
    }
    if command not in commands:
        sys.exit(__doc__.strip())
    return commands[command](*args)


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
