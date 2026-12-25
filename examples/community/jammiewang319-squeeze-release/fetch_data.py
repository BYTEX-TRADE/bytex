#!/usr/bin/env python3
"""Download the Binance public BTCUSDT 4h monthly archives used by this
entry (2024-01 .. 2025-12), verify them against data-checksums.txt, and
write one merged CSV (timestamp_ms,open,high,low,close,volume) that the
Bytex CLI can import into a catalog. Standard library only; the data
itself is not redistributed in this repository.

Usage (from the repository root):
  python3 examples/community/jammiewang319-squeeze-release/fetch_data.py ./btcusdt-4h
"""
import csv
import hashlib
import io
import sys
import urllib.request
import zipfile
from pathlib import Path

BASE = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/"
MONTHS = [f"{y}-{m:02d}" for y in (2024, 2025) for m in range(1, 13)]


def main(out_dir):
    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    checksums = {}
    sums_file = Path(__file__).with_name("data-checksums.txt")
    for line in sums_file.read_text().splitlines():
        digest, name = line.split()
        checksums[name] = digest

    rows = {}
    for month in MONTHS:
        name = f"BTCUSDT-4h-{month}.zip"
        path = out / name
        if not path.exists():
            print(f"downloading {name}")
            urllib.request.urlretrieve(BASE + name, path)
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        if checksums.get(name) != digest:
            raise SystemExit(f"checksum mismatch for {name}: {digest}")
        with zipfile.ZipFile(path) as z:
            text = z.read(z.namelist()[0]).decode()
        for row in csv.reader(io.StringIO(text)):
            if not row or not row[0].isdigit():
                continue
            ts = int(row[0])
            ts_ms = ts // 1000 if ts > 10**14 else ts  # archives moved ms -> us
            rows[ts_ms] = [ts_ms, row[1], row[2], row[3], row[4], row[5]]

    csv_path = out / "btcusdt-4h.csv"
    with csv_path.open("w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
        for ts in sorted(rows):
            w.writerow(rows[ts])
    print(f"{len(rows)} bars -> {csv_path}")


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "./btcusdt-4h")
