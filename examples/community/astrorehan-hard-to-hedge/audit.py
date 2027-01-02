"""Calculates the backtest a second time, from the files Prepare downloaded and without the strategy's code, and compares every fill.

    python examples/community/astrorehan-hard-to-hedge/audit.py             compares your report, this calculation and the submitted result.json
    python examples/community/astrorehan-hard-to-hedge/audit.py --stress    costs, delays, other settings, controls
    python examples/community/astrorehan-hard-to-hedge/audit.py --write     replaces the submitted result.json by your report
    python examples/community/astrorehan-hard-to-hedge/audit.py --days      writes the days of every contract that the Engine has to read

The Engine reads only the days around a signal. This calculation always reads all of them, so a day missing there would show as a missing fill.

Python 3.9 or later, no packages."""
import bisect
import collections
import csv
import datetime as dt
import io
import json
import math
import sys
import zipfile
from array import array
from concurrent.futures import ProcessPoolExecutor
from decimal import ROUND_DOWN, Decimal
from pathlib import Path

HERE = Path(__file__).resolve().parent
RAW = Path("artifacts/hard-to-hedge/raw")
REPORT = Path("artifacts/hard-to-hedge/reports/hard-to-hedge/result.json")
# Left empty in the submitted result.json. The equity curve is cut to one point a day.
LONG_TABLES = "orders", "fills", "positions", "accounts", "funding", "leverages"
TIMING = "runStarted", "runFinished", "elapsedSeconds"
DAY = 1440
START = 10000.0
FIRST, LAST = dt.date(2020, 8, 28), dt.date(2026, 11, 30)
CRASH = dt.date(2025, 10, 10), dt.date(2025, 10, 11)
LAST_DAYS = {"BLUEBIRDUSDT": dt.date(2024, 3, 26), "DEFIUSDT": dt.date(2025, 8, 11), "FOOTBALLUSDT": dt.date(2024, 3, 26)}
RULES = dict(entry=0.01, median=1440, needed=700, stale=5, longest=240, position=2000.0, share=0.1, late=0, cost=0.0008, reverse=False, worst=False, real=None)


def date(minute):
    return dt.date(1970, 1, 1) + dt.timedelta(days=minute // DAY)


def decimals(text):
    return len(text.split(".")[1].rstrip("0")) if "." in text else 0


def rows(symbol, kind, first, last):
    """The lines of all monthly files. The first ones have no header line."""
    y, m = map(int, first.split("-"))
    while f"{y}-{m:02d}" <= last:
        path = RAW / f"{symbol}-{kind}-{y}-{m:02d}.zip"
        y, m = (y + 1, 1) if m == 12 else (y, m + 1)
        if path.stat().st_size:
            with zipfile.ZipFile(path) as z, z.open(z.namelist()[0]) as f:
                for line in io.TextIOWrapper(f, "utf-8"):
                    if line[0].isdigit():
                        yield line.split(",")


def load(contract):
    """Candles with trades, and values of the index. Both are named by the minute in which they end."""
    symbol, first, last = contract
    candles, places = {}, 0
    for x in rows(symbol, "candles", first, last):
        if float(x[5]) > 0:
            candles[int(x[0]) // 60000 + 1] = (float(x[1]), float(x[4]), float(x[5]), float(x[2]), float(x[3]))
            places = max(places, decimals(x[5]))
    index = {int(x[0]) // 60000 + 1: float(x[4]) for x in rows(symbol, "index", first, last) if x[4] != '""' and float(x[4]) > 0}
    paid = {int(x[0]) // 60000: float(x[2]) for x in rows(symbol, "funding", first, last)}
    return candles, places, index, paid


def distances(candles, index, r):
    """How far the price is from the index at the end of every minute, less the median of that gap over the minutes before."""
    minutes, gaps, ordered, out, first = array("q"), array("d"), [], {}, 0
    price = traded = 0
    for m in range(min(*candles, *index), max(index) + 1):
        if m in candles:
            price, traded = candles[m][1], m
        if m not in index or m - traded > r["stale"]:
            continue
        gap = math.log(price / index[m])
        while first < len(minutes) and minutes[first] < m - r["median"]:
            del ordered[bisect.bisect_left(ordered, gaps[first])]
            first += 1
        n = len(ordered)
        if n >= r["needed"]:
            out[m] = gap - (ordered[(n - 1) // 2] + ordered[n // 2]) / 2
        bisect.insort(ordered, gap)
        minutes.append(m)
        gaps.append(gap)
    return out


def simulate(symbol, data, z, r):
    """One contract. Contracts do not influence each other, because the size of a position is fixed.

    With real, fill number i is booked at the price real[i] and the exchange's fee alone. With worst, a fill is booked halfway between the opening price
    and the worst price of its minute, and the fee alone. The trades stay the same."""
    candles, places, _, paid = data
    real = r["real"] or {}
    signals = [m for m in z if abs(z[m]) >= r["entry"] and date(m - 1) < LAST_DAYS.get(symbol, dt.date.max)]
    fills, funding, worth, trades = [], [], {}, []
    cash = held = 0.0
    last, at = max(candles), 0
    while at < len(signals):
        opened = m = signals[at]
        z0 = z[m]
        side = -1 if z0 > 0 else 1
        price = candles[max(k for k in range(m - r["stale"], m + 1) if k in candles)][1]
        size = float((Decimal(r["position"]) / Decimal(repr(price))).quantize(Decimal(1).scaleb(-places), ROUND_DOWN))
        goal = side * size * (-1 if r["reverse"] else 1)
        sent, before, costs = (m, goal), cash, 0.0
        while True:
            m += 1
            if m > last:
                raise ValueError(f"{symbol} ends with a position")
            candle = candles.get(m)
            if candle and sent and m > sent[0] + r["late"]:
                wanted, sent = sent[1], None
                room = math.floor(candle[2] * r["share"] * 10**places + 1e-6) / 10**places
                amount = math.copysign(min(abs(wanted), room), wanted)
                if room > 0:
                    known = (symbol, len(fills)) in real
                    paid_price = real[symbol, len(fills)] if known else (candle[0] + candle[3 if amount > 0 else 4]) / 2 if r["worst"] else candle[0]
                    fee = abs(amount) * paid_price * (0.0005 if known or r["worst"] else r["cost"])
                    fills.append((m, symbol, amount, paid_price))
                    held = round(held + amount, 9)
                    cash -= amount * paid_price + fee
                    costs += fee
            if candle:
                price = candle[1]
            if m in paid and held:
                funding.append((m, symbol, -held * price * paid[m]))
                cash += funding[-1][2]
            worth[m] = cash + held * price
            if goal == 0 and held == 0 and sent is None:
                break
            if goal and (z.get(m, -side) * side >= 0 or m - opened >= r["longest"]):
                goal = 0.0
                if sent and m > sent[0] + r["late"]:
                    sent = None            # it waited for somebody to trade, and is cancelled
            if goal != held and sent is None:
                sent = (m, goal - held)
        trades.append((opened, m, symbol, side, cash - before, costs, z0))
        at = bisect.bisect_left(signals, m)
    return dict(fills=fills, funding=funding, worth=worth, trades=trades, cash=cash)


def contracts():
    with open(HERE / "data/contracts.csv", newline="") as f:
        return [(x["contract"], x["first"], x["last"]) for x in csv.DictReader(f)]


def runs(job):
    """All variants of one contract. The distances are calculated again only when the median changes."""
    contract, variants = job
    data, known, out = load(contract), {}, []
    for changes in variants:
        r = {**RULES, **changes}
        key = r["median"], r["needed"], r["stale"]
        if key not in known:
            known[key] = distances(data[0], data[2], r)
        out.append(simulate(contract[0], data, known[key], r))
    return out


def together(variants):
    """Runs every variant on all contracts and adds the contracts up."""
    with ProcessPoolExecutor(5) as pool:
        parts = list(pool.map(runs, [(c, variants) for c in contracts()]))
    out = []
    for each in zip(*parts):
        changes = collections.Counter()
        for run in each:
            before = 0.0
            for m, w in run["worth"].items():
                changes[m] += w - before
                before = w
        out.append(dict(changes=sorted(changes.items()), cash=sum(x["cash"] for x in each), **{k: sorted(y for x in each for y in x[k]) for k in ("fills", "funding", "trades")}))
    return out


def days_around(contract):
    """Days with a signal, the two before them for the median, and the one after for trades that go on past midnight."""
    data = load(contract)
    z = distances(data[0], data[2], RULES)
    signals = {date(m - 1) for m in z if abs(z[m]) >= RULES["entry"] and date(m - 1) < LAST_DAYS.get(contract[0], dt.date.max)}
    days = sorted({d + dt.timedelta(days=n) for d in signals for n in (-2, -1, 0, 1)})
    spans = []
    for d in days:
        if spans and d == spans[-1][1] + dt.timedelta(days=1):
            spans[-1][1] = d
        else:
            spans.append([d, d])
    return " ".join(f"{a}:{b}" for a, b in spans)


def write_days():
    path = HERE / "data/contracts.csv"
    with open(path, newline="") as f:
        listed = list(csv.DictReader(f))
    with ProcessPoolExecutor(5) as pool:
        for x, days in zip(listed, pool.map(days_around, contracts())):
            x["days"] = days
    path.write_bytes(("contract,first,last,sha256,days\n" + "".join(f"{x['contract']},{x['first']},{x['last']},{x['sha256']},{x['days']}\n" for x in listed)).encode())


def figures(run, first=FIRST, last=LAST, without=()):
    """Return on the starting balance, Sharpe ratio of daily results over 365 days, and the largest fall in any minute."""
    daily = collections.Counter()
    low = peak = total = 0.0
    for m, change in run["changes"]:
        day = date(m - 1)
        if first <= day <= last and day not in without:
            daily[day] += change
            total += change
            peak = max(peak, total)
            low = max(low, peak - total)
    n = (last - first).days + 1 - len(without)
    mean = total / n
    spread = math.sqrt((sum(x * x for x in daily.values()) - n * mean * mean) / (n - 1)) if daily else 0.0
    return total / START, mean / spread * math.sqrt(365) if spread else 0.0, low / START, daily


def line(name, run):
    """Return, Sharpe ratio and drawdown: of all days, without 10 and 11 October 2025, and since 2025."""
    parts = figures(run), figures(run, without=CRASH), figures(run, first=dt.date(2025, 1, 1))
    return f"{name:42s}" + " | ".join(f"{t:+7.1%} {s:5.2f} {d:6.1%}" for t, s, d, _ in parts) + f" | {len(run['trades'])} trades"


def shortened(report):
    short = {**report, **{k: [] for k in LONG_TABLES}}
    last = {x["timestamp"] // (DAY * 60 * 10**9): x for x in report["equityCurves"]["USDT"]}
    return {**short, "equityCurves": {"USDT": list(last.values())}}


def compare(run):
    """True when the Engine's report, this calculation and the submitted result.json agree."""
    report = json.loads(REPORT.read_text(encoding="utf-8-sig"))
    if "--write" in sys.argv:
        lines = ",\n".join(f"  {json.dumps(k)}: {json.dumps(v)}" for k, v in shortened(report).items())
        (HERE / "result.json").write_bytes(("{\n" + lines.replace('}, {"timestamp"', '},\n    {"timestamp"') + "\n}\n").encode())
    submitted = json.loads((HERE / "result.json").read_text())
    different = [k for k, v in shortened(report).items() if k not in TIMING and submitted.get(k) != v]
    print("Your report and the submitted result.json:", f"DIFFERENT in {different}" if different else "identical")
    engine = sorted((x["eventTime"] // 60_000_000_000, x["marketKey"].split("/")[2], float(x["lastQty"]) * (1 if x["side"] == "buy" else -1), float(x["lastPx"]))
                    for x in report["fills"])
    mine = run["fills"]
    equal = sum(a[:2] == b[:2] and abs(a[2] - b[2]) < 1e-6 and a[3] == b[3] for a, b in zip(mine, engine))
    end = report["currencies"][0]["endingBalance"]
    print(f"Fills: {len(engine)} in the Engine, {len(mine)} here, {equal} the same in minute, contract, size and price")
    print(f"Funding: {sum(x['amount'] for x in report['funding']):.2f} USDT in the Engine, {sum(x[2] for x in run['funding']):.2f} here")
    print(f"Ending balance: {end:.2f} USDT in the Engine, {START + run['cash']:.2f} here\n")
    return not different and equal == len(mine) == len(engine) and abs(end - START - run["cash"]) < 0.01


def stress():
    variants = {
        "as submitted": {},
        "fee tripled": dict(cost=0.0018),
        "fee and slippage doubled": dict(cost=0.0016),
        "fee and slippage tripled": dict(cost=0.0024),
        "every order a minute later": dict(late=1),
        "every order five minutes later": dict(late=5),
        "entry at 0.8%": dict(entry=0.008),
        "entry at 1.2%": dict(entry=0.012),
        "entry at 1.5%": dict(entry=0.015),
        "median of 19 hours": dict(median=1152, needed=560),
        "median of 29 hours": dict(median=1728, needed=840),
        "at most 192 minutes": dict(longest=192),
        "at most 288 minutes": dict(longest=288),
        "at most 1 hour": dict(longest=60),
        "at most 12 hours": dict(longest=720),
        "positions of 5,000 dollars": dict(position=5000.0),
        "positions of 20,000 dollars": dict(position=20000.0),
        "halfway to the worst price": dict(worst=True),
        "control: the trade reversed": dict(reverse=True),
    }
    print(f"{'':42s}   all days             |  without 10-11 Oct 2025 |  since 2025")
    for (name, changes), run in zip(variants.items(), together(list(variants.values()))):
        if "position" in changes:
            run["changes"] = [(m, x * RULES["position"] / changes["position"]) for m, x in run["changes"]]
        print(line(name, run))


def facts(run):
    trades = run["trades"]
    results = [t[4] for t in trades]
    days, names = collections.Counter(), collections.defaultdict(list)
    for t in trades:
        days[date(t[0] - 1)] += t[4]
        names[t[2]].append(t[4])
    total = sum(results)
    print(f"{len(trades)} trades on {len(days)} days, {sum(x > 0 for x in results) / len(results):.0%} won, average {total / len(results):.2f} USDT, costs {sum(t[5] for t in trades):.0f}")
    held = sorted(t[1] - t[0] for t in trades)
    print(f"held: median {held[len(held) // 2]} minutes, a tenth longer than {held[len(held) * 9 // 10]}, longest {held[-1]}")
    for name, x in sorted(names.items()):
        print(f"{name}: {len(x)} trades, {sum(x):+.0f} USDT, {sum(y > 0 for y in x) / len(x):.0%} won, worst {min(x):+.0f}, best {max(x):+.0f}")
    print("best days", [(str(d), round(x)) for d, x in days.most_common(5)], "worst", [(str(d), round(x)) for d, x in days.most_common()[:-4:-1]])
    for name, x in (("best day", days.most_common(1)[0][1]), ("10 best days", sum(x for _, x in days.most_common(10))),
                    ("best contract", max(sum(x) for x in names.values())), ("best trade", max(results)), ("10 best trades", sum(sorted(results)[-10:]))):
        print(f"without the {name}: {(total - x) / START:+.1%}")


def by_year(run):
    for year in range(2020, 2027):
        t, s, d, _ = figures(run, first=max(dt.date(year, 1, 1), FIRST), last=min(dt.date(year, 12, 31), LAST))
        trades = [x for x in run["trades"] if date(x[0] - 1).year == year]
        print(year, f"{t:+.1%} sharpe {s:.2f} drawdown {d:.1%}, {len(trades)} trades on {len({date(x[0] - 1) for x in trades})} days")


def main():
    if "--stress" in sys.argv:
        return stress()
    if "--days" in sys.argv:
        return write_days()
    run = together([{}])[0]
    same = compare(run)
    print(line("as submitted", run))
    by_year(run)
    facts(run)
    return 0 if same else 1


if __name__ == "__main__":
    sys.exit(main())
