#!/usr/bin/env python3
"""Download Binance spot BTCUSDT 1h klines (2023-01..2025-12) from the public
data archive and write one CSV the BYTEX catalog importer can read.

Source: https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/
No account or API key is needed. The 2025 files carry microsecond
timestamps; they are normalised to milliseconds here. Bar timestamps are
the Binance open_time of each hourly bar.

Usage: python3 prepare-data.py [output.csv]
Prints the row count and the SHA-256 of the CSV it wrote.
"""
import hashlib
import io
import sys
import urllib.request
import zipfile

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h"
OUT = sys.argv[1] if len(sys.argv) > 1 else "btcusdt-1h-2023-2025.csv"

rows = []
for year in (2023, 2024, 2025):
    for month in range(1, 13):
        name = f"BTCUSDT-1h-{year}-{month:02d}.zip"
        with urllib.request.urlopen(f"{BASE}/{name}") as resp:
            payload = resp.read()
        with zipfile.ZipFile(io.BytesIO(payload)) as zf:
            text = zf.read(zf.namelist()[0]).decode()
        for line in text.strip().splitlines():
            parts = line.split(",")
            if parts[0] == "open_time":
                continue
            ts = int(parts[0])
            if ts > 10**14:  # microseconds -> milliseconds
                ts //= 1000
            rows.append((ts, parts[1], parts[2], parts[3], parts[4], parts[5]))

rows.sort()
lines = ["timestamp,open,high,low,close,volume"]
lines += [",".join(map(str, r)) for r in rows]
blob = ("\n".join(lines) + "\n").encode()
with open(OUT, "wb") as fh:
    fh.write(blob)
print(f"{len(rows)} bars -> {OUT}")
print(f"sha256 {hashlib.sha256(blob).hexdigest()}")
