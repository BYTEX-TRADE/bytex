#!/usr/bin/env bash
# Builds ./catalog for this strategy from Binance's public kline archive (data.binance.vision).
# Run from the repository root. Needs curl, sha256sum, python3 and the .NET SDK; no exchange API access.
set -euo pipefail

here="examples/community/ebendttl-prior-day-reclaim"
raw="./data/binance-btcusdt"
csv="./data/binance-btcusdt-csv"
mkdir -p "$raw"

for tf in 1h 1d; do
  for month in $(seq 0 34); do
    ym=$(date -u -d "2024-01-01 +${month} month" +%Y-%m)
    file="BTCUSDT-${tf}-${ym}.zip"
    url="https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/${tf}/${file}"
    [ -f "$raw/$file" ] || curl -sSf --retry 5 --retry-all-errors -o "$raw/$file" "$url"
    curl -sSf --retry 5 --retry-all-errors -o "$raw/$file.CHECKSUM" "$url.CHECKSUM"
  done
done
(cd "$raw" && sha256sum --quiet -c ./*.CHECKSUM)

python3 -I "$here/binance_to_csv.py" "$raw" "$csv"
sha256sum -c "$here/data.sha256"

bytex() { dotnet run --project src/Bytex.Cli -- "$@"; }
# The instrument definition ships with the strategy, so building the catalog needs no exchange API access
# (Binance's API answers 451 from some regions). It is the BTCUSDT spot definition fetch-instruments stored.
bytex catalog add-instrument --path ./catalog --file "$here/btcusdt-instrument.json"
bytex catalog import-csv --path ./catalog --file "$csv/BTCUSDT-1h.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider --timestamp-format unix_ms
bytex catalog import-csv --path ./catalog --file "$csv/BTCUSDT-1d.csv" --kind bars \
  --instrument bx-market:v2/BINANCE/BTCUSDT --candle-series bx-candle:v2/BINANCE/BTCUSDT/day/1/last/provider --timestamp-format unix_ms
bytex catalog check --path ./catalog
