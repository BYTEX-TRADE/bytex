#!/usr/bin/env python3
"""Download public Binance BTCUSDT 4h monthly klines and build the CSV used by this entry.

The archives themselves are not redistributed. SHA-256 values for the exact
archives used for result.json are in data-checksums.txt.
"""
import csv
import hashlib
import os
import urllib.request
import zipfile

START = (2023, 1)
END = (2026, 11)
BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h"


def months():
    year, month = START
    while (year, month) <= END:
        yield f"{year}-{month:02d}"
        month += 1
        if month == 13:
            year += 1
            month = 1


def main():
    os.makedirs("data/raw", exist_ok=True)
    rows = {}
    checksums = []
    for month in months():
        name = f"BTCUSDT-4h-{month}.zip"
        path = os.path.join("data/raw", name)
        if not os.path.exists(path):
            print(f"downloading {name}")
            urllib.request.urlretrieve(f"{BASE}/{name}", path)
        digest = hashlib.sha256(open(path, "rb").read()).hexdigest()
        checksums.append(f"{digest}  {name}")
        with zipfile.ZipFile(path) as archive:
            text = archive.read(archive.namelist()[0]).decode().strip().splitlines()
        for line in text:
            fields = line.split(",")
            timestamp = int(fields[0])
            while timestamp > 10**14:  # newer Binance archives may use microseconds
                timestamp //= 1000
            rows[timestamp] = [timestamp, fields[1], fields[2], fields[3], fields[4], fields[5]]

    with open("data/btcusdt-4h-2023-2026-11.csv", "w", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        writer.writerows(rows[key] for key in sorted(rows))
    with open("data/data-checksums.txt", "w") as handle:
        handle.write("\n".join(checksums) + "\n")
    print(f"wrote {len(rows)} bars")


if __name__ == "__main__":
    main()
