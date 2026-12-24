"""Verify public Binance monthly spot archives and produce a continuous index with explicit gaps."""
import csv
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from decimal import Decimal as D
from hashlib import sha256
from io import BytesIO, TextIOWrapper
from pathlib import Path
from time import sleep
from urllib.request import urlopen
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parent
OUT = ROOT / "obj"
CACHE = OUT / "months"
CACHE.mkdir(parents=True, exist_ok=True)
URL = "https://data.binance.vision/data/spot/monthly/klines"
PIN = ROOT / "months.sha256"


def get(link):
    for retry in range(5):
        try:
            with urlopen(link, timeout=30) as response:
                return response.read()
        except OSError:
            if retry == 4:
                raise
            sleep(2**retry)


def fetch(job):
    symbol, month = job
    name = f"{symbol}-1h-{month}.zip"
    url = f"{URL}/{symbol}/1h/{name}"
    dest = CACHE / name
    checksum = dest.with_suffix(".CHECKSUM")
    if not checksum.exists():
        checksum.write_bytes(get(url + ".CHECKSUM"))
    expected = checksum.read_text().split()[0]
    blob = dest.read_bytes() if dest.exists() else get(url)
    digest = sha256(blob).hexdigest()
    if digest != expected:
        raise ValueError(f"Checksum mismatch for {name}")
    if not dest.exists():
        dest.write_bytes(blob)
    return f"{digest}  {name}"


def normalize(symbol, files):
    prev = None
    gaps = count = 0
    with (OUT / (symbol + ".csv")).open("w", newline="") as f:
        out = csv.writer(f, lineterminator="\n")
        for record in files:
            name = record.split()[1]
            if not name.startswith(symbol):
                continue
            with ZipFile(CACHE / name) as z, z.open(name[:-3] + "csv") as source:
                for row in csv.reader(TextIOWrapper(source)):
                    if row[0] == "open_time":
                        continue
                    stamp = int(row[0])
                    scale = 1000 if stamp >= 10**15 else 1
                    close = int(row[6]) + 1
                    t = stamp // scale + 3600000
                    if stamp % scale or close > t * scale or (close <= stamp and D(row[5]) != 0) or (prev is not None and t <= prev):
                        raise ValueError((name, row[0]))
                    if datetime.fromtimestamp(stamp // scale // 1000, timezone.utc).strftime("%Y-%m") not in name:
                        raise ValueError(name)
                    o, h, l, c, v = map(D, row[1:6])
                    if not (0 < l <= min(o, c) <= max(o, c) <= h and v >= 0):
                        raise ValueError(row[:6])
                    gaps += int(prev is not None and t - prev > 3600000)
                    prev = t
                    count += 1
                    out.writerow([t, *row[1:6]])
    print(symbol, count, "hours,", gaps, "gaps", flush=True)


if __name__ == "__main__":
    jobs = [(s, f"{y}-{m:02}") for s in ("BTCUSDT", "ETHUSDT", "BNBUSDT", "LTCUSDT") for y in range(2018, 2027)
            for m in range(1, 13) if (y, m) < (2026, 12)]
    with ThreadPoolExecutor(5) as pool:
        files = list(pool.map(fetch, jobs))
    if files != PIN.read_text().splitlines():
        raise ValueError("Data revision. Compare the original and current monthly checksums.")
    for symbol in ("BTCUSDT", "ETHUSDT", "BNBUSDT", "LTCUSDT"):
        normalize(symbol, files)
