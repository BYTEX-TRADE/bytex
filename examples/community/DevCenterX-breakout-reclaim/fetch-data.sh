#!/usr/bin/env bash
# Downloads the exact public Binance spot BTCUSDT 1d monthly archives used by
# the reported backtest (2023-01 .. 2025-12), verifies each zip against the
# SHA-256 Binance publishes next to it, and writes one CSV with columns
# timestamp,open,high,low,close,volume (timestamp = unix milliseconds, UTC).
# Usage: bash fetch-data.sh [output-directory]   (default: current directory)
set -euo pipefail
OUT="${1:-.}"
mkdir -p "$OUT/zips"
BASE="https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1d"
for y in 2023 2024 2025; do
  for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    f="BTCUSDT-1d-$y-$m.zip"
    [ -f "$OUT/zips/$f" ] || curl -fsSL "$BASE/$f" -o "$OUT/zips/$f"
    [ -f "$OUT/zips/$f.CHECKSUM" ] || curl -fsSL "$BASE/$f.CHECKSUM" -o "$OUT/zips/$f.CHECKSUM"
    (cd "$OUT/zips" && sha256sum -c "$f.CHECKSUM" >/dev/null)
  done
done
python3 - "$OUT" <<'PY'
import csv, sys, zipfile
from pathlib import Path
out = Path(sys.argv[1])
rows = []
for zpath in sorted((out / "zips").glob("BTCUSDT-1d-*.zip")):
    with zipfile.ZipFile(zpath) as z:
        name = z.namelist()[0]
        for line in z.read(name).decode().splitlines():
            p = line.split(",")
            ts = int(p[0])
            while ts > 10**13:  # microseconds -> milliseconds
                ts //= 1000
            rows.append((ts, p[1], p[2], p[3], p[4], p[5]))
rows.sort()
assert len(rows) == len({r[0] for r in rows}), "duplicate timestamps"
with open(out / "btcusdt-1d.csv", "w", newline="") as fh:
    w = csv.writer(fh)
    w.writerow(["timestamp", "open", "high", "low", "close", "volume"])
    w.writerows(rows)
print(f"wrote {out / 'btcusdt-1d.csv'}: {len(rows)} bars")
PY
sha256sum "$OUT/btcusdt-1d.csv"
