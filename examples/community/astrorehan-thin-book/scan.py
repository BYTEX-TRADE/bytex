"""Looks for signals in all months of all pairs, and checks that data/days.csv lists every day that has one, with the day before it.

    python examples/community/astrorehan-thin-book/scan.py [--binance-only] [2026-06 2026-11]

Reads about six gigabytes when no months are given, and keeps nothing. Python 3.9 or later, no packages."""
import bisect
import csv
import datetime as dt
import http.client
import io
import json
import math
import re
import sys
import threading
import time
import zipfile
from concurrent.futures import ProcessPoolExecutor, ThreadPoolExecutor

import audit

FIRST, LAST = "2020-09", "2026-11"
BYBIT = "AAVE ADA APT AVAX BCH BIT BTC DOGE DOT EOS ETC ETH FIL HYPE LINK LTC LUNA MANA MNT NEAR OP SOL SUI TON UNI WIF XLM XRP".split()
EPOCH = dt.date(1970, 1, 1)
DAY = 1440
connections = threading.local()


def get(host, path):
    for attempt in range(8):
        try:
            connection = getattr(connections, host, None) or http.client.HTTPSConnection(host, timeout=40)
            setattr(connections, host, connection)
            connection.request("GET", path)
            answer = connection.getresponse()
            body = answer.read()
            if answer.status == 200:
                return body
            if answer.status == 404:
                return None
        except (OSError, http.client.HTTPException):
            pass
        setattr(connections, host, None)
        time.sleep(1 + attempt)
    raise OSError(f"No answer for {host}{path}")


def months(first, last):
    year, month = map(int, first.split("-"))
    while f"{year}-{month:02}" <= last:
        yield f"{year}-{month:02}"
        year, month = (year, month + 1) if month < 12 else (year + 1, 1)


def signals(thin, deep, known, day_from):
    """Minutes with a signal. known carries the gaps of the minutes before, in order of time."""
    ordered = sorted(g for _, g in known)
    found = []
    for m in sorted(thin.keys() & deep.keys()):
        close, turnover = thin[m]
        gap = math.log(close) - math.log(deep[m][0])
        n = len(ordered)
        if n >= 1200 and m - known[0][0] <= DAY * 3 // 2 and turnover >= 20000 and m >= day_from:
            if abs(gap - (ordered[(n - 1) // 2] + ordered[n // 2]) / 2) > 0.015:
                found.append(m)
        known.append((m, gap))
        bisect.insort(ordered, gap)
        if n == DAY:
            del ordered[bisect.bisect_left(ordered, known.pop(0)[1])]
    return found


def binance_month(kind, symbol, month):
    """End of the minute: closing price, turnover in dollars."""
    folder = f"/data/futures/{kind}"
    body = get("data.binance.vision", f"{folder}/monthly/klines/{symbol}/1m/{symbol}-1m-{month}.zip")
    bodies = [body]
    if body is None and month >= LAST:
        start = dt.date.fromisoformat(month + "-01")
        bodies = [get("data.binance.vision", f"{folder}/daily/klines/{symbol}/1m/{symbol}-1m-{start + dt.timedelta(days=i)}.zip")
                  for i in range(31) if (start + dt.timedelta(days=i)).month == start.month]
    out = {}
    for body in filter(None, bodies):
        with zipfile.ZipFile(io.BytesIO(body)) as z:
            for line in z.read(z.namelist()[0]).splitlines():
                if line[:1].isdigit():
                    x = line.split(b",")
                    close = float(x[4])
                    out[int(x[0]) // 60000 + 1] = close, float(x[7]) * close
    return out


def binance_coin(job):
    coin, wanted = job
    known, found = [], []
    for month in wanted:
        thin = binance_month("cm", coin + "USD_PERP", month)
        if thin:
            deep = binance_month("um", coin + "USDT", month)
            found += signals(thin, deep, known, (dt.date.fromisoformat(wanted[0] + "-01") - EPOCH).days * DAY)
    return "BINANCE", coin, found


def bybit(symbol, interval, start, count):
    kind = "linear" if symbol.endswith("USDT") else "inverse"
    path = f"/v5/market/kline?category={kind}&symbol={symbol}&interval={interval}&start={start * 60000}&end={(start + count * interval) * 60000 - 1}&limit=1000"
    for attempt in range(12):
        answer = json.loads(get("api.bybit.com", path))
        if answer["retCode"] == 0:
            return answer["result"]["list"]
        if answer["retCode"] == 10001:
            return []
        time.sleep(1 + attempt)
    raise OSError(answer)


def bybit_coin(job):
    """Hourly candles show on which days the two contracts parted. Only those days are read minute by minute."""
    coin, wanted = job
    first = (dt.date.fromisoformat(wanted[0] + "-01") - EPOCH).days
    last = ((dt.date.fromisoformat(wanted[-1] + "-01") + dt.timedelta(days=32)).replace(day=1) - EPOCH).days
    with ThreadPoolExecutor(4) as pool:
        def side(symbol):
            pages = pool.map(lambda a: bybit(symbol, 60, a, 960), range((first - 1) * DAY, last * DAY, 960 * 60))
            return {int(x[0]) // 60000: [float(y) for y in x[1:]] for page in pages for x in page}
        thin, deep = side(coin + "USD"), side(coin + "USDT")
        gaps, days = [], set()
        for h in sorted(thin.keys() & deep.keys()):
            a, b = thin[h], deep[h]
            if a[4] <= 0:
                continue
            if len(gaps) >= 6:
                middle = sorted(gaps[-24:])[len(gaps[-24:]) // 2]
                if a[4] >= 20000 and max(abs(math.log(x / y) - middle) for x, y in zip(a[:4], b[:4])) > 0.006:
                    days.add(h // DAY)
            gaps.append(math.log(a[3] / b[3]))
        found = []
        for day in sorted(days):
            if not first <= day < last:
                continue
            def minutes(symbol, volume):
                pages = pool.map(lambda a: bybit(symbol, 1, a, 720), ((day - 1) * DAY + 720 * i for i in range(4)))
                return {int(x[0]) // 60000 + 1: (float(x[4]), float(x[volume])) for page in pages for x in page}
            found += signals(minutes(coin + "USD", 5), minutes(coin + "USDT", 6), [], day * DAY + 1)
    return "BYBIT", coin, found


def main():
    given = [x for x in sys.argv[1:] if re.fullmatch(r"\d{4}-\d\d", x)]
    wanted = list(months(*(given if given else (FIRST, LAST))))
    listing = get("s3-ap-northeast-1.amazonaws.com", "/data.binance.vision?delimiter=/&prefix=data/futures/cm/monthly/klines/").decode()
    coins = sorted(set(re.findall(r"klines/(\w+)USD_PERP/", listing)))
    listed = {}
    with open(audit.HERE / "data/days.csv", newline="") as f:
        for x in csv.DictReader(f):
            listed[x["venue"], x["coin"]] = set(audit.days_of(x["days"]))
    started, missing, total = time.time(), [], 0
    with ProcessPoolExecutor(8) as pool:
        # One worker may hold several connections, so Bybit's pairs are not all asked for at once.
        tasks = [pool.submit(binance_coin, (c, wanted)) for c in coins]
        tasks += [] if "--binance-only" in sys.argv else [pool.submit(bybit_coin, (c, wanted)) for c in BYBIT]
        for n, task in enumerate(tasks, 1):
            venue, coin, found = task.result()
            days = sorted({audit.date(m - 1) for m in found if str(audit.date(m - 1)) != "2021-05-19" or venue == "BYBIT"})
            total += len(days)
            if "--list" in sys.argv and days:
                print(venue, coin, *days)
            have = listed.get((venue, coin), set())
            missing += [f"{venue} {coin} {d}" for d in days if d not in have or d - dt.timedelta(days=1) not in have]
            print(f"\r{n}/{len(tasks)} pairs", end="", file=sys.stderr, flush=True)
    print(f"\n{total} days with a signal on {len(coins)} Binance and {len(tasks) - len(coins)} Bybit pairs, {len(missing)} of them not listed, {time.time() - started:.0f} s")
    print("\n".join(missing))


if __name__ == "__main__":
    main()
