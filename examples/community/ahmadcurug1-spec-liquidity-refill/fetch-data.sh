#!/usr/bin/env bash
# Download Binance public spot BTCUSDT 4h monthly kline archives 2023-2025,
# verify each against Binance's published SHA-256, and merge to one CSV
# (timestamp_ms,open,high,low,close,volume) for `bytex catalog import-csv`.
set -euo pipefail
mkdir -p data
cd data
for y in 2023 2024 2025; do
  for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    f="BTCUSDT-4h-${y}-${m}.zip"
    base="https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h"
    [ -f "$f" ] || curl -fsSLO "$base/$f"
    [ -f "$f.CHECKSUM" ] || curl -fsSLO "$base/$f.CHECKSUM"
    sha256sum -c "$f.CHECKSUM"
  done
done
python3 - <<'PY'
import csv, io, zipfile, glob
rows = {}
for fn in sorted(glob.glob("BTCUSDT-4h-*.zip")):
    with zipfile.ZipFile(fn) as z:
        text = z.read(z.namelist()[0]).decode()
    for row in csv.reader(io.StringIO(text)):
        if not row or not row[0].isdigit():
            continue
        ts = int(row[0])
        if ts > 10**15:  # 2025 archives use microseconds
            ts //= 1000
        rows[ts] = [ts, row[1], row[2], row[3], row[4], row[5]]
with open("btcusdt-4h-2023-2025.csv", "w", newline="") as f:
    w = csv.writer(f)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    for ts in sorted(rows):
        w.writerow(rows[ts])
print(len(rows), "bars")
PY
