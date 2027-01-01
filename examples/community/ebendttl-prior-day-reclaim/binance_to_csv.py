"""Convert Binance Vision monthly kline zips into one close-stamped CSV per interval.

Usage: python3 -I binance_to_csv.py <zip-dir> <out-dir>
Binance stamps a kline with its open time; spot files from 2025 on use microseconds.
Bytex stamps a bar with its close, so each row is written at open time + interval (ms).
"""
import csv
import io
import pathlib
import sys
import zipfile

INTERVAL_MS = {"1h": 3_600_000, "1d": 86_400_000}

src, out = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
out.mkdir(parents=True, exist_ok=True)
for tf, step in INTERVAL_MS.items():
    rows = []
    for z in sorted(src.glob(f"BTCUSDT-{tf}-*.zip")):
        with zipfile.ZipFile(z) as archive:
            for name in archive.namelist():
                for r in csv.reader(io.TextIOWrapper(archive.open(name), "ascii")):
                    if not r or not r[0].isdigit():
                        continue
                    open_time = int(r[0])
                    if open_time > 10**14:  # microseconds
                        open_time //= 1000
                    rows.append((open_time + step, r[1], r[2], r[3], r[4], r[5]))
    rows.sort()
    stamps = [r[0] for r in rows]
    assert len(stamps) == len(set(stamps)), f"{tf}: duplicate timestamps"
    gaps = sum(1 for a, b in zip(stamps, stamps[1:]) if b - a != step)
    with open(out / f"BTCUSDT-{tf}.csv", "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        w.writerows(rows)
    print(f"{tf}: {len(rows)} bars, first close {stamps[0]}, last close {stamps[-1]}, gaps {gaps}")
