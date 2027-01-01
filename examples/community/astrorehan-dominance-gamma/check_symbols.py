"""Ranks every contract in Binance's archive by turnover on every day of the backtest, and checks that the months listed in
data/symbols.csv give the same 24 coins in the same order. The strategy uses the first 20, one of the stress tests all 24.

    python examples/community/astrorehan-dominance-gamma/check_symbols.py

Asks for about 21,000 small files. Python 3.9 or later, no packages."""
import csv
import datetime as dt
import http.client
import io
import json
import re
import sys
import threading
import time
import urllib.parse
import urllib.request
import zipfile
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor
from pathlib import Path

DATA = Path(__file__).resolve().parent / "data"
CANDIDATES, WINDOW, NEEDED = 24, 30, 20
FIRST, LAST = dt.date(2021, 7, 15), dt.date(2026, 11, 30)
# Contracts on dollars, gold and baskets. Binance files some of them under coins, or no longer lists them at all.
NOT_COINS = {x + "USDT" for x in "USDC BUSD TUSD FDUSD USDP DAI USD1 USDE EUR GBP PAXG XAUT BTCDOM DEFI FOOTBALL BLUEBIRD ALL".split()}
# The monthly files of some coins lack these days. The daily files have them.
HOLES = "2022-02-26", "2022-02-27", "2022-02-28", "2022-04-01", "2022-04-02"
connections = threading.local()


def archive(name):
    """The lines of one zipped CSV, or none when Binance has no such file."""
    for attempt in range(6):
        try:
            connection = getattr(connections, "open", None) or http.client.HTTPSConnection("data.binance.vision", timeout=30)
            connections.open = connection
            connection.request("GET", urllib.parse.quote(f"/data/futures/um/{name}.zip"))
            response = connection.getresponse()
            body = response.read()
            if response.status == 404:
                return []
            if response.status == 200:
                with zipfile.ZipFile(io.BytesIO(body)) as z:
                    return z.read(z.namelist()[0]).decode().splitlines()
        except (OSError, http.client.HTTPException):
            pass
        connections.open = None
        time.sleep(1 + attempt)
    raise OSError(f"No answer for {name}")


def turnovers(files):
    """Symbol, day and turnover for a part of the files."""
    def read(file):
        s, when = file
        lines = archive(f"{'daily' if len(when) > 7 else 'monthly'}/klines/{s}/1d/{s}-1d-{when}")
        rows = [line.split(",") for line in lines if line[:1].isdigit()]
        return [(s, dt.date(1970, 1, 1) + dt.timedelta(milliseconds=int(r[0])), sum(map(float, r[1:5])) / 4 * float(r[5])) for r in rows if float(r[5]) > 0]

    with ThreadPoolExecutor(24) as pool:
        return [x for part in pool.map(read, files) for x in part]


def listing(prefix):
    """Names of the folders below a prefix of the archive, or of the files when there are no folders."""
    names, marker = [], ""
    while True:
        url = f"https://s3-ap-northeast-1.amazonaws.com/data.binance.vision?delimiter=/&prefix={urllib.parse.quote(prefix)}&marker={urllib.parse.quote(marker)}"
        with urllib.request.urlopen(url, timeout=60) as response:
            text = response.read().decode()
        names += re.findall(r"<Prefix>[^<]*/([^</]+)/</Prefix>", text.split("</Prefix>", 1)[1]) or re.findall(r"<Key>([^<]+)\.zip</Key>", text)
        if "<IsTruncated>true" not in text:
            return names
        marker = re.search(r"<NextMarker>([^<]+)", text)[1]


def months(a, b):
    while a <= b:
        yield a.strftime("%Y-%m")
        a = (a.replace(day=1) + dt.timedelta(days=32)).replace(day=1)


def candidates(turnover):
    """For every day, the most traded coins over the 30 days before it. A coin needs 20 of them."""
    count = (LAST - FIRST).days + 1
    ranked = [[] for _ in range(count)]
    for s, days in turnover.items():
        values = [days.get(FIRST + dt.timedelta(days=i), 0.0) for i in range(-WINDOW, count - 1)]
        for i in range(count):
            known = [v for v in values[i:i + WINDOW] if v]
            if len(known) >= NEEDED:
                ranked[i].append((-sum(known) / len(known), s))
    return {FIRST + dt.timedelta(days=i): [s for _, s in sorted(x)[:CANDIDATES]] for i, x in enumerate(ranked)}


def other_contracts():
    """Contracts that are not perpetuals on a coin: data/not-coins.txt, and what Binance lists now if it answers in this country."""
    known = set((DATA / "not-coins.txt").read_text().split())
    try:
        with urllib.request.urlopen("https://fapi.binance.com/fapi/v1/exchangeInfo", timeout=60) as response:
            return known | {x["symbol"] for x in json.load(response)["symbols"] if x["underlyingType"] != "COIN" or x["contractType"] != "PERPETUAL"}
    except OSError as error:
        print(f"Binance's list of contracts does not answer here ({error}). data/not-coins.txt, its copy of 1 January 2027, is enough.", flush=True)
        return known


def load():
    """Turnover by contract and day, for every USDT contract on a single coin except BTC."""
    other = other_contracts()
    symbols = [s for s in listing("data/futures/um/monthly/klines/") if s.endswith("USDT") and s not in other and s != "BTCUSDT"]
    with ThreadPoolExecutor(32) as pool:
        names = pool.map(lambda s: listing(f"data/futures/um/monthly/klines/{s}/1d/"), symbols)
        files = [(s, x[-7:]) for s, found in zip(symbols, names) for x in found if "2021-06" <= x[-7:] <= f"{LAST:%Y-%m}"]
    files += [(s, day) for s, m in files for day in HOLES if day.startswith(m)]
    print(f"{len(symbols)} contracts, {len(files)} files", flush=True)
    turnover = {s: {} for s in symbols}
    with ProcessPoolExecutor(6) as pool:
        for part in pool.map(turnovers, [files[i::24] for i in range(24)]):
            for s, day, value in part:
                turnover[s][day] = value
    return turnover


def main():
    turnover = load()
    left_out = {s for s in turnover if s in NOT_COINS or not s.isascii()}
    coins = {s: t for s, t in turnover.items() if s not in left_out}
    listed = {}
    with open(DATA / "symbols.csv") as f:
        for row in csv.DictReader(f):
            spans = [[dt.date.fromisoformat(x + "-01") for x in span.split(":")] for span in row["months"].split()]
            listed[row["symbol"]] = {m for a, b in spans for m in months(a, b)}
    submitted = {s: {d: v for d, v in t.items() if d.strftime("%Y-%m") in listed[s]} for s, t in coins.items() if s in listed}
    full, mine, everything = candidates(coins), candidates(submitted), candidates(turnover)
    different = [day for day in full if full[day] != mine[day]]
    for day in different:
        print(" ", day, "all contracts:", sorted(set(full[day]) - set(mine[day])), "listed months:", sorted(set(mine[day]) - set(full[day])))
    missed = {s: sum(s in x[:20] for x in everything.values()) for s in left_out}
    print(f"{len(full)} days checked, {len(different)} with other candidates")
    print("Left out on purpose, with the number of days they would have been among the first 20:", ascii({s: n for s, n in missed.items() if n}))
    return bool(different)


if __name__ == "__main__":
    sys.exit(main())
