#!/usr/bin/env bash
# Downloads Binance USD-M BTCUSDT perpetual 4h klines and funding rates from Binance's public archive
# (https://data.binance.vision), and checks every zip against the SHA-256 the archive publishes beside it.
# Usage: ./fetch-data.sh [dir] [first-month] [last-month]   (defaults: ./data 2023-01 2026-11)
set -euo pipefail
dir="${1:-./data}"; first="${2:-2023-01}"; last="${3:-2026-11}"
base="https://data.binance.vision/data/futures/um/monthly"
mkdir -p "$dir"
month="$first"
while [[ "$month" < "$last" || "$month" == "$last" ]]; do
  for path in "klines/BTCUSDT/4h/BTCUSDT-4h-$month.zip" "fundingRate/BTCUSDT/BTCUSDT-fundingRate-$month.zip"; do
    file="$dir/$(basename "$path")"
    [[ -f "$file" ]] || curl -sSf -o "$file" "$base/$path"
    curl -sSf -o "$file.CHECKSUM" "$base/$path.CHECKSUM"
    (cd "$dir" && sha256sum -c --quiet "$(basename "$file").CHECKSUM")
    unzip -o -q "$file" -d "$dir"
  done
  month=$(date -u -d "$month-01 +1 month" +%Y-%m)
done
# The exact files the published result was computed from: any difference fails here.
here="$(cd "$(dirname "$0")" && pwd)"
(cd "$dir" && sha256sum -c --quiet "$here/data-checksums.txt")
echo "Fetched and verified $(ls "$dir"/*.zip | wc -l) archives into $dir"
