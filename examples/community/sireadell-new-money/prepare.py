"""Downloads the data, checks it, and writes the engine's catalog. Run from the repository root.

All of it comes from data.binance.vision: monthly files of 8 hour futures candles and funding payments, and the daily
"metrics" file of each Sunday, which holds the open contracts every five minutes. Each zip is compared with the SHA-256 Binance
publishes beside it, and each finished table with evidence/data-sha256.txt. Needs Python 3, the .NET SDK, and no account or key.
"""
import csv, hashlib, io, os, subprocess, sys, time, urllib.error, urllib.request, zipfile
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from decimal import Decimal

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = "data/new-money"
MONTHLY = "https://data.binance.vision/data/futures/um/monthly"
DAILY = "https://data.binance.vision/data/futures/um/daily"
FIRST, LAST = (2021, 12), (2026, 11)
COINS = ["BTC", "ETH", "SAND", "1000SHIB", "MANA", "GALA", "SOL", "BNB", "XRP", "AVAX", "LTC", "DOT"]
SUNDAYS = [datetime(2021, 12, 5, tzinfo=timezone.utc) + timedelta(weeks=w) for w in range(261)]
MONTHS = [f"{y}-{m:02d}" for y in range(FIRST[0], LAST[0] + 1) for m in range(1, 13) if FIRST <= (y, m) <= LAST]
HOUR = 3_600_000


def get(url):
    for attempt in range(8):
        try:
            return urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "python", "Accept": "application/json"}), timeout=30).read()
        except OSError as error:
            if attempt == 7 or getattr(error, "code", 0) == 404:
                raise
            time.sleep(1 + attempt)


def kept(name, url):
    path = f"{OUT}/files/{name}"
    if not os.path.exists(path):
        data = get(url)
        with open(path + ".part", "wb") as f:
            f.write(data)
        os.replace(path + ".part", path)
    with open(path, "rb") as f:
        return f.read()


def table(name, url):
    data = kept(name, url)
    if hashlib.sha256(data).hexdigest() != kept(name + ".CHECKSUM", url + ".CHECKSUM").decode().split()[0]:
        raise ValueError(f"{name} does not match Binance's SHA-256")
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        return [r for r in csv.reader(io.TextIOWrapper(z.open(z.namelist()[0]))) if r[0][:1].isdigit()]


def month(job):
    folder, name = job
    return table(name, f"{MONTHLY}/{folder}/{name}")


def write(name, header, rows):
    times = [int(r[0]) for r in rows]
    if any(b <= a for a, b in zip(times, times[1:])):
        sys.exit(f"{name}: lines are not in order")
    text = header + "\n" + "".join(",".join(map(str, r)) + "\n" for r in rows)
    with open(f"{OUT}/{name}", "w", newline="\n") as f:
        f.write(text)
    return f"{hashlib.sha256(text.encode()).hexdigest()}  {name}"


def binance(coin, pool):
    s = coin + "USDT"
    bars = [r for block in pool.map(month, [(f"klines/{s}/8h", f"{s}-8h-{m}.zip") for m in MONTHS]) for r in block]
    pays = [r for block in pool.map(month, [(f"fundingRate/{s}", f"{s}-fundingRate-{m}.zip") for m in MONTHS]) for r in block]
    # A candle is stamped with the moment it ends. A payment is stamped one second after its full minute, so that the
    # candle that ends at that moment is in first and the payment uses its price.
    return [write(f"perp-{coin}.csv", "timestamp,open,high,low,close,volume", [[int(r[0]) + 8 * HOUR] + r[1:6] for r in bars]),
            write(f"funding-{coin}.csv", "timestamp,rate", [[int(r[0]) // 60_000 * 60_000 + 1000, r[2]] for r in pays])]


def contracts(coin, pool):
    """The coins in open contracts at the last reading of each Sunday, 23:55 UTC or earlier if later ones are missing."""
    def last(sunday):
        name = f"{coin}USDT-metrics-{sunday:%Y-%m-%d}.zip"
        try:
            rows = table(name, f"{DAILY}/metrics/{coin}USDT/{name}")
        except urllib.error.HTTPError as error:
            if error.code == 404:
                return None
            raise
        rows = [r for r in rows if r[0][:10] == f"{sunday:%Y-%m-%d}" and r[2] and float(r[2]) > 0]
        return (max(r[0] for r in rows), max(rows)[2]) if rows else None

    rows = []
    for sunday, found in zip(SUNDAYS, pool.map(last, SUNDAYS)):
        if found is None or found[0][11:] < "12:00":
            print(f"{coin}: no reading for Sunday {sunday:%Y-%m-%d}")
            continue
        rows.append([int((sunday + timedelta(days=1)).timestamp() * 1000), format(Decimal(found[1]).normalize(), "f")])
    return write(f"open-{coin}.csv", "timestamp,coins", rows)


def main():
    if os.path.isdir(f"{OUT}/catalog"):
        sys.exit(f"{OUT}/catalog is there already. Delete it first: a second import would add every candle again.")
    os.makedirs(f"{OUT}/files", exist_ok=True)
    with ThreadPoolExecutor(16) as pool:
        sums = [line for coin in COINS for line in [*binance(coin, pool), contracts(coin, pool)]]
    known = f"{HERE}/evidence/data-sha256.txt"
    if "--write-sums" in sys.argv:
        with open(known, "w", newline="\n") as f:
            f.write("\n".join(sums) + "\n")
    elif open(known).read().split() != " ".join(sums).split():
        sys.exit("The tables differ from evidence/data-sha256.txt")
    tool = "examples/community/sireadell-new-money/tool"
    done = subprocess.run(["dotnet", "run", "--project", tool, "-c", "Release", "--no-build", "--", OUT, f"{OUT}/catalog", *COINS])
    if done.returncode:
        sys.exit("The catalog was not written")
    print("All files match their SHA-256, all tables match evidence/data-sha256.txt, catalog written")


main()
