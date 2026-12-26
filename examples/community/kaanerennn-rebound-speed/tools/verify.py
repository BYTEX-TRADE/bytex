"""Rebuilds the trades from the candles without the engine and compares them with a report.

It shares no code with the C# strategy. Usage: python verify.py <candles.csv> <config.json> <reports-dir>
"""
import bisect, csv, json, sys
from datetime import datetime, timezone
from decimal import Decimal as D
from pathlib import Path


def ms(text):
    return int(datetime.fromisoformat(text[:19] + "+00:00").timestamp() * 1000)


def signals(bars, p):
    """Every rebound as (bar number, trough price, is fast), searched from scratch at each bar."""
    n, reported = p["lookbackBars"], None
    for i in range(n - 1, len(bars)):
        window = range(i - n + 1, i + 1)
        peak = max(window, key=lambda k: (bars[k][2], k))
        trough = min(range(peak, i + 1), key=lambda k: (bars[k][3], -k))
        top, low = bars[peak][2], bars[trough][3]
        if (trough != i and trough - peak >= p["minFallBars"] and trough != reported
                and (top - low) / top >= D(str(p["minDrop"])) and 2 * bars[i][4] >= top + low):
            reported = trough
            yield i, low, i - trough <= trough - peak


def expected(bars, p):
    """Entry bar, stop price, exit bar and exit kind of each position."""
    trades, busy_until = [], -1
    for i, stop, fast in signals(bars, p):
        if i <= busy_until or (p["onlyFast"] and not fast) or bars[i][4] <= stop:
            continue
        last = min(i + p["maxHoldBars"], len(bars) - 1)
        hit = next((k for k in range(i + 1, last + 1) if bars[k][3] <= stop), None)
        # A position that a stop closes inside bar k leaves the close of bar k free for a new entry.
        exit_bar, kind = (hit, "StopMarket") if hit else (last, "Market")
        busy_until = exit_bar - 1 if hit else exit_bar
        trades.append((bars[i][0], stop, bars[exit_bar][0], kind))
    return trades


def main(candles, config, reports):
    with open(candles) as f:
        everything = [(int(r[0]), *map(D, r[1:6])) for r in list(csv.reader(f))[1:]]
    times, ok = [b[0] for b in everything], True
    for run in json.loads(Path(config).read_text()):
        name, p, data = run["engine"]["runId"], run["strategies"][0]["payload"], run["data"][0]
        bars = everything[bisect.bisect_left(times, ms(data["start"])):bisect.bisect_right(times, ms(data["end"]))]
        by_time = {b[0]: b for b in bars}
        orders = list(csv.DictReader(open(Path(reports) / name / "orders.csv")))
        fills = list(csv.DictReader(open(Path(reports) / name / "fills.csv")))
        done = {o["ClientOrderId"]: o for o in orders if o["Status"] == "Filled"}

        entries = [o for o in orders if o["Side"] == "Buy"]
        stops = [o for o in orders if o["Type"] == "StopMarket"]
        exits = [o for o in done.values() if o["Side"] == "Sell"]
        got = [(ms(e["TsLast"]), D(s["TriggerPrice"]), ms(x["TsLast"]), x["Type"]) for e, s, x in zip(entries, stops, exits)]
        want = expected(bars, p)
        hour = 3_600_000
        same = len(got) == len(want) == len(entries) == len(exits) and all(
            g[0] == w[0] and g[1] == w[1] and g[3] == w[3] and w[2] - hour <= g[2] <= w[2] for g, w in zip(got, want))

        cash, coins, outside = D(run["venues"][0]["startingBalances"][0].split()[0]), D(0), 0
        for fill in fills:
            quantity, price = D(fill["LastQty"]), D(fill["LastPx"])
            sign = 1 if fill["Side"] == "Buy" else -1
            coins += sign * quantity
            cash -= sign * quantity * price + D(fill["Commission"].split()[0])
            at = -(-ms(fill["EventTime"]) // hour) * hour
            outside += not by_time[at][3] <= price <= by_time[at][2]
        reported = json.loads((Path(reports) / name / "result.json").read_text())
        ok &= same and outside == 0 and coins == 0
        print(f"{name}: engine {len(got)} trades, rebuilt {len(want)}, identical {same}; "
              f"{len(fills)} fills, {outside} outside their candle; cash from fills {cash:.8f}; {ending(reported)}")
        for g, w in [(g, w) for g, w in zip(got, want) if g[:2] != w[:2] or g[3] != w[3]][:3]:
            print("   first differences:", g, w)
    raise SystemExit(0 if ok else 1)


def ending(result):
    text = json.dumps(result)
    key = next((k for k in ("endingBalance", "endingTotal", "ending", "end") if f'"{k}"' in text), None)
    found = []

    def walk(node):
        if isinstance(node, dict):
            if key in node and "USDT" in json.dumps(node):
                found.append(node[key])
            for value in node.values():
                walk(value)
        elif isinstance(node, list):
            for value in node:
                walk(value)

    walk(result)
    return f"report says {found[0]}" if found else "no ending balance found in the report"


if __name__ == "__main__":
    main(*sys.argv[1:4])
