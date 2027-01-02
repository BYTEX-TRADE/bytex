"""Prices every fill of the backtest again at trades that really took place, from Binance's files of trades.

    python examples/community/astrorehan-hard-to-hedge/prices.py

An order is taken to arrive some seconds after the minute of its signal has ended. From then on it gets half of every trade in which somebody else
bought (for a buy) or sold (for a sale), at the price of that trade, until its size is done. Needs the files Prepare downloaded, and keeps the files of
trades, about 360 MB, so it can be stopped and started again. Python 3.9 or later, no packages."""
import collections
import time
import urllib.error
import urllib.request
import zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import audit

KEEP = Path("artifacts/hard-to-hedge/trades")
WINDOW = 1800                     # an order that is not done within half an hour keeps the price of the backtest
DELAYS = 1, 3, 10, 30, 60, 300


def fetch(job):
    symbol, day = job
    path = KEEP / f"{symbol}-{day}.zip"
    for attempt in range(6):
        if path.exists():
            return
        try:
            with urllib.request.urlopen(f"https://data.binance.vision/data/futures/um/daily/aggTrades/{symbol}/{symbol}-aggTrades-{day}.zip", timeout=60) as answer:
                body = answer.read()
        except urllib.error.HTTPError as e:
            if e.code != 404:
                raise
            body = b""
        except OSError:
            time.sleep(1 + attempt)
            continue
        path.with_suffix(".part").write_bytes(body)
        path.with_suffix(".part").replace(path)
    if not path.exists():
        raise OSError(f"No answer for {symbol} {day}")


def trades_of(symbol, day):
    """Time in ms, price, size, and whether the buyer was the one in a hurry."""
    path = KEEP / f"{symbol}-{day}.zip"
    if not path.stat().st_size:
        return []
    with zipfile.ZipFile(path) as z:
        rows = (x.split(",") for x in z.read(z.namelist()[0]).decode().splitlines() if x[0].isdigit())
        return [(int(x[5]), float(x[1]), float(x[2]), x[6].strip().lower() != "true") for x in rows]


def price(trades, start, amount):
    """The average price of the order, or None when half an hour is not enough for it."""
    left, paid = abs(amount), 0.0
    for t, p, size, buyer in trades:
        if start <= t < start + WINDOW * 1000 and buyer == (amount > 0):
            part = min(left, size / 2)
            paid += part * p
            left -= part
            if left <= 1e-12:
                return paid / abs(amount)
    return None


def main():
    KEEP.mkdir(parents=True, exist_ok=True)
    run = audit.together([{}])[0]
    # The same order as in audit.simulate, where fills are numbered contract by contract.
    count, orders = collections.Counter(), collections.defaultdict(list)
    for m, symbol, amount, _ in run["fills"]:
        # The candle that ends at m starts a minute earlier, and that is when the order is sent.
        orders[symbol, audit.date(m - 1)].append((count[symbol], (m - 1) * 60_000, amount))
        count[symbol] += 1
    jobs = {(s, day) for s, d in orders for day in (d, d + audit.dt.timedelta(days=1))}
    with ThreadPoolExecutor(8) as pool:
        list(pool.map(fetch, sorted(jobs)))
    found = {delay: {} for delay in DELAYS}
    for (symbol, day), wanted in orders.items():
        trades = trades_of(symbol, day) + trades_of(symbol, day + audit.dt.timedelta(days=1))
        for number, start, amount in wanted:
            for delay in DELAYS:
                x = price(trades, start + delay * 1000, amount)
                if x:
                    found[delay][symbol, number] = x
    print(f"{sum(count.values())} fills, prices found after one second: {len(found[1])}")
    print(audit.line("Engine", run))
    for delay, again in zip(DELAYS, audit.together([dict(real=found[x]) for x in DELAYS])):
        print(audit.line(f"{delay} seconds later", again))
        if delay == 10:
            audit.by_year(again)


if __name__ == "__main__":
    main()
