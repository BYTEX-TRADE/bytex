#!/usr/bin/env bash
# Downloads the twelve monthly Binance spot BTCUSDT 4-hour kline archives for 2025, checks each against the
# SHA-256 published beside it, and joins them into btcusdt-4h-2025.csv (2,190 rows, no header).
# Note: since 2025 Binance publishes spot kline timestamps in microseconds, so the import uses unix_us.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p data-raw
for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  f="BTCUSDT-4h-2025-$m"
  curl -sSf -o "data-raw/$f.zip" "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/$f.zip"
  curl -sSf -o "data-raw/$f.zip.CHECKSUM" "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/$f.zip.CHECKSUM"
  expected=$(cut -d' ' -f1 "data-raw/$f.zip.CHECKSUM")
  actual=$(sha256sum "data-raw/$f.zip" | cut -d' ' -f1)
  [ "$expected" = "$actual" ] || { echo "checksum mismatch: $f" >&2; exit 1; }
done
for m in 01 02 03 04 05 06 07 08 09 10 11 12; do unzip -p "data-raw/BTCUSDT-4h-2025-$m.zip"; done > btcusdt-4h-2025.csv
echo "rows: $(wc -l < btcusdt-4h-2025.csv)"
sha256sum btcusdt-4h-2025.csv
