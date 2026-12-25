#!/usr/bin/env bash
# Downloads Binance public 1-hour BTCUSDT klines, verifies each archive against the
# SHA-256 that Binance publishes beside it, unzips to CSV, and imports them into a
# local catalog. Monthly archives: 2023-01 .. 2026-11.
#
# Run from the repository root. Requires: curl, unzip, sha256sum (or shasum), dotnet.
set -euo pipefail

OUT=./data/binance-1h
CATALOG=./catalog
VENUE=BINANCE
SYMBOL=BTCUSDT
MARKET="bx-market:v2/$VENUE/$SYMBOL"
SERIES="bx-candle:v2/$VENUE/$SYMBOL/hour/1/last/provider"

mkdir -p "$OUT"
: > "$OUT/checksums.sha256"

fetch_month() {
  local y=$1 m=$2
  local tag
  tag=$(printf "%04d-%02d" "$y" "$m")
  local url="https://data.binance.vision/data/spot/monthly/klines/$SYMBOL/1h/$SYMBOL-1h-$tag.zip"
  local zip="$OUT/$SYMBOL-1h-$tag.zip"

  curl -fsSL "$url" -o "$zip"
  curl -fsSL "$url.CHECKSUM" -o "$zip.CHECKSUM"

  local expected actual
  expected=$(awk '{print $1}' "$zip.CHECKSUM")
  actual=$(sha256sum "$zip" | awk '{print $1}')
  if [ "$expected" != "$actual" ]; then
    echo "CHECKSUM MISMATCH for $zip" >&2
    exit 1
  fi
  echo "$actual  $zip" >> "$OUT/checksums.sha256"

  unzip -o -q "$zip" -d "$OUT"
  echo "ok $tag $actual"
}

for y in 2023 2024 2025 2026; do
  last=12
  [ "$y" -eq 2026 ] && last=11
  for m in $(seq 1 "$last"); do
    fetch_month "$y" "$m"
  done
done

# Binance's monthly 1h CSV has no header: timestamp(ms),open,high,low,close,volume,...
# 2025 archives onward use microsecond timestamps, so the format is set per year.
for y in 2023 2024 2025 2026; do
  last=12
  [ "$y" -eq 2026 ] && last=11
  for m in $(seq 1 "$last"); do
    tag=$(printf "%04d-%02d" "$y" "$m")
    csv="$OUT/$SYMBOL-1h-$tag.csv"
    fmt="unix_ms"
    [ "$y" -ge 2025 ] && fmt="unix_us"
    dotnet run --project src/Bytex.Cli -- catalog import-csv \
      --path "$CATALOG" \
      --file "$csv" \
      --kind bars \
      --instrument "$MARKET" \
      --candle-series "$SERIES" \
      --timestamp-format "$fmt" \
      --no-header \
      --columns timestamp=0,open=1,high=2,low=3,close=4,volume=5
  done
done

dotnet run --project src/Bytex.Cli -- catalog check --path "$CATALOG"
