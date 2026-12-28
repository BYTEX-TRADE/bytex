#!/usr/bin/env bash
# Downloads the Binance Vision BTCUSDT 1-minute archives, verifies each published checksum and writes one CSV
# stamped at the bar close in unix milliseconds. Usage: fetch_binance.sh <work-dir> <out.csv>
set -euo pipefail
work=$1
out=$2
mkdir -p "$work"
base=https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1m
echo "timestamp,open,high,low,close,volume" > "$out"
for month in 2022-{01..12} 2023-{01..12} 2024-{01..12} 2025-{01..12} 2026-{01..11}; do
  file="BTCUSDT-1m-$month.zip"
  [ -f "$work/$file" ] || curl -fsS --retry 5 -o "$work/$file" "$base/$file"
  [ -f "$work/$file.CHECKSUM" ] || curl -fsS --retry 5 -o "$work/$file.CHECKSUM" "$base/$file.CHECKSUM"
  (cd "$work" && sha256sum --quiet -c "$file.CHECKSUM")
  # Archives from 2025 on are stamped in microseconds, earlier ones in milliseconds.
  unzip -p "$work/$file" | awk -F, -v OFS=, '$1 ~ /^[0-9]+$/ { t = $1; if (length(t) > 13) t = substr(t, 1, 13); printf "%.0f,%s,%s,%s,%s,%s\n", t + 60000, $2, $3, $4, $5, $6 }' >> "$out"
done
sha256sum "$out"
