#!/usr/bin/env python3
"""Builds the BTCUSDT 4-hour bar file this strategy was run on.

Source: Binance public data archive, spot monthly klines
  https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/BTCUSDT-4h-YYYY-MM.zip
Period: 2020-01 to 2026-11 (83 monthly files, 15,155 bars). Each zip is checked against the
SHA-256 digest Binance publishes next to it (BTCUSDT-4h-YYYY-MM.zip.CHECKSUM) before it is used.

Output: one CSV (timestamp,open,high,low,close,volume). The timestamp is the bar's CLOSE time in
milliseconds (open time + 4h - 1 ms), so the engine never sees a bar before it has finished.
Archive files from 2025 on carry microsecond timestamps; they are converted to milliseconds.

Python 3.8+, standard library only.
Usage: python3 fetch-data.py [output.csv]      (default ./data-vol-buffered-trend/BTCUSDT-4h.csv)
"""
import csv, hashlib, io, os, sys, urllib.request, zipfile

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h"
FOUR_HOURS_MS = 4 * 3600 * 1000
out = sys.argv[1] if len(sys.argv) > 1 else os.path.join("data-vol-buffered-trend", "BTCUSDT-4h.csv")
os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)


def get(url):
    with urllib.request.urlopen(url, timeout=60) as r:
        return r.read()


rows = []
for year in range(2020, 2027):
    for month in range(1, 13):
        if (year, month) > (2026, 11):
            break
        name = f"BTCUSDT-4h-{year}-{month:02d}.zip"
        data = get(f"{BASE}/{name}")
        want = get(f"{BASE}/{name}.CHECKSUM").decode().split()[0].lower()
        got = hashlib.sha256(data).hexdigest()
        if got != want:
            sys.exit(f"{name}: checksum mismatch ({got} != {want})")
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            text = z.read(z.namelist()[0]).decode()
        for rec in csv.reader(io.StringIO(text)):
            if not rec or not rec[0].isdigit():
                continue  # a header line, if the file has one
            open_ms = int(rec[0])
            if open_ms >= 10**14:  # microseconds
                open_ms //= 1000
            rows.append((open_ms + FOUR_HOURS_MS - 1, rec[1], rec[2], rec[3], rec[4], rec[5]))
        print(name, "ok", flush=True)

rows.sort()
assert all(a[0] < b[0] for a, b in zip(rows, rows[1:])), "bars out of order or repeated"
with open(out, "w", newline="\n") as f:
    f.write("timestamp,open,high,low,close,volume\n")
    for r in rows:
        f.write(",".join(str(x) for x in r) + "\n")
digest = hashlib.sha256(open(out, "rb").read()).hexdigest()
print(f"{len(rows)} bars written to {out}")
print(f"sha256 {digest}")
