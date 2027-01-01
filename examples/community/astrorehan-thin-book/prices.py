"""Prices every fill of the backtest again at trades that really took place, from the trade files of Binance and Bybit.

    python examples/community/astrorehan-thin-book/prices.py

An order is taken to arrive some seconds after the minute of its signal has ended. It gets the prices of the next trades in which
somebody else bought (for a buy) or sold (for a sale), until its size is done. Needs the files Prepare downloaded. Reads several gigabytes
and keeps only the prices found, so it can be stopped and started again. Python 3.9 or later, no packages."""
import bisect
import collections
import datetime as dt
import gzip
import hashlib
import io
import sys
import time
import urllib.error
import urllib.request
import zipfile
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

import audit

KEEP = Path("artifacts/thin-book/trades")
WINDOW = 600                      # an order that finds no trade within ten minutes keeps the price of the backtest
DELAYS = 1, 3, 10, 30, 60
LIMIT = float(sys.argv[sys.argv.index("--seconds") + 1]) if "--seconds" in sys.argv else 1e9


def url(venue, symbol, day):
    if venue == "BYBIT":
        return f"https://public.bybit.com/trading/{symbol}/{symbol}{day}.csv.gz"
    kind = "cm" if symbol.endswith("USD_PERP") else "um"
    return f"https://data.binance.vision/data/futures/{kind}/daily/aggTrades/{symbol}/{symbol}-aggTrades-{day}.zip"


def kept(key, orders):
    """The name contains the orders, so that other orders are priced anew."""
    return KEEP / f"{'-'.join(map(str, key))}-{hashlib.sha256(repr(orders).encode()).hexdigest()[:8]}.csv"


def download(address):
    for attempt in range(5):
        try:
            with urllib.request.urlopen(urllib.request.Request(address, headers={"User-Agent": "Mozilla/5.0"}), timeout=60) as answer:
                return answer.read()
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return None
        except OSError:
            pass
        time.sleep(1 + attempt)
    raise OSError(f"No answer for {address}")


def fetch(job):
    """Writes the price every order on this contract and day gets, after each of the delays. Orders are (minute, 1 for a buy, dollars)."""
    started, (venue, symbol, day), orders = job
    minutes = {x[0] for x in orders}
    path = kept(*job[1:])
    if path.exists() or time.time() - started > LIMIT:
        return
    body = download(url(venue, symbol, day))
    out = []
    if body:
        if venue == "BINANCE":
            with zipfile.ZipFile(io.BytesIO(body)) as z:
                body = z.read(z.namelist()[0])
            column, scale = 5, 1
        else:
            body = gzip.decompress(body)
            column, scale = 0, 1000
        at = 0 if body[:1].isdigit() else body.index(b"\n") + 1
        stamp = lambda i: float(body[i:body.index(b"\n", i)].split(b",")[column]) * scale
        last = body.rindex(b"\n", 0, len(body) - 1) + 1
        coin = symbol.endswith(("USD_PERP", "USD"))
        unit = (100 if symbol == "BTCUSD_PERP" else 10) if venue == "BINANCE" else 1

        def keep(row):
            price = float(row[1] if venue == "BINANCE" else row[4])
            size = float(row[2] if venue == "BINANCE" else row[3])
            buyer = row[6].strip().lower() != b"true" if venue == "BINANCE" else row[2] == b"Buy"
            t = float(row[column]) * scale
            out.append((t, price, size * unit if coin else size * price, buyer))

        if stamp(at) <= stamp(last):
            for minute in sorted(minutes):
                low, high, start = at, len(body), minute * 60_000
                while low < high:
                    middle = body.rfind(b"\n", at, (low + high) // 2) + 1 or at
                    if stamp(middle) < start:
                        low = body.index(b"\n", middle) + 1
                    else:
                        high = middle
                while low < len(body):
                    end = body.find(b"\n", low)
                    row = body[low:end if end > 0 else len(body)].split(b",")
                    if float(row[column]) * scale >= start + WINDOW * 1000:
                        break
                    keep(row)
                    low = end + 1 if end > 0 else len(body)
        else:
            # Older files of Bybit run backwards.
            for text in reversed(body[at:].splitlines()):
                row = text.split(b",")
                t = float(row[column]) * scale
                if any(m * 60_000 <= t < m * 60_000 + WINDOW * 1000 for m in minutes):
                    keep(row)
    out.sort(key=lambda x: x[0])
    times = [x[0] for x in out]
    lines = []
    for minute, buy, dollars in orders:
        near = out[bisect.bisect_left(times, minute * 60_000):bisect.bisect_left(times, (minute + WINDOW // 60) * 60_000)]
        found = [taken(near, minute, buy, dollars, delay) for delay in DELAYS]
        lines.append(f"{minute},{int(buy)}," + ",".join("" if x is None else repr(x) for x in found) + "\n")
    path.with_suffix(".part").write_text("".join(lines))
    path.with_suffix(".part").replace(path)


def taken(trades, minute, buy, dollars, delay):
    """Average price of the first trades on the right side after the delay, or nothing."""
    start = minute * 60_000
    spent = units = 0.0
    for t, price, size, buyer in trades:
        if start + delay * 1000 <= t < start + WINDOW * 1000 and buyer == buy:
            part = min(size, dollars - spent)
            spent += part
            units += part / price
            if spent >= dollars - 1e-6:
                break
    return spent / units if units else None


def main():
    pairs = audit.read_pairs()
    run = audit.simulate(pairs)
    day = lambda minute: dt.date(1970, 1, 1) + dt.timedelta(days=minute // 1440)
    jobs = collections.defaultdict(list)
    for m, venue, symbol, size, price in run["fills"]:
        # A fill is named by the minute in which its candle ends, the order was sent when that candle began.
        jobs[venue, symbol, day(m - 1)].append((m - 1, size > 0, round(abs(size) * price, 2)))
    KEEP.mkdir(parents=True, exist_ok=True)
    started = time.time()
    with ProcessPoolExecutor(8) as pool:
        for n, task in enumerate(as_completed([pool.submit(fetch, (started, k, v)) for k, v in sorted(jobs.items(), key=lambda x: str(x[0]))]), 1):
            task.result()
            if n % 100 == 0:
                print(f"{n} of {len(jobs)} files", flush=True)
    missing = sum(not kept(*x).exists() for x in jobs.items())
    print(f"{len(jobs) - missing} of {len(jobs)} files read, {time.time() - started:.0f} s")
    if missing:
        return
    found = {}
    for (venue, symbol, d), orders in jobs.items():
        for text in kept((venue, symbol, d), orders).read_text().splitlines():
            minute, buy, *prices = text.split(",")
            found[int(minute), venue, symbol, buy == "1"] = [float(x) if x else None for x in prices]
    for k, delay in enumerate(DELAYS):
        real, worse, none = {}, collections.defaultdict(list), 0
        for i, (m, venue, symbol, size, price) in enumerate(run["fills"]):
            p = found[m - 1, venue, symbol, size > 0][k]
            if p is None:
                none += 1
            else:
                real[i] = p
                worse[venue].append((p / price - 1) * (1 if size > 0 else -1))
        again = audit.simulate(pairs, real=real)
        print(audit.line(f"{delay} seconds, {none} of {len(run['fills'])} without a trade", again))
        print("   worse than the candle's opening price, per fill:", {k: f"{sum(v) / len(v):.2%}" for k, v in worse.items()})
        if delay == 10:
            audit.by_year(again)


if __name__ == "__main__":
    main()
