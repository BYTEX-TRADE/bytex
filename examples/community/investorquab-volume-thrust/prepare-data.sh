#!/usr/bin/env bash
# Downloads Binance's public BTCUSDT 4h spot klines (2019-01 to 2025-12), checks each
# file against Binance's published SHA-256, and builds the catalog the backtests read.
# Run from the repository root. Needs curl, unzip, sha256sum (or shasum) and awk.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
OUT=./data/volume-thrust
RAW="$OUT/raw"
BASE=https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h
mkdir -p "$RAW"
sha() { if command -v sha256sum >/dev/null; then sha256sum "$@"; else shasum -a 256 "$@"; fi; }
for y in 2019 2020 2021 2022 2023 2024 2025; do
  for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    f="BTCUSDT-4h-$y-$m.zip"
    [ -f "$RAW/$f" ] || curl -fsS -o "$RAW/$f" "$BASE/$f"
    curl -fsS -o "$RAW/$f.CHECKSUM" "$BASE/$f.CHECKSUM"
    (cd "$RAW" && sha -c "$f.CHECKSUM" >/dev/null) || { echo "checksum mismatch: $f" >&2; exit 1; }
    unzip -oq "$RAW/$f" -d "$RAW"
  done
done
# Binance stamps a kline with its open time, in milliseconds until 2024 and in
# microseconds from 2025. The catalog gets milliseconds, stamped at the bar's close
# (open + 4h), which is the engine's default for time bars.
{
  echo "timestamp,open,high,low,close,volume"
  cat "$RAW"/BTCUSDT-4h-*.csv | awk -F, '{ t=$1; if (length(t) > 13) t=substr(t,1,13); printf "%d,%s,%s,%s,%s,%s\n", t+14400000, $2, $3, $4, $5, $6 }' | sort -t, -k1,1n
} > "$OUT/btcusdt-4h.csv"
echo "bars: $(($(wc -l < "$OUT/btcusdt-4h.csv") - 1))"
sha "$OUT/btcusdt-4h.csv"
rm -rf "$OUT/catalog"
CLI="dotnet run --project src/Bytex.Cli -c Release --"
$CLI catalog add-instrument --path "$OUT/catalog" --file "$HERE/btcusdt-binance.json"
$CLI catalog import-csv --path "$OUT/catalog" --file "$OUT/btcusdt-4h.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT \
  --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/4/last/provider --timestamp-format unix_ms
$CLI catalog info --path "$OUT/catalog"
