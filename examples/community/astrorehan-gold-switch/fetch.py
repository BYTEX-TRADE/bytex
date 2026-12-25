"""Verify both the pinned archive revision and Binance's SHA-256 before extracting."""
import csv
import hashlib
import time
from concurrent.futures import ThreadPoolExecutor
from decimal import Decimal
from io import TextIOWrapper
from pathlib import Path
from urllib.request import urlopen
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parent
WORK = ROOT / "obj"
CACHE = WORK / "months"
SYMBOLS = ("BTCUSDT", "PAXGUSDT")
HOUR = 3_600_000
FIRST = 1_725_148_800_000  # 2024-09-01 00:00 UTC
END = 1_796_083_200_000    # 2026-12-01 00:00 UTC


def get(url, path):
    if not path.exists():
        for attempt in range(4):
            try:
                with urlopen(url, timeout=30) as response:
                    data = response.read()
                path.write_bytes(data)
                break
            except OSError:
                if attempt == 3:
                    raise
                time.sleep(2**attempt)
    return path.read_bytes()


def verify(name):
    symbol = name.split("-")[0]
    url = f"https://data.binance.vision/data/spot/monthly/klines/{symbol}/1h/{name}"
    digest = get(url + ".CHECKSUM", CACHE / (name + ".CHECKSUM")).decode().split()[0]
    data = get(url, CACHE / name)
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError(f"Publisher digest mismatch for {name}")
    return f"{digest}  {name}"


def normalize(symbol, names):
    path = WORK / (symbol + ".csv")
    expected = FIRST
    with path.open("w", newline="") as output:
        writer = csv.writer(output, lineterminator="\n")
        for name in names:
            with ZipFile(CACHE / name) as archive, archive.open(name[:-3] + "csv") as source:
                for row in csv.reader(TextIOWrapper(source)):
                    stamp = int(row[0])
                    scale = 1000 if stamp >= 10**15 else 1
                    o, h, low, c, v = map(Decimal, row[1:6])
                    if (stamp != expected * scale or int(row[6]) + 1 != (expected + HOUR) * scale
                            or not (0 < low <= min(o, c) <= max(o, c) <= h and v > 0)):
                        raise ValueError((name, row[0]))
                    expected += HOUR
                    writer.writerow([expected, *row[1:6]])
    if expected != END:
        raise ValueError(f"Incomplete history for {symbol}")
    return f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.name}"


def main():
    CACHE.mkdir(parents=True, exist_ok=True)
    groups = {s: [f"{s}-1h-{year}-{m:02}.zip" for year in range(2024, 2027)
                  for m in range(1, 13) if (2024, 9) <= (year, m) <= (2026, 11)] for s in SYMBOLS}
    with ThreadPoolExecutor(max_workers=4) as pool:
        hashes = list(pool.map(verify, [name for group in groups.values() for name in group]))
    if hashes != (ROOT / "months.sha256").read_text().splitlines():
        raise ValueError("Monthly data revision differs from the pinned archives")
    hours = [normalize(s, groups[s]) for s in SYMBOLS]
    if hours != (ROOT / "hourly.sha256").read_text().splitlines():
        raise ValueError("Normalized hours differ from the pinned inputs")
    print("54 verified monthly archives, 19,704 consecutive hours per symbol")


if __name__ == "__main__":
    main()
