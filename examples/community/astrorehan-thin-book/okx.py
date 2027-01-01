"""Applies the unchanged rule to a third exchange, OKX, at prices really paid there.

    python examples/community/astrorehan-thin-book/okx.py

Downloads one-minute candles and trades of the days in data/okx-days.csv from OKX's public files, finds the signals with the code of
audit.py, and prices every fill at the next trades after the signal. OKX's files begin in October 2021. Can be stopped and started
again. Python 3.9 or later, no packages."""
import bisect
import collections
import csv
import datetime as dt
import http.client
import io
import math
import sys
import threading
import time
import zipfile
from array import array
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor
from pathlib import Path

import audit
import prices

KEEP = Path("artifacts/thin-book/okx")
HOST = "static.okx.com"
FIRST, LAST = dt.date(2021, 10, 1), dt.date(2026, 11, 30)
FEE = 0.0005
DAY = 1440
EAST = 480                        # OKX cuts its files at midnight in UTC+8
connections, gate, turn = threading.local(), threading.Lock(), [0.0]


def get(path):
    """At most five requests a second from a process. OKX refuses for a while when asked much faster."""
    for attempt in range(6):
        with gate:
            turn[0] = at = max(turn[0] + 0.2, time.time())
        time.sleep(max(0.0, at - time.time()))
        try:
            connection = getattr(connections, "it", None) or http.client.HTTPSConnection(HOST, timeout=60)
            connections.it = connection
            connection.request("GET", path, headers={"User-Agent": "Mozilla/5.0"})
            answer = connection.getresponse()
            body = answer.read()
            if answer.status == 200:
                return body
            if answer.status == 404:
                return None
            raise SystemExit(f"OKX answered {answer.status} for {path}. Wait some minutes and start again, finished files are kept.")
        except (OSError, http.client.HTTPException):
            connections.it = None
            time.sleep(1 + attempt)
    raise SystemExit(f"No answer for {path}")


def table(kind, symbol, day):
    """The lines of a file, and the place of every column."""
    body = get(f"/cdn/okex/traderecords/{kind}/daily/{day:%Y%m%d}/{symbol}-{kind}-{day}.zip")
    if body is None:
        return [], {}
    with zipfile.ZipFile(io.BytesIO(body)) as z:
        head, *lines = z.read(z.namelist()[0]).splitlines()
    return lines, {c: i for i, c in enumerate(head.decode().split(","))}


def candles(symbol, day):
    """Minute in which the candle ends, open, close, contracts, high, low. One file per day in UTC+8."""
    path = KEEP / f"{symbol}-1m-{day}.csv"
    if not path.exists():
        lines, at = table("candlesticks", symbol, day)
        split = (x.decode().split(",") for x in lines)
        found = {int(x[at["open_time"]]) // 60000 + 1: [x[at[c]] for c in ("open", "close", "vol", "high", "low")] for x in split}
        path.with_suffix(".part").write_text("".join(f"{m},{','.join(found[m])}\n" for m in sorted(found)))
        path.with_suffix(".part").replace(path)
    for line in path.read_text().splitlines():
        m, *x = line.split(",")
        yield int(m), [float(y) for y in x]


def load(listing):
    """A pair as audit.py wants it. Files before and after midnight in UTC+8 together make the UTC days."""
    coin, face, spans = listing
    face = {"USD": 100.0 if coin == "BTC" else 10.0, "USDT": float(face)}
    wanted = set(audit.days_of(spans))
    files = sorted(wanted | {d + dt.timedelta(days=1) for d in wanted})
    sides = []
    for quote in ("USD", "USDT"):
        known = {}
        for day in files:
            for m, (o, c, v, h, low) in candles(f"{coin}-{quote}-SWAP", day):
                if audit.date(m - 1) in wanted:
                    known[m] = (o, c, v * face[quote] / (c if quote == "USD" else 1.0), h, low)
        sides.append((f"{coin}-{quote}-SWAP", known, 6, {}))
    a, b = sides[0][1], sides[1][1]
    minutes = array("q", sorted(a.keys() & b.keys()))
    gaps = array("d", (math.log(a[m][1]) - math.log(b[m][1]) for m in minutes))
    return "OKX", coin, sides, dict(zip(minutes, audit.distances(minutes, gaps, audit.RULES["median"], audit.RULES["needed"])))


def trades(job):
    """Price of every order on this contract and day after each of the delays. Orders are (minute, True for a buy, dollars)."""
    (symbol, day, face), orders = job
    path = KEEP / prices.kept(("trades", symbol, day), orders).name
    if path.exists():
        return
    near = []
    minutes = sorted({x[0] for x in orders})
    before = None
    seen = set()
    twice = False
    lines, at = table("trades", symbol, day)
    clock = at.get("created_time")
    for text in lines:
        x = text.split(b",")
        t = int(x[clock])
        i = bisect.bisect_right(minutes, t // 60000) - 1
        if i < 0 or t >= (minutes[i] * 60 + prices.WINDOW) * 1000:
            continue
        number, side, price, size = x[at["trade_id"]], x[at["side"]], float(x[at["price"]]), x[at["size"]]
        if number in seen:
            twice = True
            continue
        seen.add(number)
        near.append((t, int(number), price, float(size) * face * (price if symbol.endswith("USDT-SWAP") else 1.0), side.lower() == b"buy"))
    near.sort(key=lambda x: x[:2])
    if twice:
        # OKX's older files list each trade for the buyer and the seller. Then a higher price than before marks a buy.
        for i, (t, number, price, dollars, buyer) in enumerate(near):
            last = near[i - 1] if i else None
            buyer = buyer if last is None else before if price == last[2] else price > last[2]
            before = buyer
            near[i] = (t, number, price, dollars, buyer)
    near = [(t, price, dollars, buyer) for t, _, price, dollars, buyer in near]
    lines = []
    for minute, buy, dollars in orders:
        found = [prices.taken(near, minute, buy, dollars, delay) for delay in prices.DELAYS]
        lines.append(f"{minute},{int(buy)}," + ",".join("" if x is None else repr(x) for x in found) + "\n")
    path.with_suffix(".part").write_text("".join(lines))
    path.with_suffix(".part").replace(path)


def line(name, run):
    """Return, Sharpe ratio and drawdown, without and with 10 and 11 October 2025."""
    parts = [audit.figures(run, FIRST, LAST, without)[:3] for without in ((), audit.CRASH)]
    results = [t[5] for t in run["trades"]]
    days = {audit.date(t[0] - 1) for t in run["trades"]}
    print(f"{name:34s}" + " | ".join(f"{t:+7.2%} {s:5.2f} {d:6.2%}" for t, s, d in parts)
          + f" | {len(results)} trades on {len(days)} days, {sum(x > 0 for x in results) / len(results):.0%} won, {sum(results) / len(results) / audit.RULES['leg']:+.2%} each")


def main():
    KEEP.mkdir(parents=True, exist_ok=True)
    audit.FEE["OKX"] = FEE
    rule = dict(venues=("OKX",), cost={"OKX": FEE}, skip=())
    started = time.time()
    with open(audit.HERE / "data/okx-days.csv", newline="") as f:
        listings = [(x["coin"], x["coins_per_contract"], x["days"]) for x in csv.DictReader(f)]
    with ThreadPoolExecutor(4) as pool:
        pairs = list(pool.map(load, listings))
        run = audit.simulate(pairs, **rule)
        face = {coin: float(x) for coin, x, _ in listings}
        jobs = collections.defaultdict(list)
        for m, _, symbol, size, price in run["fills"]:
            coin, quote, _ = symbol.split("-")
            unit = face[coin] if quote == "USDT" else 100.0 if coin == "BTC" else 10.0
            jobs[symbol, audit.date(m - 1 + EAST), unit].append((m - 1, size > 0, round(abs(size) * price, 2)))
    with ProcessPoolExecutor(5) as pool:
        list(pool.map(trades, sorted(jobs.items())))
    print(f"{len(listings)} pairs, {len(jobs)} files with trades, {time.time() - started:.0f} s\n")
    found = {}
    for (symbol, day, _), orders in jobs.items():
        for text in (KEEP / prices.kept(("trades", symbol, day), orders).name).read_text().splitlines():
            minute, buy, *paid = text.split(",")
            found[int(minute), symbol, buy == "1"] = [float(x) if x else None for x in paid]
    print(f"{'':34s}  all days              |  without 10-11 Oct 2025")
    line("opening prices, fee only", run)
    for k, delay in enumerate(prices.DELAYS):
        paid = {i: found[m - 1, symbol, size > 0][k] for i, (m, _, symbol, size, _) in enumerate(run["fills"])}
        again = audit.simulate(pairs, real={i: x for i, x in paid.items() if x is not None}, **rule)
        line(f"{delay} seconds, {sum(x is None for x in paid.values())} of {len(paid)} without", again)
        if delay == 10:
            middle = again
            audit.FEE["OKX"] = FEE + 0.001
            line("  the same, 0.1% more a fill", audit.simulate(pairs, real={i: x for i, x in paid.items() if x is not None}, **rule))
            audit.FEE["OKX"] = FEE
    results = [(audit.date(t[0] - 1), t[5]) for t in middle["trades"]]
    mean = sum(x for _, x in results) / len(results)
    days, apart = collections.Counter(), collections.Counter()
    for day, x in results:
        days[day] += x
        apart[day] += x - mean
    even = sum(days.values()) / len(days)
    spread = math.sqrt(sum((x - even) ** 2 for x in days.values()) / (len(days) - 1))
    print(f"\nAt 10 seconds: t of the average trade, clustered by day, {mean * len(results) / math.sqrt(sum(x * x for x in apart.values())):.1f}, "
          f"t of the {len(days)} daily totals {even / spread * math.sqrt(len(days)):.1f}")
    for year in range(2021, 2027):
        chosen = [t for t in middle["trades"] if audit.date(t[0] - 1).year == year]
        print(year, f"{sum(t[5] for t in chosen) / middle['start']:+.2%}, {len(chosen)} trades on {len({audit.date(t[0] - 1) for t in chosen})} days")
    for name, key in (("day", lambda t: audit.date(t[0] - 1)), ("coin", lambda t: t[3])):
        groups = collections.Counter()
        for t in middle["trades"]:
            groups[key(t)] += t[5]
        best, most = groups.most_common(1)[0]
        print(f"without the best {name} ({best}): {(sum(groups.values()) - most) / middle['start']:+.2%}, {sum(x > 0 for x in groups.values())} of {len(groups)} {name}s with a profit")
    return 0


if __name__ == "__main__":
    sys.exit(main())
