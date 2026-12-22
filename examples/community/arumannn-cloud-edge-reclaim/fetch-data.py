#!/usr/bin/env python3
"""Download Binance spot BTCUSDT 1h monthly klines (2024-01 to 2026-11),
verify each archive against the SHA-256 Binance publishes next to it, and
write bars.csv (timestamp,open,high,low,close,volume; unix ms) plus
data-checksums.txt. Public archive, no API key: https://data.binance.vision
"""
import hashlib
import io
import sys
import urllib.request
import zipfile

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h"
MONTHS = [(y, m) for y in (2024, 2025, 2026) for m in range(1, 13)
          if (y, m) <= (2026, 11)]


def fetch(url):
    req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
    with urllib.request.urlopen(req, timeout=60) as r:
        return r.read()


rows = []
checksums = []
for year, month in MONTHS:
    name = f"BTCUSDT-1h-{year}-{month:02d}.zip"
    blob = fetch(f"{BASE}/{name}")
    digest = hashlib.sha256(blob).hexdigest()
    published = fetch(f"{BASE}/{name}.CHECKSUM").decode().split()[0]
    if digest != published:
        sys.exit(f"checksum mismatch for {name}: {digest} != {published}")
    checksums.append(f"{digest}  {name}")
    with zipfile.ZipFile(io.BytesIO(blob)) as z:
        text = z.read(z.namelist()[0]).decode()
    for line in text.strip().splitlines():
        f = line.split(",")
        if f[0] == "open_time":  # header row in newer archives
            continue
        ts = int(f[0])
        if ts > 10**15:  # microseconds in newer archives
            ts //= 1000
        rows.append((ts, f[1], f[2], f[3], f[4], f[5]))
    print(name, "ok")

rows.sort()
with open("bars.csv", "w") as fh:
    fh.write("timestamp,open,high,low,close,volume\n")
    for r in rows:
        fh.write(",".join(str(x) for x in r) + "\n")
with open("data-checksums.txt", "w") as fh:
    fh.write("\n".join(checksums) + "\n")
print(f"{len(rows)} bars, {rows[0][0]} to {rows[-1][0]}")
