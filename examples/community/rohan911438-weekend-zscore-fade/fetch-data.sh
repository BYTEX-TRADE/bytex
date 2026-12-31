#!/usr/bin/env bash
# Downloads the twelve monthly Binance spot BTCUSDT 1-hour kline archives for 2024, checks each against the
# SHA-256 published beside it, and joins them into klines-1h-2024.csv (8,784 rows, no header).
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p data-raw
for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
  f="BTCUSDT-1h-2024-$m"
  curl -sSf -o "data-raw/$f.zip" "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/$f.zip"
  curl -sSf -o "data-raw/$f.zip.CHECKSUM" "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/1h/$f.zip.CHECKSUM"
  expected=$(cut -d' ' -f1 "data-raw/$f.zip.CHECKSUM")
  actual=$(sha256sum "data-raw/$f.zip" | cut -d' ' -f1)
  [ "$expected" = "$actual" ] || { echo "checksum mismatch: $f" >&2; exit 1; }
done
for m in 01 02 03 04 05 06 07 08 09 10 11 12; do unzip -p "data-raw/BTCUSDT-1h-2024-$m.zip"; done > klines-1h-2024.csv
echo "rows: $(wc -l < klines-1h-2024.csv)"
sha256sum klines-1h-2024.csv
