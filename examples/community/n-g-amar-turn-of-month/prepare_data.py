"""Downloads Binance's public BTCUSDT 4h archives and writes one CSV for the Engine's catalog.

Usage: python prepare_data.py <output.csv>      (Python 3.9+, standard library only)

Every archive is checked against the SHA-256 Binance publishes beside it. Each candle is stamped with its
CLOSE time (open + 4h), so a strategy never sees a candle before it has finished.
"""
import concurrent.futures
import hashlib
import io
import sys
import urllib.request
import zipfile

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/"
BAR_MS = 4 * 3600 * 1000
EXPECTED_SHA256 = "755f5858e8cb9c54cf5b30df751aaa3f6255b7611d9c02395da27624e868e7f0"
MONTHS = [f"{y}-{m:02d}" for y in range(2018, 2027) for m in range(1, 13) if (y, m) <= (2026, 11)]


def get(name):
    with urllib.request.urlopen(BASE + name, timeout=60) as response:
        return response.read()


def month(label):
    name = f"BTCUSDT-4h-{label}.zip"
    data = get(name)
    if hashlib.sha256(data).hexdigest() != get(name + ".CHECKSUM").decode().split()[0]:
        raise SystemExit(f"{name}: checksum mismatch")
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        return archive.read(archive.namelist()[0]).decode().splitlines()


rows = {}
with concurrent.futures.ThreadPoolExecutor(6) as pool:
    for lines in pool.map(month, MONTHS):
        for line in lines:
            fields = line.split(",")
            if not fields[0].isdigit():
                continue
            opened = int(fields[0])
            if opened > 10**14:  # the archives switched from milliseconds to microseconds in 2025
                opened //= 1000
            rows[opened] = fields[1:6]

text = "timestamp,open,high,low,close,volume\n" + "".join(
    f"{opened + BAR_MS}," + ",".join(rows[opened]) + "\n" for opened in sorted(rows))
digest = hashlib.sha256(text.encode()).hexdigest()
with open(sys.argv[1], "w", newline="\n") as out:
    out.write(text)
print(f"{len(rows)} candles, sha256 {digest}")
if digest != EXPECTED_SHA256:
    raise SystemExit("The CSV differs from the one behind the published result.")
