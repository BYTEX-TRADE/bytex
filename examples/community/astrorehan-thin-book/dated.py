"""Applies the unchanged rule to Binance's coin-margined futures with a settlement date, at prices really paid there.

    python examples/community/astrorehan-thin-book/dated.py                 candles only, 0.1% a fill
    python examples/community/astrorehan-thin-book/dated.py --trades        also prices every fill at the next trades after the signal

The dated contract takes the place of the coin-margined perpetual, and the other leg stays the perpetual in dollars. Downloads the days in
data/dated-days.csv from Binance's public archive. --trades reads several gigabytes. Both can be stopped and started again.
Python 3.9 or later, no packages."""
import collections
import csv
import datetime as dt
import hashlib
import io
import math
import struct
import sys
import time
import urllib.error
import urllib.request
import zipfile
import zlib
from array import array
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor, as_completed
from pathlib import Path

import audit
import prices

KEEP = Path("artifacts/thin-book/dated")
ARCHIVE = "https://data.binance.vision/data/futures"
FIRST, LAST = dt.date(2020, 9, 1), dt.date(2026, 11, 30)
DAY = 1440
COST = 0.001                      # of a fill, with the candles: 0.05% fee and 0.05% slippage
BEFORE = 1500                     # no new trade in the last 25 hours of a contract
LATE = 0.005                      # in one line, an order that finds no trade within ten minutes pays this much more


def rows(address):
    """Lines of a zipped file, or nothing if it does not exist."""
    body = prices.download(address)
    if body is None:
        return None
    with zipfile.ZipFile(io.BytesIO(body)) as z:
        return [x.split(",") for x in z.read(z.namelist()[0]).decode().split() if x[0].isdigit()]


def kept(name, make):
    path = KEEP / f"{name}.csv"
    if not path.exists():
        text = make()
        path.with_suffix(".part").write_bytes(text.encode())
        path.with_suffix(".part").replace(path)
    return path.read_bytes().decode()


def candles(symbol, day):
    """Minute's start in ms, open, high, low, close, volume in coins."""
    market, volume = ("um", 5) if symbol.endswith("USDT") else ("cm", 7)
    found = rows(f"{ARCHIVE}/{market}/daily/klines/{symbol}/1m/{symbol}-1m-{day}.zip")
    if found is None:
        # Some days of 2020 to 2024 are only in the monthly files.
        found = rows(f"{ARCHIVE}/{market}/monthly/klines/{symbol}/1m/{symbol}-1m-{str(day)[:7]}.zip") or []
    start = (day - dt.date(1970, 1, 1)).days * 86_400_000
    lines = {int(x[0]): f"{','.join(x[:5])},{x[volume]}\n" for x in reversed(found) if start <= int(x[0]) < start + 86_400_000}
    return "".join(lines[t] for t in sorted(lines))


def funding(symbol, days):
    lines = {}
    for month in sorted({str(d)[:7] for d in days}):
        for x in rows(f"{ARCHIVE}/um/monthly/fundingRate/{symbol}/{symbol}-fundingRate-{month}.zip") or []:
            t = int(x[0]) // 60_000 * 60_000
            if audit.date(t // 60_000) in days:
                lines.setdefault(t, f"{t},{x[2]}\n")
    return "".join(lines[t] for t in sorted(lines))


def load(listing):
    """A contract as audit.py wants it: candles by the minute in which they end, step of the size, funding."""
    symbol, spans, _ = listing
    days = list(audit.days_of(spans))
    texts = [kept(f"{symbol}-1m-{day}", lambda day=day: candles(symbol, day)) for day in days]
    paid = kept(f"{symbol}-funding-{hashlib.sha256(spans.encode()).hexdigest()[:8]}", lambda: funding(symbol, set(days))) if symbol.endswith("USDT") else ""
    found = hashlib.sha256(("".join(texts) + paid).encode()).hexdigest()
    known, places = {}, 0
    for text in texts:
        for line in text.splitlines():
            t, o, h, low, c, v = line.split(",")
            known[int(t) // 60_000 + 1] = float(o), float(c), round(float(v), 6), float(h), float(low)
            places = max(places, audit.decimals(v))
    rates = (line.split(",") for line in paid.splitlines())
    return symbol, found, (symbol, known, min(places, 6) if symbol.endswith("USDT") else 6, {int(t) // 60_000: float(rate) for t, rate in rates})


def coin_pairs(listings):
    """The dated contracts of one coin, each with the perpetual, which comes last in the list. And the checksums."""
    *thin, deep = map(load, listings)
    return [pair(x[2], deep[2]) for x in thin], {x[0]: x[1] for x in (*thin, deep)}


def pair(thin, deep):
    """Distances of the gap from its median. Close to the settlement they are cut, so that they open nothing but still close a trade."""
    symbol, a = thin[:2]
    b = deep[1]
    settled = dt.date(2000 + int(symbol[-6:-4]), int(symbol[-4:-2]), int(symbol[-2:]))
    last = (settled - dt.date(1970, 1, 1)).days * DAY + 480 - BEFORE
    minutes = array("q", sorted(a.keys() & b.keys()))
    gaps = array("d", (math.log(a[m][1]) - math.log(b[m][1]) for m in minutes))
    limit = audit.RULES["entry"]
    far = audit.distances(minutes, gaps, audit.RULES["median"], audit.RULES["needed"])
    return "BINANCE", symbol, [thin, deep], {m: z if m <= last or math.isnan(z) else max(-limit, min(limit, z)) for m, z in zip(minutes, far)}


def read_pairs():
    with open(audit.HERE / "data/dated-days.csv", newline="") as f:
        listings = [(x["contract"], x["days"], x["sha256"]) for x in csv.DictReader(f)]
    KEEP.mkdir(parents=True, exist_ok=True)
    with ThreadPoolExecutor(24) as pool:
        # Fills the folder first, many small files at a time.
        list(pool.map(lambda x: kept(f"{x[0]}-1m-{x[1]}", lambda: candles(*x)), [(s, d) for s, spans, _ in listings for d in audit.days_of(spans)]))
    coins = [[x for x in listings if x[0].startswith(deep[0][:-1] + "_")] + [deep] for deep in listings if deep[0].endswith("USDT")]
    with ProcessPoolExecutor(6) as pool:
        # The coins with the most contracts start first.
        done = list(pool.map(coin_pairs, sorted(coins, key=len, reverse=True)))
    found = {symbol: checksum for _, checksums in done for symbol, checksum in checksums.items()}
    if "--write-checksums" in sys.argv:
        (audit.HERE / "data/dated-days.csv").write_bytes(("contract,days,sha256\n" + "".join(f"{s},{d},{found[s]}\n" for s, d, _ in listings)).encode())
    elif changed := [s for s, _, checksum in listings if found[s] != checksum]:
        print(f"Binance has changed its data of {', '.join(changed)} since this test was run, so your result may differ.")
    return sorted((x for pairs, _ in done for x in pairs), key=lambda x: x[1])


def text_until(address, last):
    """The trades of a day up to the time last, in milliseconds. The rest of the file is not downloaded."""
    for attempt in range(6):
        try:
            with urllib.request.urlopen(urllib.request.Request(address, headers={"User-Agent": "Mozilla/5.0"}), timeout=60) as answer:
                head = b""
                while len(head) < 400:
                    part = answer.read(400 - len(head))
                    if not part:
                        break
                    head += part
                name, extra = struct.unpack("<HH", head[26:30])
                unpack = zlib.decompressobj(-15)
                parts = [unpack.decompress(head[30 + name + extra:])]
                while not unpack.eof:
                    part = answer.read(1 << 18)
                    if not part:
                        raise OSError("The file ends early")
                    parts.append(unpack.decompress(part))
                    lines = parts[-1].split(b"\n")[-3:-1]
                    if len(lines) == 2 and int(lines[1].split(b",")[5]) > last + 5_000:
                        break
            whole = b"".join(parts)
            return whole[:whole.rindex(b"\n") + 1]
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return b""
        except OSError:
            pass
        time.sleep(1 + attempt)
    raise OSError(f"No answer for {address}")


def trades_path(symbol, day, orders):
    return KEEP / prices.kept(("trades", symbol, day), orders).name


def trades(job):
    """Price of every order on this contract and day after each of the delays. Orders are (minute, True for a buy, dollars)."""
    (symbol, day), orders = job
    path = trades_path(symbol, day, orders)
    if path.exists():
        return
    minutes = sorted({x[0] for x in orders})
    market, unit = ("um", 0.0) if symbol.endswith("USDT") else ("cm", 100.0 if symbol.startswith("BTC") else 10.0)
    body = text_until(f"{ARCHIVE}/{market}/daily/aggTrades/{symbol}/{symbol}-aggTrades-{day}.zip", minutes[-1] * 60_000 + prices.WINDOW * 1000)
    near = collections.defaultdict(list)
    at = 0 if body[:1].isdigit() else body.find(b"\n") + 1
    for minute in minutes:
        # The lines are in order of time, so the first trade of the minute is found by halving.
        low, high, start = at, len(body), minute * 60_000
        while low < high:
            middle = body.rfind(b"\n", at, (low + high) // 2) + 1 or at
            if int(body[middle:body.index(b"\n", middle)].split(b",")[5]) < start:
                low = body.index(b"\n", middle) + 1
            else:
                high = middle
        while low < len(body):
            end = body.index(b"\n", low)
            x = body[low:end].split(b",")
            if int(x[5]) >= start + prices.WINDOW * 1000:
                break
            price, size = float(x[1]), float(x[2])
            near[minute].append((int(x[5]), price, size * unit if unit else size * price, x[6].strip().lower() != b"true"))
            low = end + 1
    lines = []
    for minute, buy, dollars in orders:
        found = [prices.taken(near[minute], minute, buy, dollars, delay) for delay in prices.DELAYS]
        lines.append(f"{minute},{int(buy)}," + ",".join("" if x is None else repr(x) for x in found) + "\n")
    path.with_suffix(".part").write_text("".join(lines))
    path.with_suffix(".part").replace(path)


def line(name, run):
    parts = [audit.figures(run, FIRST, LAST, without)[:3] for without in ((), audit.CRASH)]
    results = [t[5] for t in run["trades"]]
    print(f"{name:42s}" + " | ".join(f"{t:+7.1%} {s:5.2f} {d:6.1%}" for t, s, d in parts)
          + f" | {len(results)} trades, {sum(x > 0 for x in results) / len(results):.0%} won, {sum(results) / len(results) / audit.RULES['leg']:+.2%} each", flush=True)


def facts(run):
    days, apart, coins = collections.Counter(), collections.Counter(), collections.Counter()
    results = [(audit.date(t[0] - 1), t[3].split("USD")[0], t[5]) for t in run["trades"]]
    total = sum(x for _, _, x in results)
    for day, coin, x in results:
        days[day] += x
        coins[coin] += x
        apart[day] += x - total / len(results)
    print(f"{len(days)} days, t of the average trade, clustered by day, {total / math.sqrt(sum(x * x for x in apart.values())):.1f}")
    for year in range(2020, 2027):
        t, s, d, _ = audit.figures(run, max(FIRST, dt.date(year, 1, 1)), min(LAST, dt.date(year, 12, 31)))
        print(year, f"{t:+.1%} sharpe {s:.2f} drawdown {d:.1%}, {sum(x[0].year == year for x in results)} trades on {len({x[0] for x in results if x[0].year == year})} days")
    for name, groups in ("day", days), ("coin", coins):
        best, most = groups.most_common(1)[0]
        print(f"without the best {name} ({best}): {(total - most) / run['start']:+.1%}, {sum(x > 0 for x in groups.values())} of {len(groups)} {name}s with a profit")
    return days


def main():
    started = time.time()
    pairs = read_pairs()
    rule = dict(venues=("BINANCE",), skip=("BINANCE 2021-05-19",))
    run = audit.simulate(pairs, cost={"BINANCE": COST}, **rule)
    print(f"{len(pairs)} dated contracts, {time.time() - started:.0f} s\n\n{'':42s}  all days              |  without 10-11 Oct 2025")
    line("opening prices, 0.1% a fill", run)
    line("   0.2% a fill", audit.simulate(pairs, cost={"BINANCE": 2 * COST}, **rule))
    line("   0.3% a fill", audit.simulate(pairs, cost={"BINANCE": 3 * COST}, **rule))
    line("   every order a minute later", audit.simulate(pairs, cost={"BINANCE": COST}, late=1, **rule))
    days = facts(run)
    if (audit.RAW / "BINANCE-BTCUSDT-funding.csv").exists():
        mine = {audit.date(t[0] - 1) for t in audit.simulate(audit.read_pairs())["trades"]}
        for name, same in ("traded too", True), ("did not trade", False):
            chosen = [t[5] for t in run["trades"] if (audit.date(t[0] - 1) in mine) == same]
            print(f"on the {sum((d in mine) == same for d in days)} days on which the strategy itself {name}: {sum(chosen) / run['start']:+.1%}, {len(chosen)} trades")
    else:
        print("run Prepare first to see how many of these days the strategy itself traded on")
    if "--trades" not in sys.argv:
        return 0
    jobs, place = collections.defaultdict(list), []
    for m, _, symbol, size, price in run["fills"]:
        key = symbol, audit.date(m - 1)
        place.append((key, len(jobs[key])))
        jobs[key].append((m - 1, size > 0, round(abs(size) * price, 2)))
    with ProcessPoolExecutor(8) as pool:
        for n, task in enumerate(as_completed([pool.submit(trades, x) for x in sorted(jobs.items(), key=str)]), 1):
            task.result()
            if n % 100 == 0:
                print(f"{n} of {len(jobs)} files with trades", file=sys.stderr, flush=True)
    found = {key: [[float(x) if x else None for x in text.split(",")[2:]] for text in trades_path(*key, orders).read_text().splitlines()] for key, orders in jobs.items()}
    print(f"\nAt prices really paid, {time.time() - started:.0f} s")
    rule["cost"] = {"BINANCE": COST}
    for k, delay in enumerate(prices.DELAYS):
        paid = [found[key][i][k] for key, i in place]
        again = audit.simulate(pairs, real={i: x for i, x in enumerate(paid) if x is not None}, **rule)
        line(f"{delay} seconds, {sum(x is None for x in paid)} of {len(paid)} without", again)
        if delay == 10:
            middle = again
            harsh = {i: x if x is not None else f[4] * (1 + LATE * (1 if f[3] > 0 else -1)) for i, (x, f) in enumerate(zip(paid, run["fills"]))}
            line(f"   these pay {LATE:.1%} more", audit.simulate(pairs, real=harsh, **rule))
            audit.FEE["BINANCE"] += 0.001
            line("   every fill costs 0.1% more", audit.simulate(pairs, real={i: x for i, x in enumerate(paid) if x is not None}, **rule))
            audit.FEE["BINANCE"] -= 0.001
    print("\nAt 10 seconds:")
    facts(middle)
    return 0


if __name__ == "__main__":
    sys.exit(main())
