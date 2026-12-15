#!/usr/bin/env bash
# Builds the catalog this strategy was run on from Binance's public archive (https://data.binance.vision):
# USD-M BTCUSDT 4h klines and the funding rates Binance published, 2020-01 to 2026-11, one zip per month.
# Every zip is checked against SHA256SUMS (the same digests Binance publishes beside each file) before use.
#
# Run from the repository root:  bash examples/community/ToukoUrsin-negative-funding-long/prepare-data.sh
# It writes the downloads to ./data-negative-funding and the catalog to ./catalog. Nothing here is committed data.
set -euo pipefail

here=examples/community/ToukoUrsin-negative-funding-long
work=./data-negative-funding
catalog=./catalog
base=https://data.binance.vision/data/futures/um/monthly
mkdir -p "$work"

for y in 2020 2021 2022 2023 2024 2025 2026; do
  for m in 01 02 03 04 05 06 07 08 09 10 11 12; do
    [ "$y-$m" \> "2026-11" ] && continue
    echo "$base/klines/BTCUSDT/4h/BTCUSDT-4h-$y-$m.zip"
    echo "$base/fundingRate/BTCUSDT/BTCUSDT-fundingRate-$y-$m.zip"
  done
done > "$work/urls.txt"
(cd "$work" && xargs -P 8 -n 1 curl -fsSO < urls.txt)
(cd "$work" && sha256sum -c --quiet "$OLDPWD/$here/SHA256SUMS")

# Bars: stamped at their close time (open + 4h - 1 ms), so a bar is never seen before it has finished and a funding
# rate settled on the hour reaches the strategy after the bar that ended just before it. Older files have no header.
for f in "$work"/BTCUSDT-4h-*.zip; do unzip -p "$f"; done \
  | awk -F, 'BEGIN { print "timestamp,open,high,low,close,volume" } $1 ~ /^[0-9]+$/ { print $7 "," $2 "," $3 "," $4 "," $5 "," $6 }' \
  > "$work/BTCUSDT-PERP-4h.csv"
for f in "$work"/BTCUSDT-fundingRate-*.zip; do unzip -oq "$f" -d "$work"; done

# The instrument and the funding rates (import-csv has no funding kind), then the bars through the CLI.
dotnet run --project "$here/tools/ImportFunding" -c Release -- "$catalog" "$work"/BTCUSDT-fundingRate-*.csv
dotnet run --project src/Bytex.Cli -c Release -- catalog import-csv -p "$catalog" -f "$work/BTCUSDT-PERP-4h.csv" -k bars \
  -i bx-market:v2/BINANCE/BTCUSDT-PERP --candle-series bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/4/last/provider --timestamp-format unix_ms
sha256sum "$work/BTCUSDT-PERP-4h.csv"
dotnet run --project src/Bytex.Cli -c Release -- catalog info --path "$catalog"
