"""Build close-stamped hourly inputs from pinned Binance spot ZIPs using only the standard library."""
import csv
from concurrent.futures import ThreadPoolExecutor
from datetime import date
from decimal import Decimal
from hashlib import sha256
from io import BytesIO, TextIOWrapper
from pathlib import Path
from time import sleep
from urllib.request import urlopen
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parent
OBJ = ROOT / "obj"
CACHE = OBJ / "archives"
HOUR = 3_600_000
SYMBOLS = ("BTCUSDT", "ETHUSDT", "BNBUSDT", "TRXUSDT", "PAXGUSDT")


def midnight(day):
    return (date.fromisoformat(day) - date(1970, 1, 1)).days * 24 * HOUR


def download(url):
    for attempt in range(5):
        try:
            with urlopen(url, timeout=30) as response:
                return response.read()
        except OSError:
            if attempt == 4:
                raise
            sleep(2 ** attempt)


def archive(item):
    name, expected = item
    pair = name.split("-")[0]
    url = f"https://data.binance.vision/data/spot/monthly/klines/{pair}/1h/{name}"
    path = CACHE / name
    if path.is_file():
        data = path.read_bytes()
    else:
        published = download(url + ".CHECKSUM").decode().split()
        if published != [expected, name]:
            raise ValueError(f"Publisher revision for {name}")
        data = download(url)
    if sha256(data).hexdigest() != expected:
        raise ValueError(f"SHA-256 mismatch for {name}")
    if not path.exists():
        pending = path.with_suffix(".tmp")
        pending.write_bytes(data)
        pending.replace(path)
    return data


def rows(blob, name, expected):
    with ZipFile(BytesIO(blob)) as z, z.open(name[:-3] + "csv") as raw:
        for row in csv.reader(TextIOWrapper(raw, encoding="utf-8")):
            t = int(row[0])
            units = 1000 if t >= 10**15 else 1
            o, h, l, c, v = map(Decimal, row[1:6])
            if (t != expected * units or int(row[6]) + 1 != t + HOUR * units
                    or not (0 < l <= min(o, c) <= max(o, c) <= h and v >= 0)):
                raise ValueError(f"Invalid or non-contiguous bar in {name} at {t}")
            expected += HOUR
            yield [expected, *row[1:6]]


def manifest(filename):
    lines = (ROOT / filename).read_text().splitlines()
    result = {name: digest for digest, name in (line.split() for line in lines)}
    if len(result) != len(lines):
        raise ValueError(f"Duplicate file in {filename}")
    return result


def prepare():
    CACHE.mkdir(exist_ok=True, parents=True)
    pinned = manifest("months.sha256")
    normalized = manifest("hourly.sha256")
    months = [f"{y}-{m:02}" for y in range(2024, 2027) for m in range(1, 13)
              if "2024-09" <= f"{y}-{m:02}" < "2026-12"]
    names = [f"{s}-1h-{m}.zip" for s in SYMBOLS for m in months]
    if sorted(pinned) != sorted(names) or sorted(normalized) != sorted(s + ".csv" for s in SYMBOLS):
        raise ValueError("The manifest does not cover the configured panel")
    with ThreadPoolExecutor(max_workers=4) as pool:
        for pair in SYMBOLS:
            files = [n for n in names if n.startswith(pair + "-")]
            target = OBJ / (pair + ".csv")
            temp = target.with_suffix(".tmp")
            t = midnight("2024-09-01")
            with temp.open("w", newline="", encoding="utf-8") as f:
                writer = csv.writer(f, lineterminator="\n")
                stream = pool.map(archive, ((n, pinned[n]) for n in files))
                for name, data in zip(files, stream):
                    for row in rows(data, name, t):
                        writer.writerow(row)
                        t = row[0]
            if t != midnight("2026-12-01") or sha256(temp.read_bytes()).hexdigest() != normalized[target.name]:
                raise ValueError(f"Unexpected normalized tape for {pair}")
            temp.replace(target)
            print(f"{pair} verified {len(files)} archives and 19,704 hourly bars", flush=True)


if __name__ == "__main__":
    prepare()
