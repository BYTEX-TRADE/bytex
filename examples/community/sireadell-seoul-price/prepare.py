"""Downloads the data, checks it, and writes the engine's catalog. Run from the repository root.

Binance: monthly files of 8 hour futures candles and funding payments from data.binance.vision. Each zip is compared with
the SHA-256 Binance publishes beside it. Upbit: daily candles from its public API, which has no published checksums. Every
finished table of both is compared with evidence/data-sha256.txt. Needs Python 3, the .NET SDK, and no account or key.
"""
import csv, hashlib, io, json, os, subprocess, sys, time, urllib.error, urllib.request, zipfile
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = "data/seoul-price"
BASE = "https://data.binance.vision/data/futures/um/monthly"
UPBIT = "https://api.upbit.com/v1/candles/days"
FIRST, LAST = (2020, 11), (2026, 11)
START, END = datetime(2020, 11, 1, tzinfo=timezone.utc), datetime(2026, 12, 1, tzinfo=timezone.utc)
COINS = ["BTC", "XRP", "ETH", "BCH", "XLM", "ADA", "CVC", "TRX", "LINK", "ETC", "THETA", "DOT", "QTUM"]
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


def month(job):
    folder, name = job
    data = kept(name, f"{BASE}/{folder}/{name}")
    if hashlib.sha256(data).hexdigest() != kept(name + ".CHECKSUM", f"{BASE}/{folder}/{name}.CHECKSUM").decode().split()[0]:
        sys.exit(f"{name} does not match Binance's SHA-256")
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        return [r for r in csv.reader(io.TextIOWrapper(z.open(z.namelist()[0]))) if r[0].isdigit()]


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


def upbit(coin):
    rows, to = {}, END
    while to > START:
        name = f"KRW-{coin}-{to:%Y-%m-%d}.json"
        fresh = not os.path.exists(f"{OUT}/files/{name}")
        for c in json.loads(kept(name, f"{UPBIT}?market=KRW-{coin}&count=200&to={to:%Y-%m-%dT%H:%M:%SZ}"), parse_float=str):
            day = datetime.fromisoformat(c["candle_date_time_utc"]).replace(tzinfo=timezone.utc)
            if START <= day < END:
                # The won per coin, and the coins that changed hands.
                rows[int(day.timestamp() * 1000) + 24 * HOUR] = [c["opening_price"], c["high_price"], c["low_price"], c["trade_price"], f"{float(c['candle_acc_trade_volume']):.8f}"]
        to -= timedelta(days=200)
        if fresh:
            time.sleep(0.15)
    return write(f"upbit-{coin}.csv", "timestamp,open,high,low,close,volume", [[t] + rows[t] for t in sorted(rows)])


def main():
    if os.path.isdir(f"{OUT}/catalog"):
        sys.exit(f"{OUT}/catalog is there already. Delete it first: a second import would add every candle again.")
    os.makedirs(f"{OUT}/files", exist_ok=True)
    with ThreadPoolExecutor(16) as pool:
        sums = [line for coin in COINS for line in binance(coin, pool)]
    sums += [upbit(coin) for coin in COINS]
    known = f"{HERE}/evidence/data-sha256.txt"
    if "--write-sums" in sys.argv:
        with open(known, "w", newline="\n") as f:
            f.write("\n".join(sums) + "\n")
    elif open(known).read().split() != " ".join(sums).split():
        sys.exit("The tables differ from evidence/data-sha256.txt")
    tool = "examples/community/sireadell-seoul-price/tool"
    done = subprocess.run(["dotnet", "run", "--project", tool, "-c", "Release", "--no-build", "--", OUT, f"{OUT}/catalog", *COINS])
    if done.returncode:
        sys.exit("The catalog was not written")
    print("All Binance files match their SHA-256, all tables match evidence/data-sha256.txt, catalog written")


main()
