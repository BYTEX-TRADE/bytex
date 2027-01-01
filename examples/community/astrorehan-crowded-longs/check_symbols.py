"""Ranks every contract in Binance's archive by turnover, as the strategy does, and compares the result with data/symbols.csv.

    python examples/community/astrorehan-crowded-longs/check_symbols.py

Asks for about 47,000 small files. Python 3.9 or later, no packages."""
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
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

DATA = Path(__file__).resolve().parent / "data"
# The strategy trades the first 30. Coins down to place 36 are there for the stress test that ranks 36.
TRADED, KEPT = 30, 36
FIRST, LAST, END = dt.date(2022, 3, 1), dt.date(2026, 11, 29), dt.date(2026, 11, 30)
# Contracts on dollars, gold and baskets. Binance files some of them under coins, or no longer lists them at all.
NOT_COINS = {x + "USDT" for x in "USDC BUSD TUSD FDUSD USDP DAI USD1 USDE EUR GBP PAXG XAUT BTCDOM DEFI FOOTBALL BLUEBIRD ALL".split()}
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


def listing(prefix):
    """Folder names below a prefix of the archive."""
    names, marker = [], ""
    while True:
        url = f"https://s3-ap-northeast-1.amazonaws.com/data.binance.vision?delimiter=/&prefix={prefix}&marker={marker}"
        with urllib.request.urlopen(url, timeout=60) as response:
            text = response.read().decode()
        names += re.findall(r"<Prefix>[^<]*/([^</]+)/</Prefix>", text.split("</Prefix>", 1)[1])
        if "<IsTruncated>true" not in text:
            return names
        marker = re.search(r"<NextMarker>([^<]+)", text)[1]


def months(a, b):
    while a <= b:
        yield a.strftime("%Y-%m")
        a = (a.replace(day=1) + dt.timedelta(days=32)).replace(day=1)


def other_contracts():
    """Contracts that are not perpetuals on a coin: data/not-coins.txt, and what Binance lists now if it answers in this country."""
    known = set((DATA / "not-coins.txt").read_text().split())
    try:
        with urllib.request.urlopen("https://fapi.binance.com/fapi/v1/exchangeInfo", timeout=60) as response:
            return known | {x["symbol"] for x in json.load(response)["symbols"] if x["underlyingType"] != "COIN" or x["contractType"] != "PERPETUAL"}
    except OSError as error:
        print(f"Binance's list of contracts does not answer here ({error}). data/not-coins.txt, its copy of 1 January 2027, is enough.", flush=True)
        return known


def rebuild():
    other = other_contracts()
    symbols = [s for s in listing("data/futures/um/monthly/klines/") if s.endswith("USDT") and s not in other]
    left_out = {s for s in symbols if s in NOT_COINS or not s.isascii()}
    files = [(s, m) for s in symbols for m in months(dt.date(2021, 3, 1), END)]
    print(f"{len(symbols)} contracts, {len(files)} months to look for", flush=True)
    turnover = {s: {} for s in symbols}
    seen = {s: set() for s in symbols}

    def add(s, text):
        for r in (line.split(",") for line in text if line[:1].isdigit()):
            day = dt.date(1970, 1, 1) + dt.timedelta(milliseconds=int(r[0]))
            seen[s].add(day)
            if float(r[5]) > 0:
                turnover[s][day] = sum(map(float, r[1:5])) / 4 * float(r[5])

    with ThreadPoolExecutor(48) as pool:
        for (s, _), text in zip(files, pool.map(lambda x: archive(f"monthly/klines/{x[0]}/1d/{x[0]}-1d-{x[1]}"), files)):
            add(s, text)
        # The monthly files lack a few days that the daily files have.
        gaps = [(s, d) for s, days in seen.items() if days for i in range((max(days) - min(days)).days)
                if (d := min(days) + dt.timedelta(days=i)) not in days]
        for (s, _), text in zip(gaps, pool.map(lambda x: archive(f"daily/klines/{x[0]}/1d/{x[0]}-1d-{x[1]}"), gaps)):
            add(s, text)
    print(f"{len(gaps)} days missing from the monthly files")
    ranked, missed = {}, {}
    day = FIRST
    while day <= LAST:
        window = [day - dt.timedelta(days=i) for i in range(90)]
        full = [(-sum(t[d] for d in window), s) for s, t in turnover.items() if all(d in t for d in window)]
        first = sorted(x for x in full if x[1] not in left_out)[:KEPT]
        for _, s in first:
            ranked.setdefault(s, []).append(day)
        for x in full:
            if x[1] in left_out and x < first[TRADED - 1]:
                missed[x[1]] = missed.get(x[1], 0) + 1
        day += dt.timedelta(days=1)
    # Prices are needed from 95 days before a coin first ranks until its last position has been closed, and ratios for the 450
    # days before it ranks. Nothing starts before the coin was listed, or before March 2021.
    mine = {}
    for s, days in ranked.items():
        a = max(days[0] - dt.timedelta(days=95), min(turnover[s]))
        b = min(days[-1] + dt.timedelta(days=17), max(turnover[s]))
        ratios = max(days[0] - dt.timedelta(days=450), min(turnover[s]))
        mine[s] = (a.strftime("%Y-%m"), b.strftime("%Y-%m"), str(ratios), str(days[-1]))
    return mine, missed


def main():
    mine, missed = rebuild()
    with open(DATA / "symbols.csv") as f:
        submitted = {r["symbol"]: (r["first"], r["last"], r["first_ratio"], r["last_ratio"]) for r in csv.DictReader(f)}
    wrong = [s for s in mine.keys() | submitted.keys() if mine.get(s) != submitted.get(s)]
    print(f"{len(mine)} coins were in the first {KEPT} at some time, {len(submitted)} are in symbols.csv, {len(wrong)} differ")
    for s in sorted(wrong):
        print(" ", s, "rebuilt", mine.get(s), "submitted", submitted.get(s))
    print("Left out on purpose, with the days they would have ranked:", ascii(missed))
    return bool(wrong)


if __name__ == "__main__":
    sys.exit(main())
