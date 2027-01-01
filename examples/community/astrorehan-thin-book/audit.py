"""Calculates the backtest a second time, from the files Prepare downloaded and without the strategy's code, and compares every fill.

    python examples/community/astrorehan-thin-book/audit.py             compares your report, this calculation and the submitted result.json
    python examples/community/astrorehan-thin-book/audit.py --stress    costs, delays, other settings, controls
    python examples/community/astrorehan-thin-book/audit.py --write     replaces the submitted result.json by your report

Add --binance-only after a run with backtest-binance.json.

Python 3.9 or later, no packages."""
import bisect
import collections
import csv
import datetime as dt
import json
import math
import sys
from array import array
from concurrent.futures import ProcessPoolExecutor
from decimal import ROUND_DOWN, Decimal
from pathlib import Path

HERE = Path(__file__).resolve().parent
RAW = Path("artifacts/thin-book/raw")
BINANCE_ONLY = "--binance-only" in sys.argv
REPORT = Path(f"artifacts/thin-book/reports{'-binance' if BINANCE_ONLY else ''}/thin-book/result.json")
# Left empty in the submitted result.json. The equity curve is cut to one point a day.
LONG_TABLES = "orders", "fills", "positions", "accounts", "funding", "leverages"
TIMING = "runStarted", "runFinished", "elapsedSeconds"
DAY = 1440
COIN = {"BINANCE": "USD_PERP", "BYBIT": "USD"}
RULES = dict(entry=0.015, median=1440, needed=1200, turnover=20000.0, longest=1440, leg=1000.0, slots=10, share=0.1, late=0, leave=0.0,
             skip=("BINANCE 2021-05-19", "BINANCE 2024-09-04"), cost={"BINANCE": 0.0032, "BYBIT": 0.0070}, venues=("BINANCE",) if BINANCE_ONLY else ("BINANCE", "BYBIT"), reverse=False, worst=False, start=20000.0)
FEE = {"BINANCE": 0.0005, "BYBIT": 0.00055}
CRASH = dt.date(2025, 10, 10), dt.date(2025, 10, 11)


def date(minute):
    return dt.date(1970, 1, 1) + dt.timedelta(days=minute // DAY)


def days_of(spans):
    for span in spans.split(" "):
        ends = [dt.date.fromisoformat(x) for x in span.split(":")]
        for n in range((ends[-1] - ends[0]).days + 1):
            yield ends[0] + dt.timedelta(days=n)


def decimals(text):
    return len(text.split(".")[1].rstrip("0")) if "." in text else 0


def load(listing):
    """One pair: the minutes both contracts have, their prices and volumes, and the funding of each."""
    venue, coin, spans = listing
    sides = []
    for symbol in (coin + COIN[venue], coin + "USDT"):
        candles, places = {}, 0
        for day in days_of(spans):
            for line in (RAW / f"{venue}-{symbol}-1m-{day}.csv").read_text().splitlines():
                x = line.split(",")
                # A candle is named by the minute in which it ends.
                candles[int(x[0]) // 60000 + 1] = (float(x[1]), float(x[4]), float(x[5]), float(x[2]), float(x[3]))
                places = max(places, decimals(x[5]))
        paid = [line.split(",") for line in (RAW / f"{venue}-{symbol}-funding{'-archive' if BINANCE_ONLY else ''}.csv").read_text().splitlines()]
        sides.append((symbol, candles, 6 if symbol != coin + "USDT" else min(places, 6), {int(t) // 60000: float(rate) for t, rate in paid}))
    (_, a, _, _), (_, b, _, _) = sides
    minutes = array("q", sorted(a.keys() & b.keys()))
    gaps = array("d", (math.log(a[m][1]) - math.log(b[m][1]) for m in minutes))
    return venue, coin, sides, minutes, gaps


def distances(minutes, gaps, length, needed):
    """How far every gap is from the median of those before it, or NaN."""
    ordered, out, first = [], array("d"), 0
    for i, gap in enumerate(gaps):
        n = i - first
        if n < needed or minutes[i] - minutes[first] > length * 3 // 2:
            out.append(math.nan)
        else:
            out.append(gap - (ordered[(n - 1) // 2] + ordered[n // 2]) / 2)
        bisect.insort(ordered, gap)
        if n == length:
            del ordered[bisect.bisect_left(ordered, gaps[first])]
            first += 1
    return out


def prepared(job):
    listing, length, needed = job
    venue, coin, sides, minutes, gaps = load(listing)
    return venue, coin, sides, dict(zip(minutes, distances(minutes, gaps, length, needed)))


def simulate(pairs, real=None, **changes):
    """Goes through the minutes in order. Returns fills, funding payments, and the worth of the account after every minute with a position.

    With real, fill number i is booked at the price real[i] and the fee alone. With worst, a fill is booked halfway between the opening price and the
    worst price of the minute, and the fee alone. The trades stay the same."""
    r = {**RULES, **changes}
    pairs = [p for p in pairs if p[0] in r["venues"]]
    at = collections.defaultdict(list)
    for p, (venue, coin, sides, z) in enumerate(pairs):
        volume = sides[0][1]
        for m, x in z.items():
            if abs(x) > r["entry"] and volume[m][1] * volume[m][2] >= r["turnover"] and f"{venue} {date(m - 1)}" not in r["skip"]:
                at[m].append((-abs(x), p))
    fills, funding, worth, trades = [], [], {}, []
    open_trades = {}
    cash = 0.0
    queue = sorted(at)
    end = max(max(p[3]) for p in pairs)
    position = 0
    m = 0
    while m <= end and (position < len(queue) or open_trades):
        m = m + 1 if open_trades else queue[position]
        for p in list(open_trades):
            venue, coin, sides, z = pairs[p]
            trade = open_trades[p]
            for side, (symbol, candles, places, paid) in enumerate(sides):
                candle = candles.get(m)
                wanted = trade["goal"][side] - trade["held"][side]
                if candle and trade["sent"][side] is not None and m > trade["sent"][side] + r["late"]:
                    room = math.floor(candle[2] * r["share"] * 10**places + 1e-6) / 10**places
                    size = math.copysign(min(abs(wanted), room), wanted)
                    trade["sent"][side] = None
                    if room > 0:
                        known = real is not None and len(fills) in real
                        price = real[len(fills)] if known else (candle[0] + candle[3 if size > 0 else 4]) / 2 if r["worst"] else candle[0]
                        fills.append((m, venue, symbol, size, price))
                        fee = abs(size) * price * (FEE if known or r["worst"] else r["cost"])[venue]
                        trade["held"][side] = round(trade["held"][side] + size, 9)
                        trade["cash"] -= size * price + fee
                        cash -= size * price + fee
                        trade["costs"] += fee
                if candle:
                    trade["price"][side] = candle[1]
                if m in paid and trade["held"][side]:
                    amount = -trade["held"][side] * trade["price"][side] * paid[m]
                    funding.append((m, venue, symbol, amount))
                    trade["cash"] += amount
                    cash += amount
            filled = [abs(h) / g for h, g in zip(trade["held"], trade["size"])]
            trade["alone"] += abs(filled[0] - filled[1]) > 0.1
            if not (m in sides[0][1] and m in sides[1][1]):
                continue
            x = z[m]
            if x * trade["side"] >= r["leave"] * -r["entry"] or m - trade["opened"] > r["longest"]:
                trade["goal"] = [0.0, 0.0]
                if trade["held"] == [0.0, 0.0]:
                    trades.append((trade["opened"], m, venue, coin, trade["side"], trade["cash"], trade["costs"], trade["z"], trade["alone"]))
                    del open_trades[p]
                    continue
            for side in (0, 1):
                if trade["goal"][side] != trade["held"][side] and trade["sent"][side] is None:
                    trade["sent"][side] = m
        if position < len(queue) and queue[position] == m:
            busy = len(open_trades)
            for size, p in sorted((s, p) for s, p in at[m] if p not in open_trades):
                # A pair that became flat in this minute opens again at the next one at the earliest.
                if busy >= r["slots"] or (trades and any(t[1] == m and (t[2], t[3]) == pairs[p][:2] for t in trades[-r["slots"]:])):
                    continue
                venue, coin, sides, z = pairs[p]
                side = (-1 if z[m] > 0 else 1) * (-1 if r["reverse"] else 1)
                goal = [float((Decimal(r["leg"]) / Decimal(repr(s[1][m][1]))).quantize(Decimal(1).scaleb(-s[2]), ROUND_DOWN)) for s in sides]
                open_trades[p] = dict(side=-1 if z[m] > 0 else 1, opened=m, goal=[side * goal[0], -side * goal[1]], held=[0.0, 0.0], sent=[m, m],
                                      price=[s[1][m][1] for s in sides], cash=0.0, costs=0.0, z=z[m], size=goal, alone=0)
                busy += 1
            position += 1
        while position < len(queue) and queue[position] <= m:
            position += 1
        worth[m] = cash + sum(h * q for t in open_trades.values() for h, q in zip(t["held"], t["price"]))
    return dict(fills=fills, funding=funding, worth=worth, trades=trades, cash=cash, start=r["start"])


def figures(run, first=dt.date(2020, 9, 1), last=dt.date(2026, 11, 30), without=()):
    """Return on the starting balance, Sharpe ratio of daily results over 365 days, and the largest fall in any minute."""
    start = run["start"]
    daily = collections.Counter()
    before = low = peak = total = 0.0
    for m in sorted(run["worth"]):
        change = run["worth"][m] - before
        before = run["worth"][m]
        day = date(m - 1)
        if first <= day <= last and day not in without:
            daily[day] += change
            total += change
            peak = max(peak, total)
            low = max(low, peak - total)
    n = (last - first).days + 1 - len(without)
    mean = total / n
    spread = math.sqrt((sum(x * x for x in daily.values()) - n * mean * mean) / (n - 1)) if daily else 0.0
    return total / start, mean / spread * math.sqrt(365) if spread else 0.0, low / start, daily


def line(name, run):
    """Return, Sharpe ratio and drawdown: of all days, without 10 and 11 October 2025, and since 2025 without these days."""
    new = dt.date(2025, 1, 1)
    parts = figures(run), figures(run, without=CRASH), figures(run, first=new, without=CRASH)
    return f"{name:40s}" + " | ".join(f"{t:+7.1%} {s:5.2f} {d:6.1%}" for t, s, d, _ in parts) + f" | {len(run['trades'])} trades"


def read_pairs(length=RULES["median"], needed=RULES["needed"]):
    with open(HERE / "data/days.csv", newline="") as f:
        listings = [(x["venue"], x["coin"], x["days"]) for x in csv.DictReader(f) if x["venue"] in RULES["venues"]]
    with ProcessPoolExecutor(8) as pool:
        return list(pool.map(prepared, [(x, length, needed) for x in listings]))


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
    different = []
    if not BINANCE_ONLY:
        submitted = json.loads((HERE / "result.json").read_text())
        different = [k for k, v in shortened(report).items() if k not in TIMING and submitted.get(k) != v]
        print("Your report and the submitted result.json:", f"DIFFERENT in {different}" if different else "identical")
    engine = sorted((x["eventTime"] // 60_000_000_000, *x["marketKey"].split("/")[1:], float(x["lastQty"]) * (1 if x["side"] == "buy" else -1), float(x["lastPx"]))
                    for x in report["fills"])
    mine = sorted(run["fills"])
    # Both round sizes to the contract's step, one in decimals and one in binary numbers, so the last step may differ.
    equal = sum(a[:3] == b[:3] and abs(a[3] - b[3]) <= max(2e-6, 1e-5 * abs(b[3])) and a[4] == b[4] for a, b in zip(mine, engine))
    end = report["currencies"][0]["endingBalance"]
    print(f"Fills: {len(engine)} in the Engine, {len(mine)} here, {equal} the same in minute, contract, size and price")
    print(f"Funding: {sum(x['amount'] for x in report['funding']):.2f} USDT in the Engine, {sum(x[3] for x in run['funding']):.2f} here")
    print(f"Ending balance: {end:.2f} USDT in the Engine, {run['start'] + run['cash']:.2f} here\n")
    return not different and equal == len(mine) == len(engine) and abs(end - run["start"] - run["cash"]) < 0.05


def stress(pairs):
    def show(name, among=pairs, **changes):
        print(line(name, simulate(among, **changes)))

    print(f"{'':40s}   all days             |  without 10-11 Oct 2025 |  since 2025, without them")
    show("as submitted")
    show("with 19 May 2021 on Binance", skip=RULES["skip"][1:])
    show("fee tripled", cost={"BINANCE": 0.0042, "BYBIT": 0.0081})
    show("fee and slippage 1.5 times", cost={k: v * 1.5 for k, v in RULES["cost"].items()})
    show("fee and slippage doubled", cost={k: v * 2 for k, v in RULES["cost"].items()})
    show("every order a minute later", late=1)
    show("entry at 1.2%", entry=0.012)
    show("entry at 1.8%", entry=0.018)
    show("median of 19 hours", read_pairs(1152, 960))
    show("leaves at a fifth of the entry", leave=0.2)
    show("leaves a fifth beyond", leave=-0.2)
    show("at most 12 hours", longest=720)
    show("at most 48 hours", longest=2880)
    show("16,000 dollars in the minute", turnover=16000.0)
    show("24,000 dollars in the minute", turnover=24000.0)
    show("5 places", slots=5)
    show("20 places", slots=20)
    if not BINANCE_ONLY:
        show("Binance only", venues=("BINANCE",))
        show("Bybit only", venues=("BYBIT",))
    show("legs of 2,000 dollars, account of 40,000", leg=2000.0, start=40000.0)
    show("legs of 5,000 dollars, account of 100,000", leg=5000.0, start=100000.0)
    show("halfway to the worst price", worst=True)
    show("control: the trade reversed", reverse=True)


def facts(run):
    trades = run["trades"]
    results = [t[5] for t in trades]
    days, coins = collections.Counter(), collections.Counter()
    for t in trades:
        days[date(t[0] - 1)] += t[5]
        coins[t[3]] += t[5]
    total = sum(results)
    print(f"{len(trades)} trades on {len(days)} days, {sum(x > 0 for x in results) / len(results):.0%} won, average {total / len(results):.2f} USDT, costs {sum(t[6] for t in trades):.0f}")
    held = sorted(t[1] - t[0] for t in trades)
    print(f"held: median {held[len(held) // 2]} minutes, a tenth longer than {held[len(held) * 9 // 10]}")
    alone = [t for t in trades if t[8] > 2]
    print(f"one leg filled more than the other for over 2 minutes: {len(alone)} trades, {sum(t[5] for t in alone):+.0f} USDT together")
    print("best days", [(str(d), round(x)) for d, x in days.most_common(5)], "worst", [(str(d), round(x)) for d, x in days.most_common()[:-4:-1]])
    print("best coins", [(c, round(x)) for c, x in coins.most_common(4)], f"{sum(x > 0 for x in coins.values())} of {len(coins)} coins with a profit")
    for name, x in (("best day", days.most_common(1)[0][1]), ("3 best days", sum(x for _, x in days.most_common(3))), ("10 best days", sum(x for _, x in days.most_common(10))),
                    ("best coin", coins.most_common(1)[0][1]), ("best trade", max(results)), ("10 best trades", sum(sorted(results)[-10:]))):
        print(f"without the {name}: {(total - x) / run['start']:+.1%}")


def by_year(run):
    for year in range(2020, 2027):
        t, s, d, _ = figures(run, first=max(dt.date(year, 1, 1), dt.date(2020, 9, 1)), last=min(dt.date(year, 12, 31), dt.date(2026, 11, 30)))
        trades = [x for x in run["trades"] if date(x[0] - 1).year == year]
        print(year, f"{t:+.1%} sharpe {s:.2f} drawdown {d:.1%}, {len(trades)} trades on {len({date(x[0] - 1) for x in trades})} days")


def main():
    pairs = read_pairs()
    if "--stress" in sys.argv:
        return stress(pairs)
    run = simulate(pairs)
    same = compare(run)
    print(line("as submitted", run))
    by_year(run)
    facts(run)
    return 0 if same else 1


if __name__ == "__main__":
    sys.exit(main())
