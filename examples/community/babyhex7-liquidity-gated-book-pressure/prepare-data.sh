#!/usr/bin/env bash
# Builds the catalogs this strategy is tested on, from the free Tardis book_snapshot_25 files (the first day of
# every month, which Tardis serves without an API key), plus Binance's published funding rates for the perpetual.
#
#   perp in-sample (parameters were chosen here):  ./data-lgbp/catalog-perp-2024  2024-01-01 .. 2024-12-01
#   perp out-of-sample (run once, reported as is): ./data-lgbp/catalog-perp-2025  2025-01-01 .. 2025-12-01
#   spot in-sample (why the strategy left spot):   ./data-lgbp/catalog-2024
#   spot out-of-sample (never run):                ./data-lgbp/catalog-2025
#
# Run from the repository root:
#   bash examples/community/babyhex7-liquidity-gated-book-pressure/prepare-data.sh          # perp only
#   bash examples/community/babyhex7-liquidity-gated-book-pressure/prepare-data.sh --spot   # perp and spot
#
# Downloads about 2 GB for the perpetual (1.4 GB more with --spot) once into ./data-lgbp and checks every file,
# book snapshots and funding archives alike, against data.sha256.
# Each day is sampled to one snapshot per second (the last snapshot of each second, 25 levels a side).
set -euo pipefail

HERE="examples/community/babyhex7-liquidity-gated-book-pressure"
OUT="./data-lgbp"
PREP="$HERE/prep/bin/Release/net10.0/Babyhex7.BookPressure.Prep.dll"

days() { local y=$1; local s=""; for m in 01 02 03 04 05 06 07 08 09 10 11 12; do s+="$y-$m-01,"; done; echo "${s%,}"; }

dotnet build -c Release "$HERE/prep" >/dev/null

for year in 2024 2025; do
  rm -rf "$OUT/catalog-perp-$year"
  dotnet "$PREP" \
    --instrument "$HERE/btcusdt-binance-perp.instrument" \
    --exchange binance-futures \
    --raw "$OUT/raw-perp" \
    --funding "$OUT/funding" \
    --catalog "$OUT/catalog-perp-$year" \
    --manifest "$HERE/data.sha256" \
    --dates "$(days "$year")"
done

if [[ "${1:-}" == "--spot" ]]; then
  for year in 2024 2025; do
    rm -rf "$OUT/catalog-$year"
    dotnet "$PREP" \
      --instrument "$HERE/btcusdt-binance-spot.instrument" \
      --raw "$OUT/raw" \
      --catalog "$OUT/catalog-$year" \
      --manifest "$HERE/data.sha256" \
      --dates "$(days "$year")"
  done
fi

for c in "$OUT"/catalog-perp-2024 "$OUT"/catalog-perp-2025; do
  dotnet run -c Release --project src/Bytex.Cli -- catalog info --path "$c"
done
